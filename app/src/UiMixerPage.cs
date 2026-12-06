// UiMixerPage.cs - the volume mixer (AUDIO > Mixer): output picker (+ make default), master volume / mute, one row per app
// with icon, volume, mute and a live level meter. Backend: src\Audio\Mixer.cs. C# 5, ASCII only.
//
// Look (docs\Design.md): a small "DJ mixer". Every channel (the master, then one per app) is the same strip:
//   [icon pad] name          [mute] =====o------  value
//              LED meter
// The LED meter is drawn by Leds (below): one cheap OnRender, repainted only when a segment changes.
//
// Lifetime: the Mixer (one MTA worker + Core Audio callbacks) exists only while this page is on screen. It is created when the
// page is shown and disposed when it is hidden, the window is minimised or closed, so nothing of the mixer runs in the
// background. Level meters are read at 20 Hz by a UI timer that runs only while the page is visible.
// Writes go straight to Windows (Mixer.Set*), the same settings the Windows volume mixer changes.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Perifericious
{
    sealed class MixerFeature : UiFeature
    {
        public override string Id { get { return "mixer"; } }
        public override NavGroup Group { get { return NavGroup.Audio; } }
        public override string Title { get { return "Mixer"; } }
        public override string Glyph { get { return G.Volume; } }
        public override int Order { get { return 10; } }
        public override string[] Aliases { get { return new[] { "volume", "volume mixer", "audio" }; } }
        public override string Tip { get { return "Volume for each app, and the output device"; } }
        public override UiPage CreatePage(FeatureContext c) { return new UiMixerPage(); }
    }

    sealed class UiMixerPage : UiPage
    {
        sealed class AppRow
        {
            public string Key;
            public FrameworkElement Root;
            public Image Icon;
            public TextBlock Glyph, Name;
            public Slider Slider;
            public TextBlock Val;
            public Button Mute;
            public Leds Meter;
            public bool Muted, Active;
        }

        readonly TaskScheduler ui;
        Mixer mixer;
        int generation;
        bool shown, silent, starting;
        string endpointId;
        List<AudioEndpointInfo> endpoints = new List<AudioEndpointInfo>();
        readonly MixerPeaks peaks = new MixerPeaks();
        readonly Dictionary<string, AppRow> rows = new Dictionary<string, AppRow>();
        readonly DispatcherTimer meterTimer, sessionsSoon;

        readonly ComboBox outputs;
        readonly Button makeDefault;
        readonly Border defaultTag;
        readonly Button masterMute;
        readonly Slider master;
        readonly TextBlock masterVal;
        readonly Leds masterMeter;
        readonly StackPanel appList = new StackPanel();
        readonly Border appsState = new Border();
        readonly Border outputCard, appsCard;
        readonly StackPanel noAudio = new StackPanel();
        bool masterMuted, loaded;

        public UiMixerPage() : base("Mixer", G.Volume)
        {
            ui = TaskScheduler.FromCurrentSynchronizationContext();
            // the name column of every channel (and the Device label) follows the page width: wide enough for app names
            Root.Resources[NameColKey] = new GridLength(NameColWide);
            Body.SizeChanged += (o, e) =>
            {
                double w = e.NewSize.Width >= 640 ? NameColWide : NameColNarrow;
                if (((GridLength)Root.Resources[NameColKey]).Value != w) Root.Resources[NameColKey] = new GridLength(w);
            };
            TitleText.Text = "Mixer";
            SubText.Text = "Set how loud each app plays. Windows remembers it for every app.";
            ChipRow.Visibility = Visibility.Collapsed;

            // ---- output (the hero card): device + master channel
            var oc = new StackPanel();
            makeDefault = K.Primary("Make default", (o, e) => MakeDefault());
            makeDefault.ToolTip = "Play all sound on this device by default (and for calls), like Set Default in Windows Sound settings";
            makeDefault.Visibility = Visibility.Collapsed;
            defaultTag = K.Pill(G.Check, "Default", "Good", "GoodSoft");
            defaultTag.ToolTip = "Windows plays sound here unless an app picks another device";
            defaultTag.Visibility = Visibility.Collapsed;
            // both live in the header's right slot; a fixed 32 tall slot keeps the header still when one swaps for the other
            var headRight = new Grid { MinHeight = 32 };
            defaultTag.HorizontalAlignment = HorizontalAlignment.Right; makeDefault.VerticalAlignment = VerticalAlignment.Center;
            headRight.Children.Add(defaultTag); headRight.Children.Add(makeDefault);
            oc.Children.Add(K.CardHeaderAccent("Output", "Where your sound plays. The apps below play here.", headRight));

            outputs = K.Combo(420);
            outputs.HorizontalAlignment = HorizontalAlignment.Stretch;   // fills the control column up to 420, then stays left
            outputs.IsEnabled = false;
            System.Windows.Automation.AutomationProperties.SetName(outputs, "Output device");
            outputs.SelectionChanged += (o, e) =>
            {
                if (silent) return;
                var it = outputs.SelectedItem as ComboBoxItem;
                if (it != null) { UiSettings.Set("mixer.output", (string)it.Tag); SelectEndpoint((string)it.Tag); }
            };
            var comboHost = new Grid();   // a Left-aligned host: the combo keeps MaxWidth without centring in a wide column
            comboHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 420 });
            comboHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            comboHost.Children.Add(outputs);
            var deviceRow = K.Row("Device", null, comboHost);   // standard label column: the same x as the Equalizer's Device
            oc.Children.Add(deviceRow);
            oc.Children.Add(K.Divider());

            master = NewSlider("Volume of the output device");
            master.IsEnabled = false;
            masterVal = K.GradientText("", 20, FontWeights.Bold, "WordmarkGradient");
            masterVal.Width = K.ValueCol; masterVal.TextAlignment = TextAlignment.Right; masterVal.VerticalAlignment = VerticalAlignment.Center;
            masterMeter = new Leds();
            masterMute = MuteButton(() => SetMasterMute(!masterMuted));
            masterMute.IsEnabled = false;
            master.ValueChanged += (o, e) =>
            {
                masterVal.Text = Math.Round(master.Value) + "%";
                if (silent || mixer == null || endpointId == null) return;
                var m = mixer; string id = endpointId; int v = (int)Math.Round(master.Value);
                Send("vol:" + id, () => m.SetEndpointVolume(id, v));
            };
            var pad = MasterPad();
            var masterName = K.T("Master", K.FsBody, "Text", FontWeights.SemiBold);
            oc.Children.Add(Channel(pad, masterName, masterMeter, masterMute, master, masterVal));
            outputCard = K.Card(oc);
            Body.Children.Add(outputCard);

            // ---- apps
            var ac = new StackPanel();
            ac.Children.Add(K.CardHeader("Apps", "The lights move while an app plays sound.", null));
            ac.Children.Add(appList);
            ac.Children.Add(appsState);
            appsCard = K.Card(ac);
            Body.Children.Add(appsCard);
            ShowAppsState(null);

            noAudio.Visibility = Visibility.Collapsed;
            Body.Children.Add(noAudio);

            meterTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            meterTimer.Tick += (o, e) => ReadMeters();
            sessionsSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            sessionsSoon.Tick += (o, e) => { sessionsSoon.Stop(); ReloadSessions(); };
            // the meters paint themselves: repaint them in the new colours (the page lives as long as the window)
            UiTheme.Changed += () => { masterMeter.InvalidateVisual(); foreach (var r in rows.Values) r.Meter.InvalidateVisual(); };
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return starting; } }

        // ------------------------------------------------------------------ building blocks
        const string NameColKey = "MixerNameCol";
        const double NameColWide = 200, NameColNarrow = 168;

        static ColumnDefinition NameColumn(ColumnDefinition c)
        {
            c.Width = new GridLength(NameColWide);
            c.SetResourceReference(ColumnDefinition.WidthProperty, NameColKey);
            return c;
        }

        static Slider NewSlider(string name)
        {
            var s = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(s, name);
            return s;
        }

        /// <summary>Round 32 x 32 mute pad: a quiet pill while sound is on, amber while muted.</summary>
        static Button MuteButton(Action click)
        {
            var b = new Button
            {
                Content = new TextBlock { Text = G.Volume, FontFamily = UiTheme.Icons, FontSize = 14 },
                Width = 32, Height = 32, MinWidth = 32, Padding = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, K.S3, 0)
            };
            b.SetResourceReference(FrameworkElement.StyleProperty, "Btn");
            b.SetResourceReference(Control.ForegroundProperty, "TextDim");
            b.Click += (o, e) => click();
            return b;
        }

        static void ShowMute(Button b, bool muted, string what)
        {
            ((TextBlock)b.Content).Text = muted ? G.Mute : G.Volume;
            b.SetResourceReference(Control.ForegroundProperty, muted ? "Warn" : "TextDim");
            if (muted) { b.SetResourceReference(Control.BackgroundProperty, "WarnSoft"); b.SetResourceReference(Control.BorderBrushProperty, "WarnSoft"); }
            else { b.ClearValue(Control.BackgroundProperty); b.ClearValue(Control.BorderBrushProperty); }
            b.ToolTip = (muted ? "Unmute " : "Mute ") + what;
            System.Windows.Automation.AutomationProperties.SetName(b, (muted ? "Unmute " : "Mute ") + what);
        }

        /// <summary>32 x 32 rounded pad behind an app icon (or a glyph when the app has none).</summary>
        static Border Pad(UIElement child, string bg)
        {
            var b = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(K.RSmall), VerticalAlignment = VerticalAlignment.Center, Child = child, SnapsToDevicePixels = true };
            b.SetResourceReference(Border.BackgroundProperty, bg);
            return b;
        }

        static Border MasterPad()
        {
            var g = K.Glyph(G.Volume, 16, "Accent"); g.HorizontalAlignment = HorizontalAlignment.Center;
            return Pad(g, "AccentSoft");
        }

        /// <summary>One mixer channel: [pad] [name over LED meter] in the label column, then [mute] [slider] [value]. The
        /// slider fills the control column and the value sits in the shared value column, so every channel lines up.</summary>
        static Grid Channel(FrameworkElement pad, TextBlock name, Leds meter, Button mute, Slider s, TextBlock val)
        {
            var g = new Grid { MinHeight = 40 };
            g.ColumnDefinitions.Add(NameColumn(new ColumnDefinition()));
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var who = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, K.S3, 0) };
            who.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            who.ColumnDefinitions.Add(new ColumnDefinition());
            who.Children.Add(pad);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S3, 0, 0, 0) };
            name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
            sp.Children.Add(name);
            meter.Margin = new Thickness(0, 6, 0, 0);
            sp.Children.Add(meter);
            Grid.SetColumn(sp, 1); who.Children.Add(sp);
            g.Children.Add(who);

            Grid.SetColumn(mute, 1); g.Children.Add(mute);
            Grid.SetColumn(s, 2); g.Children.Add(s);
            Grid.SetColumn(val, 3); g.Children.Add(val);
            return g;
        }

        /// <summary>What the apps card shows under the list: nothing (null), "looking", or an empty state.</summary>
        void ShowAppsState(FrameworkElement e)
        {
            if (e == null && !loaded)
            {
                var t = K.T("Looking for apps...", K.FsSmall, "TextFaint");
                t.Margin = new Thickness(0, K.S1, 0, K.S2);
                e = t;
            }
            appsState.Child = e;
            appsState.Visibility = e == null ? Visibility.Collapsed : Visibility.Visible;
        }

        // Writes never block the UI thread: each kind of write (one output's volume, one app's mute, ...) runs off the UI
        // thread, one at a time, and only its latest value is sent (a slider drag coalesces into a few writes).
        readonly Dictionary<string, Action> pendingWrites = new Dictionary<string, Action>();
        readonly HashSet<string> runningWrites = new HashSet<string>();

        void Send(string key, Action write)
        {
            lock (pendingWrites)
            {
                pendingWrites[key] = write;
                if (!runningWrites.Add(key)) return;   // the running loop picks the new value up
            }
            Task.Run(() =>
            {
                while (true)
                {
                    Action a;
                    lock (pendingWrites)
                    {
                        if (!pendingWrites.TryGetValue(key, out a)) { runningWrites.Remove(key); return; }
                        pendingWrites.Remove(key);
                    }
                    try { a(); }
                    catch (Exception ex)
                    {
                        var err = ex;
                        Root.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            ShowError(K.Friendly(err));
                            if (err is DeviceException) { ReloadSoon(); ReloadEndpoints(); }
                        }));
                    }
                }
            });
        }

        // ------------------------------------------------------------------ lifetime
        public override void OnShown()
        {
            shown = true;
            if (mixer == null && !starting) Start();
            else if (mixer != null) meterTimer.Start();
        }

        public override void OnHidden()
        {
            shown = false;
            meterTimer.Stop(); sessionsSoon.Stop();
            Stop();
        }

        public override void Close() { shown = false; meterTimer.Stop(); Stop(); }

        void Stop()
        {
            generation++;
            var m = mixer; mixer = null;
            if (m != null) Task.Run(() => { try { m.Dispose(); } catch { } });
        }

        void Start()
        {
            starting = true;
            int gen = ++generation;
            Task.Run(() =>
            {
                var m = new Mixer();
                try { return Tuple.Create(m, m.GetEndpoints()); }
                catch { m.Dispose(); throw; }
            }).ContinueWith(t =>
            {
                starting = false;
                if (t.IsFaulted)
                {
                    ShowNoAudio(G.Error, "Windows audio is not answering", K.Friendly(t.Exception), "Try again", () => { if (mixer == null && !starting && shown) Start(); });
                    return;
                }
                var m = t.Result.Item1;
                if (gen != generation || !shown) { Task.Run(() => { try { m.Dispose(); } catch { } }); return; }
                mixer = m;
                var me = m;
                m.Changed += (s, e) => Root.Dispatcher.BeginInvoke(new Action(() => { if (mixer == me) OnMixerChanged(e); }));
                ApplyEndpoints(t.Result.Item2);
                meterTimer.Start();
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        /// <summary>Whole-page state instead of the cards (no playback device, Windows audio not answering), with one action.</summary>
        void ShowNoAudio(string glyph, string title, string text, string action, Action onAction)
        {
            outputCard.Visibility = Visibility.Collapsed; appsCard.Visibility = Visibility.Collapsed;
            noAudio.Children.Clear();
            TextBlock g, tt, msg;
            var sp = StateBlock(glyph, "Accent", out g, out tt, out msg);
            sp.Margin = new Thickness(K.S8, 48, K.S8, K.S8);
            tt.Text = title; msg.Text = text;
            if (action != null)
            {
                var b = K.Btn(action, null, (o, e) => onAction());
                b.HorizontalAlignment = HorizontalAlignment.Center; b.Margin = new Thickness(0, K.S6, 0, 0);
                sp.Children.Add(b);
            }
            noAudio.Children.Add(sp);
            noAudio.Visibility = Visibility.Visible;
        }

        // ------------------------------------------------------------------ endpoints
        void ApplyEndpoints(List<AudioEndpointInfo> list)
        {
            endpoints = list ?? new List<AudioEndpointInfo>();
            if (endpoints.Count == 0)
            {
                ShowNoAudio(G.Mute, "No speakers or headphones", "Windows has nothing to play sound on right now. Plug one in or turn your headset on. This page updates by itself.", null, null);
                endpointId = null;
                return;
            }
            noAudio.Visibility = Visibility.Collapsed;
            outputCard.Visibility = Visibility.Visible; appsCard.Visibility = Visibility.Visible;
            outputs.IsEnabled = true; master.IsEnabled = true; masterMute.IsEnabled = true;
            string remembered = UiSettings.Get("mixer.output", null);
            string pick = endpoints.Any(e => e.Id == endpointId) ? endpointId
                        : endpoints.Any(e => e.Id == remembered) ? remembered
                        : (endpoints.FirstOrDefault(e => e.IsDefault) ?? endpoints[0]).Id;
            silent = true;
            try
            {
                outputs.Items.Clear();
                foreach (var e in endpoints)
                {
                    var it = K.ComboItemTrimmed(K.DisplayName(e.Name), e.Id, e.Name + (e.IsDefault ? "\nDefault playback device" : "") + (e.IsDefaultCommunications ? "\nDefault for calls" : ""));
                    outputs.Items.Add(it);
                    if (e.Id == pick) outputs.SelectedItem = it;
                }
            }
            finally { silent = false; }
            SelectEndpoint(pick);
        }

        void SelectEndpoint(string id)
        {
            string old = endpointId;
            endpointId = id;
            var ep = endpoints.FirstOrDefault(e => e.Id == id);
            if (ep != null)
            {
                defaultTag.Visibility = ep.IsDefault ? Visibility.Visible : Visibility.Collapsed;
                makeDefault.Visibility = ep.IsDefault ? Visibility.Collapsed : Visibility.Visible;
                outputs.ToolTip = ep.Name;
                ShowMaster(ep.Volume, ep.Muted);
            }
            if (old != id)
            {
                foreach (var r in rows.Values.ToList()) appList.Children.Remove(r.Root);
                rows.Clear();
                var m = mixer;
                if (old != null && m != null) Task.Run(() => { try { m.StopSessions(old); } catch { } });
            }
            ReloadSessions();
        }

        void ShowMaster(int vol, bool muted)
        {
            masterMuted = muted;
            silent = true;
            try { if (!master.IsMouseCaptureWithin) master.Value = vol; masterVal.Text = vol + "%"; }
            finally { silent = false; }
            master.Opacity = muted ? 0.45 : 1;
            masterMeter.Dim = muted;
            ShowMute(masterMute, muted, "this device");
        }

        void SetMasterMute(bool mute)
        {
            if (mixer == null || endpointId == null) return;
            var m = mixer; string id = endpointId;
            ShowMaster((int)Math.Round(master.Value), mute);
            Send("mute:" + id, () => m.SetEndpointMute(id, mute));
        }

        void MakeDefault()
        {
            var m = mixer; string id = endpointId;
            if (m == null || id == null) return;
            makeDefault.IsEnabled = false;
            Task.Run(() => m.SetDefaultEndpoint(id, true)).ContinueWith(t =>
            {
                makeDefault.IsEnabled = true;
                if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); return; }
                ReloadEndpoints();
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        void ReloadEndpoints()
        {
            var m = mixer; int gen = generation;
            if (m == null) return;
            Task.Run(() => m.GetEndpoints()).ContinueWith(t =>
            {
                if (gen != generation || mixer != m) return;
                if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); return; }
                ApplyEndpoints(t.Result);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        // ------------------------------------------------------------------ sessions
        void ReloadSoon() { sessionsSoon.Stop(); sessionsSoon.Start(); }

        void ReloadSessions()
        {
            var m = mixer; string id = endpointId; int gen = generation;
            if (m == null || id == null) return;
            Task.Run(() => m.GetSessions(id)).ContinueWith(t =>
            {
                if (gen != generation || mixer != m || endpointId != id) return;
                if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); return; }
                ApplySessions(t.Result);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        void ApplySessions(List<AudioSessionInfo> list)
        {
            var keep = new HashSet<string>(list.Select(s => s.Key));
            foreach (var k in rows.Keys.Where(k => !keep.Contains(k)).ToList()) { appList.Children.Remove(rows[k].Root); rows.Remove(k); }
            int i = 0;
            foreach (var s in list)
            {
                AppRow r;
                if (!rows.TryGetValue(s.Key, out r)) { r = MakeRow(s); rows[s.Key] = r; }
                int at = appList.Children.IndexOf(r.Root);
                if (at != i) { if (at >= 0) appList.Children.RemoveAt(at); appList.Children.Insert(i, r.Root); }
                UpdateRow(r, s);
                i++;
            }
            loaded = true;
            ShowAppsState(list.Count == 0 ? EmptyState(G.Volume, "Nothing is playing here", "Apps show up as soon as they play sound on this device.") : null);
        }

        AppRow MakeRow(AudioSessionInfo s)
        {
            var r = new AppRow { Key = s.Key };
            var art = new Grid();
            r.Icon = new Image { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(r.Icon, BitmapScalingMode.HighQuality);
            r.Glyph = K.Glyph(s.IsSystemSounds ? G.Speaker : G.App, 16, "TextDim");
            r.Glyph.HorizontalAlignment = HorizontalAlignment.Center;
            art.Children.Add(r.Glyph); art.Children.Add(r.Icon);
            r.Name = K.T(s.DisplayName, K.FsBody, "Text");
            r.Slider = NewSlider("Volume of " + s.DisplayName);
            r.Val = K.ValueText(K.ValueCol);
            r.Meter = new Leds();
            var row = r;
            r.Mute = MuteButton(() => SetAppMute(row, !row.Muted));
            r.Slider.ValueChanged += (o, e) =>
            {
                row.Val.Text = Math.Round(row.Slider.Value) + "%";
                if (silent || mixer == null || endpointId == null) return;
                var m = mixer; string id = endpointId; int v = (int)Math.Round(row.Slider.Value);
                Send("vol:" + id + "|" + row.Key, () => m.SetSessionVolume(id, row.Key, v));
            };
            var strip = K.ListRow(Channel(Pad(art, "Control"), r.Name, r.Meter, r.Mute, r.Slider, r.Val));
            // the hover tint reaches into the card padding, so the strip's content lines up with the Device row above
            strip.Margin = new Thickness(-K.S3, 0, -K.S3, 0);
            strip.Padding = new Thickness(K.S3, K.S1, K.S3, K.S1);
            r.Root = strip;
            string icon = s.IconPath ?? s.ExePath;
            if (!string.IsNullOrEmpty(icon))
                Task.Run(() => IconLoader.Load(icon, true)).ContinueWith(t =>
                {
                    if (t.IsFaulted || t.Result == null) return;
                    row.Icon.Source = t.Result; row.Glyph.Visibility = Visibility.Collapsed;
                }, CancellationToken.None, TaskContinuationOptions.None, ui);
            return r;
        }

        void UpdateRow(AppRow r, AudioSessionInfo s)
        {
            r.Name.Text = s.DisplayName;
            r.Active = s.IsActive;
            r.Name.SetResourceReference(TextBlock.ForegroundProperty, "Text");   // idle apps read normally; only their lights stay dark
            var tip = new List<string> { s.DisplayName };
            if (!string.IsNullOrEmpty(s.ExePath)) tip.Add(s.ExePath);
            if (s.SessionCount > 1) tip.Add(s.SessionCount + " audio streams, set together");
            if (!s.IsActive && !s.IsSystemSounds) tip.Add("Not playing right now");
            r.Name.ToolTip = string.Join("\n", tip);
            ShowAppVolume(r, s.Volume, s.Muted, s.DisplayName);
        }

        void ShowAppVolume(AppRow r, int vol, bool muted, string name)
        {
            r.Muted = muted;
            silent = true;
            try { if (!r.Slider.IsMouseCaptureWithin) r.Slider.Value = vol; r.Val.Text = Math.Round(r.Slider.Value) + "%"; }
            finally { silent = false; }
            r.Slider.Opacity = muted ? 0.45 : 1;
            r.Meter.Dim = muted;
            ShowMute(r.Mute, muted, name ?? r.Name.Text);
        }

        void SetAppMute(AppRow r, bool mute)
        {
            if (mixer == null || endpointId == null) return;
            var m = mixer; string id = endpointId;
            ShowAppVolume(r, (int)Math.Round(r.Slider.Value), mute, null);
            Send("mute:" + id + "|" + r.Key, () => m.SetSessionMute(id, r.Key, mute));
        }

        // ------------------------------------------------------------------ events + meters
        void OnMixerChanged(MixerChangedEventArgs e)
        {
            switch (e.Kind)
            {
                case MixerChange.Endpoints: ReloadEndpoints(); break;
                case MixerChange.EndpointVolume:
                    if (e.EndpointId == endpointId && !e.FromThisApp) ShowMaster(e.Volume, e.Muted);
                    break;
                case MixerChange.Sessions:
                    if (e.EndpointId == endpointId) ReloadSoon();
                    break;
                case MixerChange.SessionVolume:
                    AppRow r;
                    if (e.EndpointId == endpointId && !e.FromThisApp && e.SessionKey != null && rows.TryGetValue(e.SessionKey, out r)) ShowAppVolume(r, e.Volume, e.Muted, null);
                    break;
            }
        }

        bool peaksBusy;

        /// <summary>50 ms tick: peaks are read off the UI thread; a tick is skipped while the previous read still runs.</summary>
        void ReadMeters()
        {
            var m = mixer;
            if (m == null || !shown || endpointId == null || peaksBusy) return;
            peaksBusy = true;
            Task.Run(() => m.ReadPeaks(peaks)).ContinueWith(t =>
            {
                peaksBusy = false;
                if (t.IsFaulted || mixer != m || !shown || endpointId == null) return;
                masterMeter.Set(peaks.Endpoint(endpointId));
                foreach (var r in rows.Values) r.Meter.Set(peaks.Session(endpointId, r.Key));
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        // ------------------------------------------------------------------ LED meter
        /// <summary>A row of small LED segments (4 x 6 DIP, 2 apart) lit pink -> violet -> cyan from the left, with a short
        /// peak hold. The level uses a dB scale (-48..0 dB) so quiet sound still shows. Set() only repaints this element, and
        /// only when a segment changes; there is no layout pass and no animation of its own. Muted channels show dimmed lights.</summary>
        sealed class Leds : FrameworkElement
        {
            const double Seg = 4, Gap = 2, H = 6, Floor = -48;
            const int Hold = 16;   // ticks (~0.8 s) the peak segment stays before it falls
            double level;
            int lit, peak, hold;
            bool dim;
            GuidelineSet guides;   // pixel snapping for the current segment count (rebuilt when the width changes)
            int guidesFor;

            static Brush rampSource;   // the theme brush the cached ramps were sampled from (a new one after a theme switch)
            static readonly Dictionary<int, Brush[]> ramps = new Dictionary<int, Brush[]>();

            public Leds()
            {
                Height = H; HorizontalAlignment = HorizontalAlignment.Stretch; IsHitTestVisible = false;
                SnapsToDevicePixels = true;
            }

            public bool Dim { set { if (dim == value) return; dim = value; InvalidateVisual(); } }

            int Count { get { return Math.Max(1, (int)Math.Floor((ActualWidth + Gap) / (Seg + Gap))); } }

            /// <summary>Peak amplitude 0..1 as Windows reports it (20 Hz).</summary>
            public void Set(double amp)
            {
                double v = 0;
                if (amp > 0 && !double.IsNaN(amp)) v = Math.Max(0, Math.Min(1, (20 * Math.Log10(amp) - Floor) / -Floor));
                level = v >= level ? v : Math.Max(v, level - 0.06);   // quick rise, soft fall
                int n = Count;
                int l = (int)Math.Round(level * n);
                if (level > 0.02 && l == 0) l = 1;
                int p = peak;
                if (l >= p) { p = l; hold = Hold; }
                else if (hold > 0) hold--;
                else p--;
                if (p < l) p = l;
                if (l == lit && p == peak) return;
                lit = l; peak = p;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                double w = ActualWidth;
                if (w <= 0) return;
                int n = Count;
                var off = UiTheme.Brush("Track");
                var on = Ramp(n, dim);
                if (guides == null || guidesFor != n)
                {
                    var gs = new GuidelineSet();
                    for (int i = 0; i < n; i++) { gs.GuidelinesX.Add(i * (Seg + Gap)); gs.GuidelinesX.Add(i * (Seg + Gap) + Seg); }
                    gs.GuidelinesY.Add(0); gs.GuidelinesY.Add(H);
                    gs.Freeze();
                    guides = gs; guidesFor = n;
                }
                dc.PushGuidelineSet(guides);
                double x = 0;
                for (int i = 0; i < n; i++)
                {
                    bool isLit = i < lit || (peak > 0 && i == peak - 1);
                    dc.DrawRoundedRectangle(isLit ? on[i] : off, null, new Rect(x, 0, Seg, H), 1, 1);
                    x += Seg + Gap;
                }
                dc.Pop();
            }

            /// <summary>n frozen solid colours sampled along the theme's AccentLine gradient (darker in light mode, so the
            /// lights stay visible on white); the dim set is the same at 40 % for muted channels.</summary>
            static Brush[] Ramp(int n, bool dim)
            {
                var src = UiTheme.Brush("AccentLine") ?? UiTheme.Brush("AccentGradient");
                if (!ReferenceEquals(src, rampSource)) { ramps.Clear(); rampSource = src; }
                int key = dim ? -n : n;
                Brush[] r;
                if (ramps.TryGetValue(key, out r)) return r;
                var stops = src is GradientBrush ? ((GradientBrush)src).GradientStops.OrderBy(s => s.Offset).ToList() : null;
                r = new Brush[n];
                for (int i = 0; i < n; i++)
                {
                    double t = n == 1 ? 0 : (double)i / (n - 1);
                    Color c = stops == null || stops.Count == 0 ? UiTheme.Pink : Sample(stops, t);
                    if (dim) c = Color.FromArgb(0x66, c.R, c.G, c.B);
                    var b = new SolidColorBrush(c); b.Freeze();
                    r[i] = b;
                }
                ramps[key] = r;
                return r;
            }

            static Color Sample(List<GradientStop> stops, double t)
            {
                if (t <= stops[0].Offset) return stops[0].Color;
                for (int i = 1; i < stops.Count; i++)
                {
                    if (t > stops[i].Offset) continue;
                    var a = stops[i - 1]; var b = stops[i];
                    double f = b.Offset > a.Offset ? (t - a.Offset) / (b.Offset - a.Offset) : 0;
                    return Color.FromArgb((byte)(a.Color.A + (b.Color.A - a.Color.A) * f), (byte)(a.Color.R + (b.Color.R - a.Color.R) * f),
                                          (byte)(a.Color.G + (b.Color.G - a.Color.G) * f), (byte)(a.Color.B + (b.Color.B - a.Color.B) * f));
                }
                return stops[stops.Count - 1].Color;
            }
        }
    }
}

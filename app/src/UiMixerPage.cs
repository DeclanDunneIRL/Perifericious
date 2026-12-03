// UiMixerPage.cs - the volume mixer (AUDIO > Mixer): output picker (+ make default), master volume / mute, one row per app
// with icon, volume, mute and a live level meter. Backend: src\Audio\Mixer.cs. C# 5, ASCII only.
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

namespace OpenPeriph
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
            public Grid Root;
            public Image Icon;
            public TextBlock Glyph, Name;
            public Slider Slider;
            public TextBlock Val;
            public Button Mute;
            public Meter Meter;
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
        readonly Meter masterMeter;
        readonly StackPanel appList = new StackPanel();
        readonly FrameworkElement appsEmpty;
        readonly Border outputCard, appsCard;
        readonly StackPanel noAudio = new StackPanel();
        bool masterMuted;

        public UiMixerPage() : base("Mixer", G.Volume)
        {
            ui = TaskScheduler.FromCurrentSynchronizationContext();
            TitleText.Text = "Mixer";
            SubText.Text = "Volume for each app. Windows remembers these per app.";
            ChipRow.Visibility = Visibility.Collapsed;

            // ---- output
            var oc = new StackPanel();
            makeDefault = K.Btn("Make default", null, (o, e) => MakeDefault());
            makeDefault.ToolTip = "Play all sound on this device by default (and for calls), like Set Default in Windows Sound settings";
            makeDefault.Visibility = Visibility.Collapsed;
            oc.Children.Add(K.CardHeader("Output", "The playback device whose apps are listed below.", makeDefault));
            outputs = K.Combo(420);
            System.Windows.Automation.AutomationProperties.SetName(outputs, "Output device");
            outputs.SelectionChanged += (o, e) =>
            {
                if (silent) return;
                var it = outputs.SelectedItem as ComboBoxItem;
                if (it != null) { UiSettings.Set("mixer.output", (string)it.Tag); SelectEndpoint((string)it.Tag); }
            };
            defaultTag = K.Tag("Default", "TextDim", "NeutralSoft", "Windows plays sound here unless an app picks another device");
            defaultTag.Margin = new Thickness(K.S3, 0, 0, 0);
            defaultTag.Visibility = Visibility.Collapsed;
            var outRow = new StackPanel { Orientation = Orientation.Horizontal };
            outRow.Children.Add(outputs); outRow.Children.Add(defaultTag);
            oc.Children.Add(K.Row("Device", null, outRow));

            master = NewSlider("Volume of the output device");
            masterVal = K.ValueText(K.ValueCol);
            masterMeter = K.Meter();
            masterMute = MuteButton(() => SetMasterMute(!masterMuted));
            master.ValueChanged += (o, e) =>
            {
                masterVal.Text = Math.Round(master.Value) + "%";
                if (silent || mixer == null || endpointId == null) return;
                var m = mixer; string id = endpointId; int v = (int)Math.Round(master.Value);
                Send("vol:" + id, () => m.SetEndpointVolume(id, v));
            };
            oc.Children.Add(K.Row("Volume", null, LevelRow(masterMute, master, masterMeter, masterVal)));
            outputCard = K.Card(oc);
            Body.Children.Add(outputCard);

            // ---- apps
            var ac = new StackPanel();
            ac.Children.Add(K.CardHeader("Apps", "Green bars show what is playing right now.", null));
            ac.Children.Add(appList);
            appsEmpty = EmptyState(G.Volume, "Nothing is playing here", "Apps appear as soon as they open sound on this device.");
            appsEmpty.Visibility = Visibility.Collapsed;
            ac.Children.Add(appsEmpty);
            appsCard = K.Card(ac);
            Body.Children.Add(appsCard);

            noAudio.Visibility = Visibility.Collapsed;
            Body.Children.Add(noAudio);

            meterTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            meterTimer.Tick += (o, e) => ReadMeters();
            sessionsSoon = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            sessionsSoon.Tick += (o, e) => { sessionsSoon.Stop(); ReloadSessions(); };
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return starting; } }

        static Slider NewSlider(string name)
        {
            var s = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(s, name);
            return s;
        }

        static Button MuteButton(Action click)
        {
            var b = K.GlyphBtn(G.Volume, "Mute", (o, e) => click());
            b.SetResourceReference(Control.ForegroundProperty, "TextDim");
            b.Margin = new Thickness(-8, 0, K.S1, 0);   // the glyph lines up with the label column edge
            return b;
        }

        static void ShowMute(Button b, bool muted, string what)
        {
            ((TextBlock)b.Content).Text = muted ? G.Mute : G.Volume;
            b.SetResourceReference(Control.ForegroundProperty, muted ? "Warn" : "TextDim");
            b.ToolTip = (muted ? "Unmute " : "Mute ") + what;
            System.Windows.Automation.AutomationProperties.SetName(b, (muted ? "Unmute " : "Mute ") + what);
        }

        /// <summary>[mute] [slider over a level meter] [value]: the slider stretches and the value sits in the shared value
        /// column at the card's right edge (the same x as every other slider row).</summary>
        static Grid LevelRow(Button mute, Slider s, Meter m, TextBlock val)
        {
            var g = new Grid { MinHeight = 32 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(mute);
            var col = new Grid { VerticalAlignment = VerticalAlignment.Center };
            col.Children.Add(s);
            // the level bar spans exactly the slider's track (the track runs the slider's full width)
            m.VerticalAlignment = VerticalAlignment.Bottom; m.Margin = new Thickness(0, 0, 0, -2);
            col.Children.Add(m);
            Grid.SetColumn(col, 1); g.Children.Add(col);
            Grid.SetColumn(val, 2); g.Children.Add(val);
            return g;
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
                if (t.IsFaulted) { ShowNoAudio("Windows audio is not answering", K.Friendly(t.Exception)); return; }
                var m = t.Result.Item1;
                if (gen != generation || !shown) { Task.Run(() => { try { m.Dispose(); } catch { } }); return; }
                mixer = m;
                var me = m;
                m.Changed += (s, e) => Root.Dispatcher.BeginInvoke(new Action(() => { if (mixer == me) OnMixerChanged(e); }));
                ApplyEndpoints(t.Result.Item2);
                meterTimer.Start();
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        void ShowNoAudio(string title, string text)
        {
            outputCard.Visibility = Visibility.Collapsed; appsCard.Visibility = Visibility.Collapsed;
            noAudio.Children.Clear();
            noAudio.Children.Add(K.Card(EmptyState(G.Mute, title, text)));
            noAudio.Visibility = Visibility.Visible;
        }

        // ------------------------------------------------------------------ endpoints
        void ApplyEndpoints(List<AudioEndpointInfo> list)
        {
            endpoints = list ?? new List<AudioEndpointInfo>();
            if (endpoints.Count == 0)
            {
                ShowNoAudio("No playback device", "Windows has no active speakers or headphones right now. Plug one in or turn your headset on.");
                endpointId = null;
                return;
            }
            noAudio.Visibility = Visibility.Collapsed;
            outputCard.Visibility = Visibility.Visible; appsCard.Visibility = Visibility.Visible;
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
                    var it = K.ComboItem(e.Name, e.Id, e.Name + (e.IsDefault ? "\nDefault playback device" : "") + (e.IsDefaultCommunications ? "\nDefault for calls" : ""));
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
            appsEmpty.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        AppRow MakeRow(AudioSessionInfo s)
        {
            var r = new AppRow { Key = s.Key };
            var g = new Grid { Margin = new Thickness(0, K.S1, 0, K.S1) };
            g.ColumnDefinitions.Add(K.LabelColumn());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var who = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, K.S3, 0) };
            who.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            who.ColumnDefinitions.Add(new ColumnDefinition());
            r.Icon = new Image { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            RenderOptions.SetBitmapScalingMode(r.Icon, BitmapScalingMode.HighQuality);
            r.Glyph = K.Glyph(s.IsSystemSounds ? G.Speaker : G.App, 16, "TextDim");
            who.Children.Add(r.Glyph); who.Children.Add(r.Icon);
            r.Name = K.T(s.DisplayName, K.FsBody, "Text");
            r.Name.TextWrapping = TextWrapping.NoWrap; r.Name.TextTrimming = TextTrimming.CharacterEllipsis;
            r.Name.VerticalAlignment = VerticalAlignment.Center; r.Name.Margin = new Thickness(K.S2, 0, 0, 0);
            Grid.SetColumn(r.Name, 1); who.Children.Add(r.Name);
            g.Children.Add(who);
            r.Slider = NewSlider("Volume of " + s.DisplayName);
            r.Val = K.ValueText(K.ValueCol);
            r.Meter = K.Meter();
            var row = r;
            r.Mute = MuteButton(() => SetAppMute(row, !row.Muted));
            r.Slider.ValueChanged += (o, e) =>
            {
                row.Val.Text = Math.Round(row.Slider.Value) + "%";
                if (silent || mixer == null || endpointId == null) return;
                var m = mixer; string id = endpointId; int v = (int)Math.Round(row.Slider.Value);
                Send("vol:" + id + "|" + row.Key, () => m.SetSessionVolume(id, row.Key, v));
            };
            var lr = LevelRow(r.Mute, r.Slider, r.Meter, r.Val);
            Grid.SetColumn(lr, 1); g.Children.Add(lr);
            r.Root = g;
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
            r.Name.SetResourceReference(TextBlock.ForegroundProperty, "Text");   // idle apps read normally; only their bar stays quiet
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
                masterMeter.Set(masterMuted ? 0 : peaks.Endpoint(endpointId));
                foreach (var r in rows.Values) r.Meter.Set(peaks.Session(endpointId, r.Key));
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }
    }
}

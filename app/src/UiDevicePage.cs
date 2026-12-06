// UiDevicePage.cs - one page per present device, composed from capability cards (UiCards.cs). C# 5.
// The page knows nothing about protocols: it asks the device for capabilities (device.Cap<T>()) and shows one card per
// capability. A new driver whose devices implement existing capability interfaces gets a full page without UI edits.
// Every device call runs on that device's DeviceRegistry worker (reg.Run); results come back on the UI thread.
// A page also stands in for a candidate that is present but not open (receiver plugged in, headset asleep): it then shows
// the registry's reason and updates by itself when the device opens (the window swaps in the device's page).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Perifericious
{
    sealed class UiDevicePage : UiPage
    {
        public readonly string Id;
        readonly DeviceRegistry reg;
        readonly TaskScheduler ui;
        readonly Action requestScan;
        readonly List<UiCard> cards = new List<UiCard>();
        readonly Grid stateView;
        readonly TextBlock stateGlyph, stateTitle, stateMsg;
        readonly Button retry, allow;
        DevState state = DevState.Probing;
        DeviceHero hero;
        string battery, extraSub;
        bool refreshing;
        DateTime lastRefresh = DateTime.MinValue;
        // "iCUE is running" notice at the top of the page (VendorApps); dismissed apps stay hidden for this session
        Border vendorBar;
        TextBlock vendorText, stateVendor;   // stateVendor: the same notice in the "not answering" view (the app may hold the device)
        string vendorApp;
        static readonly HashSet<string> dismissedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>True while values read from the device are pushed into controls (their change handlers must not write).</summary>
        public bool Rendering;
        /// <summary>Last firmware read (update check), or null.</summary>
        public string Firmware;

        public IDevice Device { get; private set; }
        public CandidateStatus Candidate { get; private set; }
        public SupportedModel Model { get { return Device != null ? Device.Model : Candidate != null ? Candidate.Model : null; } }
        public DeviceKind Kind { get; private set; }
        public string Name { get; private set; }

        sealed class CardError { public string Message; }

        sealed class Snap
        {
            public BatteryReading Battery;
            public Reading<string> Firmware = Reading<string>.Unknown("not read");
            public Reading<bool> Mic = Reading<bool>.Unknown("not read");
            public bool? SoftwareMode;
            public string Extra;
            public object[] Cards;
            public string Asleep;
        }

        UiDevicePage(string id, DeviceRegistry reg, Action requestScan, string glyph) : base("", glyph)
        {
            Id = id; this.reg = reg; this.requestScan = requestScan;
            ui = TaskScheduler.FromCurrentSynchronizationContext();
            // long model names ("Legion Pro 5 2024 4-zone keyboard") wrap to a second line in a narrow window, never "..."
            TitleText.TextWrapping = TextWrapping.Wrap; TitleText.TextTrimming = TextTrimming.None;
            var sp = StateBlock(glyph, "Accent", out stateGlyph, out stateTitle, out stateMsg);
            stateVendor = K.T("", K.FsBody, "Text"); stateVendor.TextAlignment = TextAlignment.Center; stateVendor.HorizontalAlignment = HorizontalAlignment.Center;
            stateVendor.Margin = new Thickness(0, K.S3, 0, 0); stateVendor.Visibility = Visibility.Collapsed;
            sp.Children.Add(stateVendor);
            retry = K.IconBtn(G.Refresh, "Retry", null, (o, e) => Retry());
            retry.HorizontalAlignment = HorizontalAlignment.Center; retry.Margin = new Thickness(0, K.S4, 0, 0);
            sp.Children.Add(retry);
            // a candidate whose model comes from a local device file: nothing is sent until the user says so (this session only)
            allow = K.IconBtn(G.Check, "Connect", "AccentBtn", (o, e) => AskAllowLocal());
            allow.HorizontalAlignment = HorizontalAlignment.Center; allow.Margin = new Thickness(0, K.S4, 0, 0);
            allow.Visibility = Visibility.Collapsed;
            sp.Children.Add(allow);
            stateView = new Grid(); stateView.Children.Add(sp);
            ContentHost.Children.Add(stateView);
            Scroll.Visibility = Visibility.Collapsed;
            retry.Visibility = Visibility.Hidden;
            SubText.Text = "Connecting...";
        }

        /// <summary>Page for an open device: one card per capability it has.</summary>
        public static UiDevicePage ForDevice(string id, DeviceRegistry reg, IDevice d, Action requestScan)
        {
            var p = new UiDevicePage(id, reg, requestScan, G.ForKind(d.Kind));
            p.Device = d; p.Kind = d.Kind;
            p.Name = K.ShortName(d.Model, d.Kind.ToString());
            p.NavTitle = p.Name; p.TitleText.Text = p.Name; p.TitleText.ToolTip = p.Name;
            p.hero = new DeviceHero(d);
            if (d.Model != null && VendorApps.Knows(d.Model.Vendor)) p.Body.Children.Add(p.VendorNotice());
            p.Body.Children.Add(p.hero.Root);
            p.cards.AddRange(UiCards.For(p, d));
            foreach (var c in p.cards) p.Body.Children.Add(c.Root);
            if (p.cards.Count == 0)
            {
                var none = K.Card(EmptyState(G.Info, "Nothing to set here", "Perifericious shows what this " + K.KindWord(d.Kind) + " reports in the header above."));
                p.Body.Children.Add(none);
            }
            p.SetTags();
            return p;
        }

        /// <summary>Page for a candidate that is present but not open (asleep, opening, refused).</summary>
        public static UiDevicePage ForCandidate(string id, DeviceRegistry reg, CandidateStatus c, DeviceKind kind, Action requestScan)
        {
            var p = new UiDevicePage(id, reg, requestScan, G.ForKind(kind));
            p.Kind = kind;
            p.Name = K.ShortName(c.Model, StripIds(c.Label));
            p.NavTitle = p.Name; p.TitleText.Text = p.Name; p.TitleText.ToolTip = p.Name;
            p.SetTags();
            p.UpdateCandidate(c);
            return p;
        }

        /// <summary>Calm warning bar above the hero card (hidden until VendorApps finds the vendor's app running).</summary>
        Border VendorNotice()
        {
            var g = K.Glyph(G.Warning, 14, "Warn"); g.VerticalAlignment = VerticalAlignment.Top; g.Margin = new Thickness(0, 2, 0, 0);
            g.ToolTip = "Perifericious only checks whether it is running. It never closes it for you.";
            vendorText = K.T("", K.FsBody, "Text"); vendorText.VerticalAlignment = VerticalAlignment.Center; vendorText.Margin = new Thickness(K.S3, 0, K.S3, 0);
            var close = K.GlyphBtn(G.Close, "Hide until Perifericious restarts", (o, e) =>
            {
                if (vendorApp != null) dismissedApps.Add(vendorApp);
                vendorBar.Visibility = Visibility.Collapsed;
            });
            close.VerticalAlignment = VerticalAlignment.Center;
            close.SetResourceReference(Control.ForegroundProperty, "TextDim");
            var mg = new Grid();
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mg.ColumnDefinitions.Add(new ColumnDefinition());
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var gl = new Grid { VerticalAlignment = VerticalAlignment.Center }; gl.Children.Add(g);
            mg.Children.Add(gl);
            Grid.SetColumn(vendorText, 1); mg.Children.Add(vendorText);
            Grid.SetColumn(close, 2); mg.Children.Add(close);
            vendorBar = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(K.S4, K.S1, K.S1, K.S1), Margin = new Thickness(0, 0, 0, K.S3), Child = mg, Visibility = Visibility.Collapsed };
            vendorBar.SetResourceReference(Border.BackgroundProperty, "WarnSoft");
            return vendorBar;
        }

        /// <summary>UI thread: asks VendorApps (cached, scans off the UI thread) and shows or hides the notice: the bar above
        /// the hero card when the page shows a read, a line in the "not answering" view when the device does not answer
        /// (the app may be holding it). Demo devices (and candidates with --offline) never look at real processes.</summary>
        void CheckVendorApp()
        {
            var m = Model;
            if (m == null || !VendorApps.Knows(m.Vendor)) return;
            bool demo = Device != null ? Device.IsDemo : AppOptions.Offline;
            VendorApps.Check(m.Vendor, demo, (app, how) =>
            {
                vendorApp = app;
                bool show = app != null && !dismissedApps.Contains(app);
                if (vendorBar != null)
                {
                    if (show) vendorText.Text = app + " is running. It can change these settings back. " + how + " for the best results.";
                    vendorBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                }
                if (show) stateVendor.Text = app + " is running and may be using this " + K.KindWord(Kind) + ". " + how + ", then press Retry.";
                stateVendor.Visibility = show && state == DevState.Asleep ? Visibility.Visible : Visibility.Collapsed;
            });
        }

        static string StripIds(string label)
        {
            if (string.IsNullOrEmpty(label)) return "Device";
            int i = label.LastIndexOf(" (", StringComparison.Ordinal);
            return i > 3 ? label.Substring(0, i) : label;
        }

        void SetTags()
        {
            TitleTags.Children.Clear();
            var m = Model;
            if (Device != null && Device.IsDemo)
                TitleTags.Children.Add(K.Tag("Demo", "Accent", "AccentSoft", "A pretend device for trying Perifericious (--demo). Nothing is sent to any hardware."));
            if (m != null && !m.VerifiedOnHardware)
                TitleTags.Children.Add(K.Tag("Untested model", "TextDim", "NeutralSoft",
                    m.FromLocalFile ? "From a local device file" + (string.IsNullOrEmpty(m.PackFile) ? "" : ": " + m.PackFile) + ". Built from open-source protocol notes; tell us if something is off."
                                    : "Built from open-source protocol notes; tell us if something is off"));
        }

        public override DevState NavState { get { return state; } }
        public override string NavBattery { get { return state == DevState.Connected ? battery : null; } }
        public override bool Busy { get { return refreshing; } }
        public override string NavTip
        {
            get
            {
                var m = Model;
                string who = m != null ? m.Vendor + " " + m.Name : Name;
                if (Device != null && Device.IsDemo) who += " (demo)";
                return who;
            }
        }

        public override void OnShown()
        {
            if ((DateTime.Now - lastRefresh).TotalSeconds > 5) Refresh(false);
        }

        public override void OnTick() { Refresh(false); }

        // the page is dropped (device gone) or the app closes: cards stop what they run (Sidetone boost's audio thread)
        public override void Close()
        {
            foreach (var c in cards) { try { c.Close(); } catch { } }
        }

        void Retry()
        {
            // an open device that stopped answering may hold a stale handle (sleep / resume, USB reset): close and open it again
            if (Device != null && state == DevState.Asleep) { reg.Reopen(Device); return; }
            if (requestScan != null) requestScan();
            Refresh(true);
        }

        void AskAllowLocal()
        {
            var c = Candidate;
            if (c == null) return;
            var m = c.Model;
            UiMainWindow.Ask("Connect to " + Name + "?",
                "This model comes from a local device file" + (m != null && !string.IsNullOrEmpty(m.PackFile) ? " (" + m.PackFile + ")" : "") +
                ", not from Perifericious itself. It is untested: Perifericious will send it the commands of the " + c.DriverId +
                " driver that the file selects.\n\nOnly continue if you trust the file and it describes this exact device. " +
                "Perifericious asks again next time it starts.",
                "Connect", () => { allow.IsEnabled = false; reg.AllowLocal(c.DriverId, c.Key); });
        }

        // ------------------------------------------------------------------ candidate state
        public void UpdateCandidate(CandidateStatus c)
        {
            Candidate = c;
            if (Device != null) return;
            lastRefresh = DateTime.Now;
            string st = c.State ?? "";
            if (c.NeedsConsent)
                SetState(DevState.Asleep, "Waiting for your OK\n" + st.TrimEnd('.') + ".");
            else if (st.StartsWith("Opening", StringComparison.Ordinal))
                SetState(DevState.Probing, "Connecting to " + Name + "...\nAsking the device for its settings.");
            else
                SetState(DevState.Asleep, AsleepTitle() + "\n" + Explain(st));
            if (!c.NeedsConsent) CheckVendorApp();
            allow.Visibility = c.NeedsConsent ? Visibility.Visible : Visibility.Collapsed;
            allow.IsEnabled = true;
            if (c.NeedsConsent) retry.Visibility = Visibility.Collapsed;
            RaiseStatus();
        }

        string AsleepTitle()
        {
            switch (Kind)
            {
                case DeviceKind.Headset: return "Headset asleep or off";
                case DeviceKind.Mouse: return "Mouse asleep";
                case DeviceKind.Keyboard: return "Keyboard not available";
                default: return Name + " is not answering";
            }
        }

        static string Explain(string reason)
        {
            reason = (reason ?? "").Trim().TrimEnd('.');
            if (reason.Length == 0) reason = "The device did not answer";
            return reason + ". This page updates by itself.";
        }

        // ------------------------------------------------------------------ refresh
        public void Refresh(bool full)
        {
            var d = Device;
            if (d == null) { if (Candidate != null) UpdateCandidate(Candidate); return; }
            if (refreshing) return;
            refreshing = true;
            if (state != DevState.Connected) retry.IsEnabled = false;
            var cs = cards.ToArray();
            bool first = lastRefresh == DateTime.MinValue;
            reg.Run(d, () => ReadAll(d, cs, full || first)).ContinueWith(t =>
            {
                refreshing = false;
                lastRefresh = DateTime.Now;
                retry.IsEnabled = true;
                if (t.IsFaulted)
                {
                    SetState(DevState.Asleep, AsleepTitle() + "\n" + Explain(K.Friendly(t.Exception)));
                    CheckVendorApp();   // the vendor app holding the device is a likely reason
                    RaiseStatus();
                    return;
                }
                var s = t.Result;
                if (s.Asleep != null) { SetState(DevState.Asleep, AsleepTitle() + "\n" + Explain(s.Asleep)); CheckVendorApp(); RaiseStatus(); return; }
                SetState(DevState.Connected, null);
                Rendering = true;
                try { Render(s, cs); }
                finally { Rendering = false; }
                RaiseStatus();
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        /// <summary>Worker thread: header values, then every card's Read. A DeviceException means "not answering".</summary>
        Snap ReadAll(IDevice d, UiCard[] cs, bool full)
        {
            var s = new Snap { Cards = new object[cs.Length] };
            try
            {
                var bat = d.Cap<IBattery>();
                if (bat != null) s.Battery = bat.ReadBattery();
                var fw = d.Cap<IFirmwareInfo>();
                if (fw != null) s.Firmware = fw.ReadFirmware();
                var mic = d.Cap<IMicState>();
                if (mic != null) s.Mic = mic.ReadMicMuted();
                // app (software) / device (hardware) control mode, for devices that report it (IControlMode)
                var cm = d.Cap<IControlMode>();
                if (cm != null) { var r = cm.ReadAppControl(); if (r.Known) s.SoftwareMode = r.Value; }
                if (extraSub == null) s.Extra = UiCards.ExtraSubtitle(d);
                for (int i = 0; i < cs.Length; i++)
                {
                    try { s.Cards[i] = cs[i].Read(d, full); }
                    catch (DeviceException) { throw; }
                    catch (Exception ex) { s.Cards[i] = new CardError { Message = cs[i].Title + ": " + ex.Message }; }
                }
            }
            catch (DeviceException ex) { s.Asleep = ex.Message; }
            return s;
        }

        void Render(Snap s, UiCard[] cs)
        {
            var d = Device;
            var m = d.Model;
            TitleText.Text = Name;
            if (s.Extra != null) extraSub = s.Extra;

            string fw = s.Firmware.Known ? s.Firmware.Value : null;
            if (fw != null) { int comma = fw.IndexOf(','); if (comma > 0) fw = fw.Substring(0, comma); fw = fw.Trim(); }
            Firmware = string.IsNullOrEmpty(fw) ? null : fw;
            // header: vendor + kind ("Corsair headset") and any extra facts; connection, battery, mic and firmware live in
            // the hero card right under it
            var parts = new List<string>();
            string kindWord = K.KindWord(Kind);
            parts.Add(m != null && !string.IsNullOrEmpty(m.Vendor) ? m.Vendor + " " + kindWord : K.Cap(kindWord));
            // "Per-key RGB; ISO layout; 101 keys" goes into the hero's Lighting fact; anything else stays here
            string lightSub = null;
            const string perKey = "Per-key RGB";
            if (!string.IsNullOrEmpty(extraSub) && extraSub.StartsWith(perKey, StringComparison.Ordinal))
                lightSub = extraSub.Substring(perKey.Length).Trim().TrimStart('\u00B7').Trim();
            else if (!string.IsNullOrEmpty(extraSub)) parts.Add(extraSub);
            string st = d.StateText;
            if (!d.IsDemo && !string.IsNullOrEmpty(st) && st != "Connected") parts.Add(st);
            SubText.Text = string.Join(K.Dot, parts);

            HeaderRight.Children.Clear();
            battery = null;
            if (s.Battery != null && s.Battery.Percent.Known) battery = Math.Round(s.Battery.Percent.Value).ToString("0") + "%";
            if (hero != null) hero.Show(s.Battery, s.Mic, s.SoftwareMode, Firmware, Kind, lightSub);

            ChipRow.Children.Clear();
            ChipRow.Visibility = Visibility.Collapsed;

            var errors = new List<string>();
            for (int i = 0; i < cs.Length; i++)
            {
                var ce = s.Cards[i] as CardError;
                if (ce != null) { errors.Add(ce.Message); continue; }
                try { cs[i].Render(s.Cards[i]); }
                catch (Exception ex) { errors.Add(cs[i].Title + ": " + ex.Message); }
            }
            if (errors.Count > 0) ShowError(errors[0]);
            CheckVendorApp();
        }

        void SetState(DevState s, string message)
        {
            state = s;
            bool ok = s == DevState.Connected;
            if (s != DevState.Asleep) stateVendor.Visibility = Visibility.Collapsed;
            Scroll.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            stateView.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            HeaderRight.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            ChipRow.Visibility = ok && ChipRow.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!ok)
            {
                string[] parts = (message ?? "").Split(new[] { '\n' }, 2);
                stateTitle.Text = parts[0];
                stateMsg.Text = parts.Length > 1 ? parts[1] : "";
                stateGlyph.SetResourceReference(TextBlock.ForegroundProperty, s == DevState.Asleep ? "Warn" : "Accent");
                retry.Visibility = s == DevState.Probing ? Visibility.Hidden : Visibility.Visible;
                SubText.Text = s == DevState.Asleep ? "Not answering" : s == DevState.Probing ? "Connecting..." : "Not connected";
                if (Model != null && !string.IsNullOrEmpty(Model.Vendor)) SubText.Text = Model.Vendor + K.Dot + SubText.Text;
                TitleText.Text = Name;
            }
        }

        // ------------------------------------------------------------------ writes (cards call these)
        /// <summary>Runs act on the device worker. Errors appear inline and trigger a re-read (a sleeping device shows as asleep).
        /// always (if given) runs first on the UI thread whatever the outcome.</summary>
        public void Write<R>(string what, Func<IDevice, R> act, Action<R> ok, Action always)
        {
            var d = Device;
            if (d == null)
            {
                if (always != null) always();
                ShowError((what == null ? "" : what + ": ") + Name + " is not connected");
                return;
            }
            reg.Run(d, () => act(d)).ContinueWith(t =>
            {
                if (always != null) always();
                if (t.IsFaulted)
                {
                    var ex = t.Exception.GetBaseException();
                    ShowError((what == null ? "" : what + ": ") + K.Friendly(ex));
                    if (ex is DeviceException) Refresh(false);
                    return;
                }
                if (ok == null) return;
                bool old = Rendering;
                Rendering = true;   // results pushed into controls must not trigger another write
                try { ok(t.Result); }
                catch (Exception ex) { ShowError(K.Friendly(ex)); }
                finally { Rendering = old; }
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        public void Write<R>(string what, Func<IDevice, R> act, Action<R> ok) { Write(what, act, ok, null); }

        public void Write(string what, Action<IDevice> act, Action ok)
        {
            Write<bool>(what, d => { act(d); return true; }, _ => { if (ok != null) ok(); }, null);
        }

        public T FindCard<T>() where T : UiCard { return cards.OfType<T>().FirstOrDefault(); }
    }

    // ======================================================================== hero card
    /// <summary>The first card of a device page: a battery ring (or the device's icon when it has no battery) and a row of
    /// read-only facts (connection, microphone, who is in control, firmware). Nothing in it is clickable.</summary>
    sealed class DeviceHero
    {
        public readonly Border Root;
        readonly IDevice dev;
        readonly BatteryRing ring;
        readonly FrameworkElement tile;
        readonly WrapPanel facts;
        readonly string lighting;

        public DeviceHero(IDevice d)
        {
            dev = d;
            // what kind of lighting it has, from its capabilities (a fact, not a setting)
            var zl = d.Cap<IZoneLighting>();
            if (d.Cap<IPerKeyEffects>() != null) lighting = "Per-key RGB";
            else if (zl != null && zl.OnOffOnly) lighting = "On / off";
            else if (zl != null && zl.Zones != null && zl.Zones.Length > 1) lighting = zl.Zones.Length + " RGB zones";
            else if (zl != null) lighting = "RGB";
            else if (d.Cap<IBrightness>() != null) lighting = "Backlight";
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            ring = new BatteryRing(88) { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            tile = DeviceTile(G.ForKind(d.Kind), 88);
            g.Children.Add(ring); g.Children.Add(tile);
            facts = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S6, 0, 0, 0) };
            Grid.SetColumn(facts, 1); g.Children.Add(facts);
            facts.SizeChanged += (o, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) Spread(); };
            Root = K.Card(g);
            Root.Visibility = Visibility.Collapsed;   // shown with the first read
        }

        /// <summary>UI thread: show the header values of one read.</summary>
        public void Show(BatteryReading b, Reading<bool> mic, bool? appControl, string firmware, DeviceKind kind, string lightingSub)
        {
            Root.Visibility = Visibility.Visible;
            ring.Visibility = b != null ? Visibility.Visible : Visibility.Collapsed;
            tile.Visibility = b != null ? Visibility.Collapsed : Visibility.Visible;
            if (b != null) ring.Set(b);

            facts.Children.Clear();
            facts.Children.Add(Fact("Connection", "Connected", "Good", RouteText(), null));
            if (mic.Known)
                facts.Children.Add(Fact("Microphone", mic.Value ? "Muted" : "Live", mic.Value ? "Warn" : "Good", mic.Value ? "Boom up" : null, null));
            if (appControl.HasValue)
                facts.Children.Add(Fact("In control", appControl.Value ? "Perifericious" : "The " + K.KindWord(kind), null, null,
                    appControl.Value ? "Perifericious sets this " + K.KindWord(kind) + "'s lighting and settings (software mode)."
                                     : "The " + K.KindWord(kind) + " uses the settings stored on it (hardware mode)."));
            if (lighting != null) facts.Children.Add(Fact("Lighting", lighting, null, string.IsNullOrEmpty(lightingSub) ? null : lightingSub, null));
            if (!string.IsNullOrEmpty(firmware)) facts.Children.Add(Fact("Firmware", firmware, null, null, null));
            // a device that reports little still gets a full row: its support level (only when there is room for it)
            var m = dev.Model;
            if (m != null && facts.Children.Count < 4)
                facts.Children.Add(m.VerifiedOnHardware
                    ? Fact("Support", "Verified", "Good", null, "Tested by the Perifericious project on real hardware.")
                    : Fact("Support", "Untested", "Neutral", null, "Built from open-source protocol notes. Tell us if something is off."));
            Spread();
        }

        /// <summary>With only a few facts, spread them evenly across the card instead of bunching them on the left
        /// (as long as each still fits on its line).</summary>
        void Spread()
        {
            int n = facts.Children.Count;
            double avail = facts.ActualWidth, w = double.NaN;
            if (n > 0 && n <= 3 && avail > 0)
            {
                double need = 0;
                foreach (UIElement c in facts.Children) { c.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); need = Math.Max(need, c.DesiredSize.Width); }
                double each = Math.Floor(avail / n);
                if (each >= need) w = each;
            }
            if (!(double.IsNaN(w) && double.IsNaN(facts.ItemWidth)) && w != facts.ItemWidth) facts.ItemWidth = w;
        }

        string RouteText()
        {
            if (dev.IsDemo) return "Demo device";
            string r = dev.Route;
            if (string.IsNullOrEmpty(r)) return null;
            if (r.StartsWith("Built-in", StringComparison.OrdinalIgnoreCase)) return "Built into this PC";
            return r;
        }

        /// <summary>One fact: small caps caption, a semibold value (with an optional status dot), an optional quiet line.</summary>
        static FrameworkElement Fact(string caption, string value, string dot, string sub, string tip)
        {
            var sp = new StackPanel { Margin = new Thickness(0, K.S1, K.S4, K.S1), MinWidth = 88, ToolTip = tip };
            sp.Children.Add(K.Caption(caption));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, K.S1, 0, 0) };
            if (dot != null)
            {
                var e = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, K.S2, 0) };
                e.SetResourceReference(Shape.FillProperty, dot);
                row.Children.Add(e);
            }
            var v = K.T(value, K.FsCard, "Text", FontWeights.SemiBold); v.TextWrapping = TextWrapping.NoWrap;
            row.Children.Add(v);
            sp.Children.Add(row);
            if (!string.IsNullOrEmpty(sub))
            {
                var t = K.T(sub, K.FsSmall, "TextDim"); t.TextWrapping = TextWrapping.NoWrap; t.Margin = new Thickness(0, 2, 0, 0);
                sp.Children.Add(t);
            }
            return sp;
        }

        /// <summary>Round icon tile for devices without a battery: gradient ring, tinted centre, the device glyph.</summary>
        static FrameworkElement DeviceTile(string glyph, double size)
        {
            var g = new Grid { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
            var ring = new Ellipse { StrokeThickness = 2 };
            ring.SetResourceReference(Shape.StrokeProperty, "AccentGradientD");
            var fill = new Ellipse { Margin = new Thickness(8) };
            fill.SetResourceReference(Shape.FillProperty, "AccentSoft");
            var gl = K.Glyph(glyph, 34, "Accent"); gl.HorizontalAlignment = HorizontalAlignment.Center;
            g.Children.Add(ring); g.Children.Add(fill); g.Children.Add(gl);
            return g;
        }
    }

    /// <summary>Battery level as a ring: a gradient arc on a track (Warn at 30 % and below, Bad at 15 % and below), the
    /// percent in the middle and "Charging" with a bolt while it charges. Redrawn only when a reading arrives.</summary>
    sealed class BatteryRing : Grid
    {
        const double Thick = 8;
        readonly double size;
        readonly Path arc;
        readonly TextBlock pct, cap, bolt;

        public BatteryRing(double size)
        {
            this.size = size;
            Width = size; Height = size;
            var track = new Ellipse { StrokeThickness = Thick };
            track.SetResourceReference(Shape.StrokeProperty, "Track");
            Children.Add(track);
            arc = new Path { StrokeThickness = Thick, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
            Children.Add(arc);
            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            pct = K.Display("", 22); pct.HorizontalAlignment = HorizontalAlignment.Center; pct.TextWrapping = TextWrapping.NoWrap;
            var capRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            bolt = K.Glyph("\uE945", 10, "Good"); bolt.Margin = new Thickness(0, 1, 3, 0);
            cap = K.T("", K.FsCaption, "TextFaint", FontWeights.SemiBold); cap.TextWrapping = TextWrapping.NoWrap;
            capRow.Children.Add(bolt); capRow.Children.Add(cap);
            mid.Children.Add(pct); mid.Children.Add(capRow);
            Children.Add(mid);
            System.Windows.Automation.AutomationProperties.SetName(this, "Battery");
        }

        public void Set(BatteryReading b)
        {
            bool charging = b.Charging.Known && b.Charging.Value;
            bolt.Visibility = charging ? Visibility.Visible : Visibility.Collapsed;
            cap.SetResourceReference(TextBlock.ForegroundProperty, charging ? "Good" : "TextFaint");
            if (!b.Percent.Known)
            {
                arc.Data = null;
                pct.Text = "\u2013";
                cap.Text = charging ? "Charging" : "No reading";
                ToolTip = "Battery level unavailable right now" + (string.IsNullOrEmpty(b.Percent.Why) ? "" : " (" + b.Percent.Why + ")");
                return;
            }
            double p = Math.Max(0, Math.Min(100, b.Percent.Value));
            string text = Math.Round(p).ToString("0") + "%";
            pct.Text = text;
            cap.Text = charging ? "Charging" : "Battery";
            arc.SetResourceReference(Shape.StrokeProperty, p <= 15 ? "Bad" : p <= 30 ? "Warn" : "AccentGradientD");
            arc.Data = Arc(p / 100.0);
            ToolTip = "Battery " + text + (charging ? ", charging" : "");
            System.Windows.Automation.AutomationProperties.SetName(this, "Battery " + text + (charging ? ", charging" : ""));
        }

        /// <summary>Clockwise arc from the top for fraction f of a full turn (a full ring at 100 %).</summary>
        Geometry Arc(double f)
        {
            double r = (size - Thick) / 2, c = size / 2;
            f = Math.Max(0.002, f);
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                var start = new Point(c, c - r);
                ctx.BeginFigure(start, false, false);
                if (f >= 0.999)
                {
                    ctx.ArcTo(new Point(c, c + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                    ctx.ArcTo(start, new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
                }
                else
                {
                    double a = f * 2 * Math.PI;
                    ctx.ArcTo(new Point(c + r * Math.Sin(a), c - r * Math.Cos(a)), new Size(r, r), 0, f > 0.5, SweepDirection.Clockwise, true, true);
                }
            }
            g.Freeze();
            return g;
        }
    }
}

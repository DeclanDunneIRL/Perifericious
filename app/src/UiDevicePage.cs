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

namespace OpenPeriph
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
        string battery, extraSub;
        bool refreshing;
        DateTime lastRefresh = DateTime.MinValue;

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
            var sp = StateBlock(glyph, "TextFaint", out stateGlyph, out stateTitle, out stateMsg);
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
            p.cards.AddRange(UiCards.For(p, d));
            foreach (var c in p.cards) p.Body.Children.Add(c.Root);
            if (p.cards.Count == 0)
            {
                var none = K.Card(EmptyState(G.Info, "Nothing to set here", "OpenPeriph shows what this " + K.KindWord(d.Kind) + " reports in the header above."));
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
                TitleTags.Children.Add(K.Tag("Demo", "Accent", "AccentSoft", "A pretend device for trying OpenPeriph (--demo). Nothing is sent to any hardware."));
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
                ", not from OpenPeriph itself. It is untested: OpenPeriph will send it the commands of the " + c.DriverId +
                " driver that the file selects.\n\nOnly continue if you trust the file and it describes this exact device. " +
                "OpenPeriph asks again next time it starts.",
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
                    RaiseStatus();
                    return;
                }
                var s = t.Result;
                if (s.Asleep != null) { SetState(DevState.Asleep, AsleepTitle() + "\n" + Explain(s.Asleep)); RaiseStatus(); return; }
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
            var parts = new List<string>();
            if (m != null && !string.IsNullOrEmpty(m.Vendor)) parts.Add(m.Vendor);
            if (!string.IsNullOrEmpty(d.Route) && !d.IsDemo) parts.Add(d.Route);   // the Demo tag already says it
            if (!string.IsNullOrEmpty(extraSub)) parts.Add(extraSub);
            if (Firmware != null) parts.Add("Firmware " + Firmware);
            string st = d.StateText;
            if (!d.IsDemo && !string.IsNullOrEmpty(st) && st != "Connected") parts.Add(st);
            SubText.Text = string.Join(K.Dot, parts);

            HeaderRight.Children.Clear();
            battery = null;
            if (s.Battery != null)
            {
                bool charging = s.Battery.Charging.Known && s.Battery.Charging.Value;
                if (s.Battery.Percent.Known)
                {
                    battery = Math.Round(s.Battery.Percent.Value).ToString("0") + "%";
                    HeaderRight.Children.Add(BatteryPill(s.Battery.Percent.Value, charging));
                }
                else HeaderRight.Children.Add(UnknownBatteryPill(charging, s.Battery.Percent.Why));
            }

            ChipRow.Children.Clear();
            if (s.Mic.Known)
                ChipRow.Children.Add(Chip(s.Mic.Value ? "Mic muted (boom up)" : "Mic live", s.Mic.Value ? "Warn" : "Good"));
            if (s.SoftwareMode.HasValue) ChipRow.Children.Add(Chip(s.SoftwareMode.Value ? "Controlled by OpenPeriph" : "Controlled by the " + K.KindWord(Kind), "TextFaint"));
            ChipRow.Visibility = ChipRow.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            var errors = new List<string>();
            for (int i = 0; i < cs.Length; i++)
            {
                var ce = s.Cards[i] as CardError;
                if (ce != null) { errors.Add(ce.Message); continue; }
                try { cs[i].Render(s.Cards[i]); }
                catch (Exception ex) { errors.Add(cs[i].Title + ": " + ex.Message); }
            }
            if (errors.Count > 0) ShowError(errors[0]);
        }

        /// <summary>Header status: a coloured dot + plain text (read-only facts, so nothing that looks like a button).</summary>
        static FrameworkElement Chip(string text, string dot)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, K.S4, 0) };
            var e = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, K.S2, 0) };
            e.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dot);
            sp.Children.Add(e);
            var t = K.T(text, K.FsSmall, "TextDim"); t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.NoWrap;
            sp.Children.Add(t);
            return sp;
        }

        void SetState(DevState s, string message)
        {
            state = s;
            bool ok = s == DevState.Connected;
            Scroll.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            stateView.Visibility = ok ? Visibility.Collapsed : Visibility.Visible;
            HeaderRight.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            ChipRow.Visibility = ok && ChipRow.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!ok)
            {
                string[] parts = (message ?? "").Split(new[] { '\n' }, 2);
                stateTitle.Text = parts[0];
                stateMsg.Text = parts.Length > 1 ? parts[1] : "";
                stateGlyph.SetResourceReference(TextBlock.ForegroundProperty, s == DevState.Asleep ? "Warn" : "TextFaint");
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
}

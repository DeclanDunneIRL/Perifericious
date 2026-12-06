// UiMainWindow.cs - the single window: grouped nav rail, page host, polling, confirm dialog, screenshot mode. C# 5, ASCII only.
// Nav rail, in three sections:
//   DEVICES  one entry per present device from DeviceRegistry (name, battery, state dot; a receiver whose device is asleep
//            shows that state), then Bluetooth (only when something is paired). "Searching..." / "No devices" otherwise.
//   AUDIO    feature pages (UiFeatures.cs) with Group = Audio: Mixer, Equalizer.
//   SYSTEM   feature pages with Group = System: Updates, Supported devices, About.
// Feature pages are found by reflection and created on their first visit. Unplugged devices disappear.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Perifericious
{
    sealed class AppOptions
    {
        public string Page;         // headset | keyboard | mouse | bluetooth | <feature id> | <device name text>
        public string Screenshot;   // PNG path: render after load + probe, then exit
        public string Theme;        // light | dark
        public string Size;         // testing: "WxH"
        public string Timing;       // testing: timings file
        public string Scroll;       // testing: scroll the page before the screenshot ("end" or DIPs)
        public double ShotScale;    // testing: render the screenshot at this scale (1.25, 1.5 = what 125 % / 150 % display scaling draws)
        public static bool Offline; // testing: never opens real devices (only --demo devices appear)
        public static bool EqDemo;  // testing: draw the equalizer as if Equalizer APO were installed and enabled (nothing is written)
        public static bool DemoBoost; // testing: demo headsets show Sidetone boost on, with a made-up latency (no audio device is opened)
    }

    /// <summary>Shown while the first scan runs, and when nothing supported is plugged in.</summary>
    sealed class UiWelcomePage : UiPage
    {
        readonly TextBlock glyph, title, msg;
        readonly Button supported;
        public bool Searching = true;

        public UiWelcomePage(Action showSupported) : base("Perifericious", G.Device)
        {
            TitleText.Text = "";
            SubText.Visibility = Visibility.Collapsed;
            ChipRow.Visibility = Visibility.Collapsed;
            Scroll.Visibility = Visibility.Collapsed;
            var sp = StateBlock(G.Device, "Accent", out glyph, out title, out msg);
            supported = K.Primary("Supported devices", (o, e) => showSupported());
            supported.HorizontalAlignment = HorizontalAlignment.Center; supported.Margin = new Thickness(0, K.S6, 0, 0);
            sp.Children.Add(supported);
            ContentHost.Children.Add(sp);
            SetSearching(true);
        }

        public void SetSearching(bool searching)
        {
            Searching = searching;
            title.Text = searching ? "Looking for devices..." : "No supported device found";
            msg.Text = searching ? "" : "Plug in a headset, keyboard or mouse. This window updates by itself. The Mixer and Equalizer work without one.";
            supported.Visibility = searching ? Visibility.Hidden : Visibility.Visible;
            NavTitle = searching ? "Searching..." : "No devices";
            RaiseStatus();
        }

        public override bool ShowsDot { get { return false; } }
    }

    sealed class UiMainWindow : Window
    {
        public const string Version = "0.3.0";
        const double RailWide = 224, RailCompact = 200;
        static UiMainWindow instance;

        /// <summary>One nav entry: a device page, Bluetooth, the welcome page, or a feature (whose page is created on first visit).</summary>
        sealed class NavEntry
        {
            public string Key;
            public NavGroup Group;
            public UiFeature Feature;
            public UiPage Page;
            public RadioButton Button;
            public Ellipse Dot;
            public TextBlock Info, Label, Icon;
            public Border Badge;
            public TextBlock BadgeText;
            public string Title { get { return Page != null ? Page.NavTitle : Feature != null ? Feature.Title : Key; } }
            public string Glyph { get { return Feature != null ? Feature.Glyph : Page != null ? Page.NavGlyph : G.Device; } }
            public string Tip { get { return Page != null && Feature == null ? Page.NavTip : Feature != null ? Feature.Tip : Title; } }
        }

        readonly AppOptions opt;
        readonly Grid root = new Grid();
        readonly Grid pageHost = new Grid();
        readonly Grid overlay = new Grid();
        readonly StackPanel navPanel = new StackPanel { Margin = new Thickness(K.S3, 0, K.S3, K.S3) };
        readonly List<NavEntry> entries = new List<NavEntry>();                      // nav order
        readonly Dictionary<string, NavEntry> byKey = new Dictionary<string, NavEntry>();
        readonly Dictionary<UiPage, NavEntry> byPage = new Dictionary<UiPage, NavEntry>();
        readonly Dictionary<string, UiDevicePage> devPages = new Dictionary<string, UiDevicePage>();
        readonly UiWelcomePage welcome;
        readonly FeatureContext ctx;
        UiBluetoothPage bluetooth;
        DeviceRegistry reg;
        bool scanned, userNavigated;
        string want;                                                              // page to open once it exists
        UiPage current;
        readonly DispatcherTimer poll, fast;
        DateTime fastSince = DateTime.Now, lastScanRequest = DateTime.MinValue;
        readonly Dictionary<UiPage, DevState> lastNavState = new Dictionary<UiPage, DevState>();
        Action confirmAction;

        public UiMainWindow(AppOptions opt)
        {
            instance = this;
            this.opt = opt;
            // screenshot runs (testing) must not take focus: keys typed into another window would otherwise move the nav selection
            if (!string.IsNullOrEmpty(opt.Screenshot)) ShowActivated = false;
            Title = "Perifericious";
            SetResourceReference(StyleProperty, "WinStyle");
            // a sensible default that fits a 1366x768 laptop at 125 %; never larger than the work area
            var wa = SystemParameters.WorkArea;
            Width = Math.Min(1040, Math.Max(820, wa.Width - 48)); Height = Math.Min(720, Math.Max(560, wa.Height - 48));
            MinWidth = 820; MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = UiTheme.Font;
            FontSize = K.FsBody;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            SetResourceReference(BackgroundProperty, "Bg");
            SetResourceReference(ForegroundProperty, "Text");
            root.SetResourceReference(Panel.BackgroundProperty, "Bg");
            ctx = new FeatureContext
            {
                Registry = () => reg,
                LiveVersions = LiveVersions,
                DevicesReady = DevicesReady,
                Devices = () => reg == null ? (IList<IDevice>)new IDevice[0] : reg.Devices.ToList()
            };

            Timing.Mark("win props");
            welcome = new UiWelcomePage(() => OpenFeature("supported", null));
            Timing.Mark("pages");

            var railCol = new ColumnDefinition { Width = new GridLength(RailWide) };
            root.ColumnDefinitions.Add(railCol);
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1) });
            // narrow window (below 900 DIP): a narrower rail and label column leave the controls room to breathe. The compact
            // rail still fits the longest feature label ("Supported devices") on one line.
            SizeChanged += (o, e) =>
            {
                bool compact = e.NewSize.Width < K.CompactWidth;
                railCol.Width = new GridLength(compact ? RailCompact : RailWide);
                K.SetCompact(compact);
            };
            root.ColumnDefinitions.Add(new ColumnDefinition());
            root.Children.Add(BuildRail());
            var div = new Border(); div.SetResourceReference(Border.BackgroundProperty, "Stroke");
            div.Opacity = 0.7;
            Grid.SetColumn(div, 1); root.Children.Add(div);
            var wash = new Border { IsHitTestVisible = false };
            wash.SetResourceReference(Border.BackgroundProperty, "PageWash");
            Grid.SetColumn(wash, 2); root.Children.Add(wash);
            Grid.SetColumn(pageHost, 2); root.Children.Add(pageHost);
            AddPage(welcome);
            SetEntries(BuildEntries());
            Timing.Mark("rail");
            BuildOverlay();
            Grid.SetColumnSpan(overlay, 3);
            root.Children.Add(overlay);
            Content = root;

            // Every device page is re-read each minute (not only the visible one), so the nav rail never shows a stale
            // "connected 80%". Each device has its own registry worker; a page already refreshing skips the tick.
            poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            poll.Tick += (o, e) => { if (WindowState != WindowState.Minimized) foreach (var p in devPages.Values.ToList()) p.OnTick(); if (bluetooth != null && WindowState != WindowState.Minimized) bluetooth.OnTick(); };
            // For 90 s after a change: re-read the visible asleep page every 3 s, and ask the registry to retry candidates
            // that are present but not open (a headset being switched on fills its page quickly).
            fast = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            fast.Tick += (o, e) => FastTick();

            string start = opt.Page ?? UiSettings.Get("lastPage", null);
            want = string.IsNullOrEmpty(start) ? null : start.Trim();
            var feat = want == null ? null : entries.FirstOrDefault(x => x.Feature != null && x.Feature.Matches(want));
            if (feat != null) { Navigate(feat, false); want = null; }
            else Navigate(byPage[welcome], false);

            SourceInitialized += (o, e) =>
            {
                UiTheme.ApplyChrome(this);
                var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (src != null) src.AddHook(WndProc);
            };
            Loaded += OnLoaded;
            ContentRendered += (o, e) => { Timing.Mark("first frame"); if (!string.IsNullOrEmpty(opt.Timing)) Timing.Save(opt.Timing); };
            if (!string.IsNullOrEmpty(opt.Size))
            {
                var wh = opt.Size.ToLowerInvariant().Split('x');
                double sw0, sh0;
                if (wh.Length == 2 && double.TryParse(wh[0], out sw0) && double.TryParse(wh[1], out sh0)) { MinWidth = Math.Min(MinWidth, sw0); MinHeight = Math.Min(MinHeight, sh0); Width = sw0; Height = sh0; }
            }
            StateChanged += (o, e) =>
            {
                if (WindowState == WindowState.Minimized) { poll.Stop(); fast.Stop(); if (current != null) current.OnHidden(); }
                else if (reg != null && !poll.IsEnabled) { poll.Start(); fast.Start(); fastSince = DateTime.Now; if (current != null) current.OnShown(); }
                else if (reg == null && current != null) current.OnShown();
            };
            Closed += (o, e) =>
            {
                poll.Stop(); fast.Stop();
                foreach (var p in byPage.Keys.ToList()) { try { p.OnHidden(); p.Close(); } catch { } }
                var r = reg; reg = null;
                if (r != null) { try { r.Dispose(); } catch { } }   // devices are disposed on their own workers
            };
            PreviewKeyDown += OnKey;
            // back in front: an asleep page re-reads at once (the headset may have been switched on meanwhile)
            Activated += (o, e) =>
            {
                var dp = current as UiDevicePage;
                if (dp != null && dp.Device != null && !dp.Busy && dp.NavState == DevState.Asleep) dp.OnTick();
            };
        }

        DispatcherTimer btDebounce;
        bool timedDevicePage;

        public static void ReportError(Exception ex)
        {
            if (instance != null && instance.current != null) instance.current.ShowError(K.Friendly(ex));
        }

        /// <summary>Opens the in-window confirm dialog from any page.</summary>
        public static void Ask(string title, string body, string ok, Action onOk)
        {
            if (instance != null) instance.Confirm(title, body, ok, onOk);
        }

        /// <summary>Opens a feature page (creating it if needed) and hands it an optional argument, e.g. "equalizer" + a
        /// headset's Windows audio device name.</summary>
        public static void OpenFeature(string id, object arg)
        {
            var w = instance;
            if (w == null) return;
            var e = w.entries.FirstOrDefault(x => x.Feature != null && x.Feature.Matches(id));
            if (e == null) return;
            w.Navigate(e, true);
            if (e.Page != null && arg != null) e.Page.OnArgument(arg);
        }

        void AddPage(UiPage p)
        {
            p.Root.Visibility = Visibility.Collapsed;
            pageHost.Children.Add(p.Root);
            var page = p;
            p.StatusChanged += () => { NavEntry ne; if (byPage.TryGetValue(page, out ne)) UpdateNav(ne); };
        }

        // ------------------------------------------------------------------ registry
        void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(opt.Screenshot)) StartScreenshot();
            if (current != null) current.OnShown();
            // Window is on screen: build the driver catalog and run the first passive scan in the background.
            Task.Run(() =>
            {
                var drivers = DriverCatalog.Drivers.Where(d => !AppOptions.Offline || d.Id == DemoDriver.DriverId).ToList();
                var r = new DeviceRegistry(drivers);
                r.Added += (o, a) => Post(() => OnAdded(a));
                r.Removed += (o, a) => Post(SyncNav);
                r.Changed += (o, a) => Post(SyncNav);
                r.Refresh();   // passive Detect pass; opens run on the devices' own workers
                return r;
            }).ContinueWith(t =>
            {
                if (t.IsFaulted) { welcome.SetSearching(false); ReportError(t.Exception.GetBaseException()); return; }
                reg = t.Result;
                scanned = true;
                Timing.Mark("first scan");
                // WM_DEVICECHANGE arrives at this window already (WndProc), so the registry needs no watcher thread of its own.
                reg.Start(30000, false);
                SyncNav();
                poll.Start();
                fast.Start(); fastSince = DateTime.Now;
                // once the first reads have settled, give back the start-up garbage (catalog JSON, first layout) so the idle
                // footprint stays small; no thread, just a one-shot UI timer
                var trim = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                trim.Tick += (o, a) => { trim.Stop(); TrimMemory(); };
                trim.Start();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);

        /// <summary>Collects and trims the working set (pages come back on demand). Called once after start-up and when minimized.</summary>
        static void TrimMemory()
        {
            try
            {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                using (var me = Process.GetCurrentProcess()) SetProcessWorkingSetSize(me.Handle, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            if (WindowState == WindowState.Minimized) TrimMemory();
        }

        void Post(Action a)
        {
            try { Dispatcher.BeginInvoke(DispatcherPriority.Normal, a); } catch { }
        }

        void OnAdded(DeviceEventArgs a)
        {
            SyncNav();
            if (a.Device == null) return;
            UiDevicePage page;
            if (!devPages.TryGetValue(DevId(a.Device), out page)) return;
            page.Refresh(true);
            if (!timedDevicePage)
            {
                // --timing: when the first device page exists (its first read is queued); saved again so the file has it
                timedDevicePage = true;
                Timing.Mark("first device page");
                if (!string.IsNullOrEmpty(opt.Timing)) Timing.Save(opt.Timing);
            }
            // the asleep/opening stand-in that was on screen becomes the real page
            var cp = current as UiDevicePage;
            if (cp != null && cp.Device == null && cp.Candidate != null && a.Candidate != null
                && cp.Candidate.DriverId == a.Candidate.DriverId && cp.Candidate.Key == a.Candidate.Key)
                Show(page, false);
        }

        static string DevId(IDevice d) { return "dev|" + d.DriverId + "|" + d.Key; }
        static string CandId(CandidateStatus c) { return "cand|" + c.DriverId + "|" + c.Key; }

        /// <summary>Devices whose driver lists them on the compact Bluetooth page (IListsOnBluetoothPage), demo ones included.</summary>
        static bool IsBluetooth(IDevice d) { return ListsOnBluetoothPage(d.DriverId) || (d.Model != null && ListsOnBluetoothPage(d.Model.Driver)); }
        static bool ListsOnBluetoothPage(string driverId) { return driverId != null && DriverCatalog.Find(driverId) is IListsOnBluetoothPage; }

        static int KindOrder(DeviceKind k) { return k == DeviceKind.Headset ? 0 : k == DeviceKind.Keyboard ? 1 : k == DeviceKind.Mouse ? 2 : 3; }

        static DeviceKind KindOf(CandidateStatus c)
        {
            if (c.Model != null) return c.Model.Kind;
            var d = DriverCatalog.Find(c.DriverId);
            try { var m = d != null ? d.Models.FirstOrDefault() : null; return m != null ? m.Kind : DeviceKind.Other; }
            catch { return DeviceKind.Other; }
        }

        NavEntry EntryFor(string key, NavGroup group, UiPage page, UiFeature feature)
        {
            NavEntry e;
            if (!byKey.TryGetValue(key, out e))
            {
                e = new NavEntry { Key = key, Group = group, Page = page, Feature = feature };
                byKey[key] = e;
                if (page != null) byPage[page] = e;
            }
            return e;
        }

        /// <summary>The entries for the current registry state: devices (or the welcome entry), then the visible features.</summary>
        List<NavEntry> BuildEntries()
        {
            var next = new List<NavEntry>();
            var live = new HashSet<string>();
            if (reg != null)
            {
                var devs = reg.Devices;
                var cands = reg.Candidates;
                foreach (var d in devs.Where(x => !IsBluetooth(x)).OrderBy(x => KindOrder(x.Kind)).ThenBy(x => x.IsDemo).ThenBy(x => x.Model != null ? x.Model.Name : x.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    string id = DevId(d);
                    UiDevicePage p;
                    if (!devPages.TryGetValue(id, out p))
                    {
                        p = UiDevicePage.ForDevice(id, reg, d, RequestScan);
                        devPages[id] = p; AddPage(p);
                        p.Refresh(true);
                    }
                    live.Add(id); next.Add(EntryFor(id, NavGroup.Devices, p, null));
                }
                foreach (var c in cands.Where(x => x.DeviceCount == 0 && x.State != "Removed" && !ListsOnBluetoothPage(x.DriverId))
                                       .OrderBy(x => KindOrder(KindOf(x))).ThenBy(x => x.Label))
                {
                    string id = CandId(c);
                    UiDevicePage p;
                    if (!devPages.TryGetValue(id, out p))
                    {
                        p = UiDevicePage.ForCandidate(id, reg, c, KindOf(c), RequestScan);
                        devPages[id] = p; AddPage(p);
                    }
                    else p.UpdateCandidate(c);
                    live.Add(id); next.Add(EntryFor(id, NavGroup.Devices, p, null));
                }
                var bt = devs.Where(IsBluetooth).ToList();
                if (bt.Count > 0)
                {
                    if (bluetooth == null) { bluetooth = new UiBluetoothPage(reg); AddPage(bluetooth); }
                    bluetooth.SetDevices(bt);
                    next.Add(EntryFor("bluetooth", NavGroup.Devices, bluetooth, null));
                }
                else if (bluetooth != null) { DropPage(bluetooth, next); bluetooth = null; }

                foreach (var kv in devPages.ToList())
                {
                    if (live.Contains(kv.Key)) continue;
                    devPages.Remove(kv.Key);
                    DropPage(kv.Value, next);
                }
            }
            if (next.Count == 0) next.Add(EntryFor("welcome", NavGroup.Devices, welcome, null));
            foreach (var f in FeatureCatalog.All)
            {
                bool vis;
                try { vis = f.IsVisible(ctx); } catch { vis = false; }
                if (vis) next.Add(EntryFor("feature:" + f.Id, f.Group, null, f));
            }
            return next;
        }

        /// <summary>Rebuilds the nav entries from the registry (UI thread). Pages are created once per device and kept while
        /// it is present; vanished devices lose their entry and page.</summary>
        void SyncNav()
        {
            if (reg == null) return;
            var next = BuildEntries();
            var cands = reg.Candidates;

            // nav labels: the kind ("Headset") while it is the only one of its kind; the model name when there are several
            // (the full vendor + model name is always in the tooltip and the page title)
            var devicePages = next.Select(x => x.Page).OfType<UiDevicePage>().ToList();
            foreach (var p in devicePages)
            {
                bool alone = p.Kind != DeviceKind.Other && devicePages.Count(x => x.Kind == p.Kind) == 1;
                p.NavTitle = alone ? KindWord(p.Kind) : K.NavName(p.Model, p.Name);
            }
            SetEntries(next);

            // first scan done and nothing is opening any more: the welcome page can say "nothing found"
            bool opening = cands.Any(c => (c.State ?? "").StartsWith("Opening", StringComparison.Ordinal));
            if (scanned && !opening && welcome.Searching) welcome.SetSearching(false);

            // open the remembered / requested page as soon as it exists; otherwise the first device
            if (!userNavigated && want != null)
            {
                var hit = entries.FirstOrDefault(x => Matches(x, want));
                if (hit != null)
                {
                    Navigate(hit, false);
                    var dp = hit.Page as UiDevicePage;
                    if (dp == null || dp.Device != null) want = null;
                }
            }
            if (current == welcome || current == null)
            {
                var first = entries.FirstOrDefault(x => x.Page is UiDevicePage) ?? (bluetooth != null && !opening ? byPage[bluetooth] : null);
                if (first != null && (want == null || !opening)) Navigate(first, false);
            }
        }

        void SetEntries(List<NavEntry> next)
        {
            if (!next.Select(x => x.Key).SequenceEqual(entries.Select(x => x.Key))) { entries.Clear(); entries.AddRange(next); RebuildNav(); }
            foreach (var x in entries) UpdateNav(x);
        }

        /// <summary>Removes a page whose device went away. If it was on screen, the page that replaces it (same device name, e.g.
        /// the asleep stand-in becoming the real device, or a device re-opened by the registry) is shown instead, else the first device.</summary>
        void DropPage(UiPage p, List<NavEntry> next)
        {
            NavEntry ne;
            if (byPage.TryGetValue(p, out ne)) { byPage.Remove(p); byKey.Remove(ne.Key); if (ne.Button != null) navPanel.Children.Remove(ne.Button); }
            lastNavState.Remove(p);
            try { p.OnHidden(); p.Close(); } catch { }
            pageHost.Children.Remove(p.Root);
            if (current == p)
            {
                current = null;
                var dp = p as UiDevicePage;
                var same = dp == null ? null : next.Select(x => x.Page).OfType<UiDevicePage>().FirstOrDefault(x => x != p && x.Name == dp.Name);
                var first = next.Select(x => x.Page).FirstOrDefault(x => x != p && x is UiDevicePage);
                Show(same ?? first ?? (UiPage)welcome, false);
            }
        }

        static bool Matches(NavEntry e, string what)
        {
            if (e.Feature != null) return e.Feature.Matches(what);
            var p = e.Page;
            string w = what.Trim().ToLowerInvariant();
            if (p is UiBluetoothPage) return w == "bluetooth";
            var d = p as UiDevicePage;
            if (d == null) return false;
            if (w == "headset") return d.Kind == DeviceKind.Headset;
            if (w == "keyboard") return d.Kind == DeviceKind.Keyboard;
            if (w == "mouse") return d.Kind == DeviceKind.Mouse;
            if (w.StartsWith("device:", StringComparison.Ordinal)) w = w.Substring(7);
            var m = d.Model;
            string name = ((m != null ? m.Vendor + " " + m.Name : "") + " " + d.Name).ToLowerInvariant();
            return w.Length > 0 && name.Contains(w);
        }

        void RequestScan()
        {
            fastSince = DateTime.Now;
            if (reg != null) { lastScanRequest = DateTime.Now; reg.RequestRefresh(); }
        }

        // Wake-up latency: the visible asleep page is re-read every 3 s for as long as it is on screen; other asleep pages every
        // 10 s. Present-but-not-open candidates are rescanned every 5 s for 90 s after a change, then every 10 s. Candidates
        // that wait for the user's OK (local device file) are never retried by themselves.
        DateTime lastOtherTick = DateTime.MinValue;

        void FastTick()
        {
            if (WindowState == WindowState.Minimized || reg == null) return;
            var p = current as UiDevicePage;
            if (p != null && p.Device != null && !p.Busy && (p.NavState == DevState.Asleep || p.NavState == DevState.Absent)) p.OnTick();
            if ((DateTime.Now - lastOtherTick).TotalSeconds >= 10)
            {
                lastOtherTick = DateTime.Now;
                foreach (var o in devPages.Values.Where(x => x != p && x.Device != null && !x.Busy && x.NavState == DevState.Asleep).ToList()) o.OnTick();
            }
            bool recent = (DateTime.Now - fastSince).TotalSeconds <= 90;
            double every = recent ? 5 : 10;
            if ((DateTime.Now - lastScanRequest).TotalSeconds >= every
                && reg.Candidates.Any(c => c.DeviceCount == 0 && !c.NeedsConsent && c.State != "Removed" && !ListsOnBluetoothPage(c.DriverId)))
            {
                lastScanRequest = DateTime.Now;
                reg.RequestRefresh();
            }
        }

        bool DevicesReady()
        {
            if (!scanned || reg == null) return false;
            if (reg.Candidates.Any(c => (c.State ?? "").StartsWith("Opening", StringComparison.Ordinal))) return false;
            return !devPages.Values.Any(p => p.Busy || (p.Device != null && p.NavState == DevState.Probing));
        }

        IDictionary<string, string> LiveVersions()
        {
            // Only versions read from a device that is connected right now count as live; otherwise the checker
            // falls back to the iCUE log and says so. The keys are the update checker's (Updates.cs).
            var d = new Dictionary<string, string>();
            foreach (var p in devPages.Values)
            {
                if (p.Device == null || p.Device.IsDemo || p.NavState != DevState.Connected || string.IsNullOrEmpty(p.Firmware)) continue;
                var m = p.Device.Model;
                if (m == null) continue;
                if (p.Device.DriverId == "corsair-bragi" && m.Pids != null && m.Pids.Contains(0x2A09)) d["corsair:10761"] = p.Firmware;   // VOID WIRELESS v2 headset
                if (p.Device.DriverId == "logitech-hidpp" && (m.Name ?? "").Contains("G305")) d["logitech:g305"] = p.Firmware;
            }
            return d;
        }

        // ------------------------------------------------------------------ nav rail
        FrameworkElement BuildRail()
        {
            var g = new Grid();
            g.SetResourceReference(Panel.BackgroundProperty, "Rail");
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());

            // brand: the diamond mark + the gradient PERIFERICIOUS wordmark (shrinks to fit the compact rail)
            var brand = new Grid { Margin = new Thickness(K.S4, K.S6, K.S3, K.S4 + K.S1) };
            brand.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            brand.ColumnDefinitions.Add(new ColumnDefinition());
            var mark = K.Mark(28);
            brand.Children.Add(mark);
            var word = new Viewbox { Child = K.Wordmark("PERIFERICIOUS", 19, 1.4, FontWeights.Black), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S2 + 2, 1, 0, 0) };
            Grid.SetColumn(word, 1); brand.Children.Add(word);
            brand.ToolTip = "Perifericious " + Version;
            g.Children.Add(brand);

            var sv = new ScrollViewer { Content = navPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            KeyboardNavigation.SetTabNavigation(navPanel, KeyboardNavigationMode.Once);
            KeyboardNavigation.SetDirectionalNavigation(navPanel, KeyboardNavigationMode.Cycle);
            Grid.SetRow(sv, 1);
            g.Children.Add(sv);
            return g;
        }

        /// <summary>Selected nav entry: accent icon and semibold label (the template adds the tinted pill and gradient bar).</summary>
        static void MarkNav(NavEntry ne, bool on)
        {
            ne.Icon.SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "TextDim");
            ne.Label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }

        NavEntry MakeNav(NavEntry ne)
        {
            var entry0 = ne;
            var cg = new Grid();
            cg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            cg.ColumnDefinitions.Add(new ColumnDefinition());
            cg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            cg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ne.Icon = K.Glyph(ne.Glyph, 16, "TextDim");
            cg.Children.Add(ne.Icon);
            ne.Label = K.T(ne.Title, K.FsBody, "Text"); ne.Label.VerticalAlignment = VerticalAlignment.Center;
            // device names: two lines at most, so similar model names stay apart ("Arctis Nova 7" / "Arctis Nova 7 Gen 2");
            // feature labels always stay on one line (the compact rail is sized for "Supported devices")
            ne.Label.TextWrapping = ne.Feature != null ? TextWrapping.NoWrap : TextWrapping.Wrap; ne.Label.TextTrimming = TextTrimming.CharacterEllipsis;
            ne.Label.MaxHeight = Math.Ceiling(K.FsBody * 1.34 * 2) + 1; ne.Label.LineHeight = Math.Ceiling(K.FsBody * 1.34);
            Grid.SetColumn(ne.Label, 1); cg.Children.Add(ne.Label);
            ne.Info = K.T("", K.FsSmall, "TextDim"); ne.Info.VerticalAlignment = VerticalAlignment.Center; ne.Info.Margin = new Thickness(K.S1, 0, K.S2, 0);
            ne.Info.TextWrapping = TextWrapping.NoWrap;
            Grid.SetColumn(ne.Info, 2); cg.Children.Add(ne.Info);
            ne.Dot = new Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
            Grid.SetColumn(ne.Dot, 3); cg.Children.Add(ne.Dot);
            ne.BadgeText = K.T("", K.FsCaption, "OnGradient", FontWeights.Bold); ne.BadgeText.HorizontalAlignment = HorizontalAlignment.Center;
            ne.Badge = new Border { CornerRadius = new CornerRadius(9), MinWidth = 20, Height = 18, Padding = new Thickness(6, 0, 6, 0), Child = ne.BadgeText, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
            ne.Badge.SetResourceReference(Border.BackgroundProperty, "AccentGradient");
            Grid.SetColumn(ne.Badge, 3); cg.Children.Add(ne.Badge);

            ne.Button = new RadioButton { GroupName = "nav", Content = cg, Margin = new Thickness(0, 0, 0, 2) };
            ne.Button.Checked += (o, e) => MarkNav(entry0, true);
            ne.Button.Unchecked += (o, e) => MarkNav(entry0, false);
            ne.Button.SetResourceReference(StyleProperty, "Nav");
            System.Windows.Automation.AutomationProperties.SetName(ne.Button, ne.Title);
            var entry = ne;
            ne.Button.Checked += (o, e) => { if (!syncing) Navigate(entry, true); };
            return ne;
        }

        static string GroupTitle(NavGroup g) { return g == NavGroup.Devices ? "Devices" : g == NavGroup.Audio ? "Audio" : "System"; }

        void RebuildNav()
        {
            navPanel.Children.Clear();
            int n = 1;
            NavGroup? last = null;
            foreach (var e in entries)
            {
                if (last != e.Group)
                {
                    var cap = K.Caption(GroupTitle(e.Group));
                    cap.Margin = new Thickness(K.S3 + 2, last == null ? 0 : K.S4 + K.S1, 0, K.S2);
                    navPanel.Children.Add(cap);
                    last = e.Group;
                }
                if (e.Button == null) MakeNav(e);
                e.Button.ToolTip = e.Tip + TipKey(n);
                navPanel.Children.Add(e.Button);
                n++;
            }
            SyncChecks();
        }

        static string TipKey(int n) { return n <= 9 ? "  (Ctrl+" + n + ")" : ""; }

        static string KindWord(DeviceKind k) { return k == DeviceKind.Headset ? "Headset" : k == DeviceKind.Keyboard ? "Keyboard" : k == DeviceKind.Mouse ? "Mouse" : "Device"; }

        void UpdateNav(NavEntry ne)
        {
            if (ne.Button == null) return;
            var p = ne.Page;
            ne.Label.Text = ne.Title;
            ne.Icon.Text = ne.Glyph;
            int idx = entries.IndexOf(ne);
            ne.Button.ToolTip = ne.Tip + (idx >= 0 ? TipKey(idx + 1) : "");
            System.Windows.Automation.AutomationProperties.SetName(ne.Button, ne.Title);
            if (p != null && p.ShowsDot && ne.Feature == null)
            {
                string key;
                switch (p.NavState)
                {
                    case DevState.Connected: key = "Good"; break;
                    case DevState.Asleep: key = "Warn"; break;
                    case DevState.Absent: key = "TextFaint"; break;
                    default: key = "Track"; break;
                }
                ne.Dot.SetResourceReference(Shape.FillProperty, key);
                ne.Dot.Visibility = Visibility.Visible;
                ne.Info.Text = p.NavBattery ?? "";
                ne.Info.Visibility = string.IsNullOrEmpty(ne.Info.Text) ? Visibility.Collapsed : Visibility.Visible;
                ne.Badge.Visibility = Visibility.Collapsed;
                // low battery is visible from every page, not only in the device's own header
                int pct;
                string infoBrush = "TextDim"; string lowTip = null;
                if (p.NavBattery != null && int.TryParse(p.NavBattery.TrimEnd('%'), out pct) && pct <= 20)
                {
                    infoBrush = pct <= 10 ? "Bad" : "Warn";
                    lowTip = p.NavTitle + " battery low (" + pct + "%)";
                }
                ne.Info.SetResourceReference(TextBlock.ForegroundProperty, infoBrush);
                ne.Info.ToolTip = lowTip;
                ne.Dot.ToolTip = p.NavTitle + ": " + (p.NavState == DevState.Connected ? "connected" : p.NavState == DevState.Asleep ? "asleep or not answering" : p.NavState == DevState.Absent ? "not connected" : "connecting...");
                // a device that just dropped out gets the quick re-probe window again
                DevState prev;
                if (lastNavState.TryGetValue(p, out prev) && prev == DevState.Connected && p.NavState != DevState.Connected) fastSince = DateTime.Now;
                lastNavState[p] = p.NavState;
            }
            else
            {
                ne.Dot.Visibility = Visibility.Collapsed;
                ne.Info.Text = "";
                ne.Info.Visibility = Visibility.Collapsed;   // an empty column must not take label room (compact rail)
                string b = p != null ? p.NavBattery : null;
                ne.Badge.Visibility = string.IsNullOrEmpty(b) ? Visibility.Collapsed : Visibility.Visible;
                ne.BadgeText.Text = b ?? "";
            }
        }

        void Navigate(NavEntry e, bool fromNav)
        {
            if (e == null) return;
            if (fromNav && !string.IsNullOrEmpty(opt.Screenshot) && e.Page != current) { SyncChecks(); return; }   // a screenshot shows the requested page
            if (e.Page == null && e.Feature != null)
            {
                var sw = Stopwatch.StartNew();
                UiPage p;
                try { p = e.Feature.CreatePage(ctx); }
                catch (Exception ex) { if (current != null) current.ShowError(e.Feature.Title + ": " + K.Friendly(ex)); SyncChecks(); return; }
                p.NavTitle = e.Feature.Title; p.NavGlyph = e.Feature.Glyph;
                e.Page = p; byPage[p] = e;
                AddPage(p);
                Timing.Mark("page " + e.Feature.Id + " " + sw.ElapsedMilliseconds + "ms");
            }
            Show(e.Page, fromNav);
        }

        bool syncing;   // nav buttons being checked from code: their Checked handler must not navigate

        void SyncChecks()
        {
            syncing = true;
            try { foreach (var x in entries) if (x.Button != null) { bool on = x.Page != null && x.Page == current; if (x.Button.IsChecked != on) x.Button.IsChecked = on; } }
            finally { syncing = false; }
        }

        void Show(UiPage p, bool fromNav)
        {
            if (p == null) return;
            if (fromNav) userNavigated = true;
            if (current == p) { SyncChecks(); return; }
            if (current != null) { current.Root.Visibility = Visibility.Collapsed; try { current.OnHidden(); } catch { } }
            current = p;
            p.Root.Opacity = 0;
            p.Root.Visibility = Visibility.Visible;
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120));
            p.Root.BeginAnimation(OpacityProperty, fade);
            SyncChecks();
            if (fromNav && string.IsNullOrEmpty(opt.Screenshot)) UiSettings.Set("lastPage", PageKey(p));
            fastSince = DateTime.Now;
            if (IsLoaded) p.OnShown();
        }

        string PageKey(UiPage p)
        {
            NavEntry ne;
            if (byPage.TryGetValue(p, out ne) && ne.Feature != null) return "feature:" + ne.Feature.Id;
            if (p is UiBluetoothPage) return "bluetooth";
            var d = p as UiDevicePage;
            if (d != null && d.Model != null) return "device:" + d.Model.Name;
            return d != null ? d.Kind.ToString().ToLowerInvariant() : "";
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            if (overlay.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) { HideConfirm(); e.Handled = true; }
                return;
            }
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0 && e.Key >= Key.D1 && e.Key <= Key.D9)
            {
                int i = e.Key - Key.D1;
                if (i < entries.Count) Navigate(entries[i], true);
                e.Handled = true;
            }
            else if (e.Key == Key.F5 && current != null)
            {
                RequestScan();
                current.OnTick();
                e.Handled = true;
            }
        }

        // ------------------------------------------------------------------ confirm dialog (in-window, not a modal popup)
        TextBlock cTitle, cBody; Button cOk;
        IInputElement focusBefore;

        void BuildOverlay()
        {
            overlay.Visibility = Visibility.Collapsed;
            var back = new Border();
            back.SetResourceReference(Border.BackgroundProperty, "Backdrop");
            back.MouseLeftButtonDown += (o, e) => HideConfirm();
            overlay.Children.Add(back);
            var sp = new StackPanel();
            cTitle = K.T("", 20, "Text", FontWeights.Bold); cTitle.FontFamily = UiTheme.DisplayFont;
            cBody = K.T("", K.FsBody, "TextDim"); cBody.Margin = new Thickness(0, K.S3, 0, K.S6); cBody.LineHeight = 20;
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = K.Btn("Cancel", null, (o, e) => HideConfirm()); cancel.MinWidth = 96; cancel.Margin = new Thickness(0, 0, K.S2, 0);
            cOk = K.Btn("OK", "AccentBtn", (o, e) => { var a = confirmAction; HideConfirm(); if (a != null) a(); }); cOk.MinWidth = 112;
            btns.Children.Add(cancel); btns.Children.Add(cOk);
            sp.Children.Add(cTitle); sp.Children.Add(cBody); sp.Children.Add(btns);
            var card = new Border { Width = 480, CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1), Padding = new Thickness(K.S6 + K.S1), Child = sp, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            card.SetResourceReference(Border.BackgroundProperty, "Raised");
            card.SetResourceReference(Border.BorderBrushProperty, "StrokeStrong");
            KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
            overlay.Children.Add(card);
        }

        public void Confirm(string title, string body, string ok, Action onOk)
        {
            cTitle.Text = title; cBody.Text = body; cOk.Content = ok;
            confirmAction = onOk;
            focusBefore = Keyboard.FocusedElement;
            pageHost.IsEnabled = false;   // keeps Tab inside the dialog
            overlay.Opacity = 0;
            overlay.Visibility = Visibility.Visible;
            overlay.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
            cOk.Focus();
        }

        void HideConfirm()
        {
            confirmAction = null;
            overlay.BeginAnimation(OpacityProperty, null);
            overlay.Visibility = Visibility.Collapsed;
            pageHost.IsEnabled = true;
            var f = focusBefore as UIElement; focusBefore = null;
            if (f != null && f.IsVisible) f.Focus();
        }

        // ------------------------------------------------------------------ window messages
        IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_SETTINGCHANGE = 0x001A, WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320, WM_DEVICECHANGE = 0x0219;
            const int WM_POWERBROADCAST = 0x0218, PBT_APMRESUMEAUTOMATIC = 0x0012;
            if (msg == WM_DEVICECHANGE)
            {
                // USB plug / unplug: the registry debounces bursts (400 ms) and re-scans passively.
                fastSince = DateTime.Now;
                if (reg != null) reg.RequestRefresh();
                // Bluetooth connect / disconnect also arrives here: re-read the (passive) property store, debounced
                if (btDebounce == null)
                {
                    btDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
                    btDebounce.Tick += (o, e) => { btDebounce.Stop(); if (bluetooth != null) bluetooth.Refresh(); };
                }
                btDebounce.Stop(); btDebounce.Start();
                return IntPtr.Zero;
            }
            if (msg == WM_POWERBROADCAST && wParam.ToInt64() == PBT_APMRESUMEAUTOMATIC)
            {
                // after sleep the open HID handles can be stale: close and re-open every device once the USB stack is back
                fastSince = DateTime.Now;
                var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                t.Tick += (o, e) => { t.Stop(); if (reg != null) reg.ReopenAll(); };
                t.Start();
                return IntPtr.Zero;
            }
            if (msg == WM_SETTINGCHANGE || msg == WM_DWMCOLORIZATIONCOLORCHANGED)
            {
                string area = null;
                try { if (msg == WM_SETTINGCHANGE && lParam != IntPtr.Zero) area = System.Runtime.InteropServices.Marshal.PtrToStringUni(lParam); } catch { }
                if (msg == WM_DWMCOLORIZATIONCOLORCHANGED || area == "ImmersiveColorSet")
                {
                    Dispatcher.BeginInvoke(new Action(() => { UiTheme.Apply(); UiTheme.ApplyChrome(this); }));
                }
            }
            return IntPtr.Zero;
        }

        // ------------------------------------------------------------------ screenshot mode (testing)
        void StartScreenshot()
        {
            var sw = Stopwatch.StartNew();
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            t.Tick += (o, e) =>
            {
                double s = sw.Elapsed.TotalSeconds;
                bool busy = !DevicesReady() || byPage.Keys.Any(p => p.Busy) || (current != null && current.Busy) || (want != null && s < 8);
                if ((s >= 3.0 && !busy) || s >= 20)
                {
                    t.Stop();
                    if (current != null && !string.IsNullOrEmpty(opt.Scroll))
                    {
                        double y;
                        current.ScrollTo(opt.Scroll == "end" ? double.PositiveInfinity : double.TryParse(opt.Scroll, NumberStyles.Float, CultureInfo.InvariantCulture, out y) ? y : 0);
                    }
                    Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => { Shot(opt.Screenshot); Close(); }));
                }
            };
            t.Start();
        }

        void Shot(string path)
        {
            try
            {
                double scale = 1.0;
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null) scale = src.CompositionTarget.TransformToDevice.M11;
                if (opt.ShotScale > 0) scale = opt.ShotScale;
                int w = (int)Math.Ceiling(root.ActualWidth * scale), h = (int)Math.Ceiling(root.ActualHeight * scale);
                var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                rtb.Render(root);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                string dir = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using (var f = File.Create(path)) enc.Save(f);
            }
            catch { }
        }
    }
}

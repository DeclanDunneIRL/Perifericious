// App.cs - Perifericious entry point. One window, no tray, no services: closing the window ends the process.
//   Perifericious.exe [--page headset|keyboard|mouse|bluetooth|mixer|equalizer|updates|supported|about|<device name>]
//                  [--theme light|dark] [--screenshot <file.png>] [--scale 1.25|1.5] [--size WxH] [--scroll end|<dips>] [--timing <file>]
//                  [--offline] [--eq-demo] [--demo <kind>:<model name text>]...   (fake devices; read by DemoDriver itself)
//                  [--demo-sidetone <0-100>] [--demo-mic-muted]   (demo headsets start at this sidetone level / with the mic muted
//                                                                  = boom up; read by DemoHeadset itself)
//                  [--demo-boost]   (demo headsets show Sidetone boost on, with a made-up latency; no audio device is opened)
//                  [--fake-vendor-app <process or app name>]...  (testing: that vendor app counts as running, e.g. iCUE or
//                                                                  lghub, so the "iCUE is running" notice shows without it;
//                                                                  see VendorApps.cs)
using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Perifericious
{
    static class Timing
    {
        // Cheap marks (stopwatch only); the process-start offset is worked out once, in Save (testing aid for --timing).
        static readonly System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
        static readonly System.Collections.Generic.List<string> names = new System.Collections.Generic.List<string>();
        static readonly System.Collections.Generic.List<long> times = new System.Collections.Generic.List<long>();
        public static void Mark(string what) { names.Add(what); times.Add(sw.ElapsedMilliseconds); }
        public static void Save(string path)
        {
            try
            {
                double offset = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds - sw.ElapsedMilliseconds;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < names.Count; i++)
                {
                    sb.AppendFormat("{0,-16} {1,6} ms since Main   {2,6:0} ms since process start", names[i], times[i], times[i] + offset);
                    sb.AppendLine();
                }
                System.IO.File.WriteAllText(path, sb.ToString());
            }
            catch { }
        }
    }

    static class App
    {
        [STAThread]
        static int Main(string[] args)
        {
            Timing.Mark("main");
            // 0.3 renamed the app (was OpenPeriph): copy the old settings folder once, before anything reads settings or packs.
            AppPaths.MigrateSettings();
            // Driver discovery + model packs (reflection, embedded JSON) start now on the thread pool, so the registry built
            // after the first frame finds them ready.
            DriverCatalog.WarmUp();
            // Multi-core JIT: records which methods start-up needs and pre-compiles them in parallel next time.
            try
            {
                string prof = AppPaths.CacheDir;
                System.IO.Directory.CreateDirectory(prof);
                System.Runtime.ProfileOptimization.SetProfileRoot(prof);
                System.Runtime.ProfileOptimization.StartProfile("startup.jitprofile");
            }
            catch { }
            var opt = new AppOptions();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string next = i + 1 < args.Length ? args[i + 1] : null;
                if (a == "--page" && next != null) { opt.Page = next; i++; }
                else if (a == "--theme" && next != null) { opt.Theme = next.ToLowerInvariant(); i++; }
                else if (a == "--screenshot" && next != null) { opt.Screenshot = next; i++; }
                else if (a == "--size" && next != null) { opt.Size = next; i++; }          // testing: WxH in DIPs
                else if (a == "--scroll" && next != null) { opt.Scroll = next; i++; }      // testing: "end" or DIPs, before --screenshot
                else if (a == "--scale" && next != null)                                    // testing: screenshot pixel scale
                {
                    double sc;
                    if (double.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out sc) && sc >= 0.5 && sc <= 4) opt.ShotScale = sc;
                    i++;
                }
                else if (a == "--timing" && next != null) { opt.Timing = next; i++; }      // testing: write startup timings
                else if (a == "--offline") AppOptions.Offline = true;                          // testing: no real devices (demo only)
                else if (a == "--demo" && next != null) i++;                                    // DemoDriver reads these itself
                else if (a == "--eq-demo") AppOptions.EqDemo = true;                           // testing: equalizer as if Equalizer APO were set up (writes nothing)
                else if (a == "--demo-sidetone" && next != null) i++;                           // DemoHeadset reads it itself
                else if (a == "--demo-boost") AppOptions.DemoBoost = true;                     // testing: Sidetone boost shown on (demo headsets only)
                else if (a == "--fake-vendor-app" && next != null) { VendorApps.Fake.Add(next.Trim()); i++; }   // testing: vendor app notice
            }

            // Software rendering: the UI is flat fills + short fades, so the GPU adds nothing, while WPF's hardware path
            // loads the D3D9-on-12 / D3D12 / GPU driver stack (~90 MB working set). Measured: 166 MB -> 77 MB (x64).
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) =>
            {
                // Show problems inline instead of crashing or popping dialogs.
                e.Handled = true;
                UiMainWindow.ReportError(e.Exception);
            };
            if (opt.Theme == "light" || opt.Theme == "dark") UiTheme.Forced = opt.Theme;
            UiTheme.Init(app.Resources);
            Timing.Mark("theme");
            var w = new UiMainWindow(opt);
            Timing.Mark("window built");
            int rc = app.Run(w);
            return rc;
        }
    }
}

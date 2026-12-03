// Setup.cs - OpenPeriph installer and uninstaller (C# 5, .NET Framework 4.x, no dependencies).
// Per-user install: no admin rights, no services, no drivers, nothing runs in the background.
//   OpenPeriph-Setup.exe               install / update window
//   OpenPeriph-Setup.exe /S            silent install (add /desktop for a desktop shortcut)
//   uninstall.exe /uninstall [/S]      remove (this file is copied into the install folder as uninstall.exe)
// The app itself is embedded as the resource "OpenPeriph.exe".
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

// File version / product info (Explorer > Properties > Details). Keep equal to Setup.Version.
[assembly: AssemblyTitle("OpenPeriph Setup")]
[assembly: AssemblyDescription("OpenPeriph installer and uninstaller")]
[assembly: AssemblyCompany("OpenPeriph (open source)")]
[assembly: AssemblyProduct("OpenPeriph")]
[assembly: AssemblyCopyright("Free software under the GNU GPL v3")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]
[assembly: AssemblyInformationalVersion("0.2.0")]

namespace OpenPeriphSetup
{
    static class Setup
    {
        public const string Name = "OpenPeriph";
        public const string Version = "0.2.0";   // must equal UiMainWindow.Version (build.ps1 -Installer checks)
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenPeriph";

        public static string InstallDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\OpenPeriph"); } }
        public static string AppExe { get { return Path.Combine(InstallDir, "OpenPeriph.exe"); } }
        static string Uninstaller { get { return Path.Combine(InstallDir, "uninstall.exe"); } }
        static string StartMenuLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "OpenPeriph.lnk"); } }
        static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "OpenPeriph.lnk"); } }
        static string SettingsDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenPeriph"); } }
        static string CacheDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenPeriph"); } }

        [STAThread]
        static int Main(string[] args)
        {
            bool silent = args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase));
            bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
            bool desktop = args.Any(a => a.Equals("/desktop", StringComparison.OrdinalIgnoreCase));
            try
            {
                if (silent)
                {
                    if (uninstall) Uninstall(false); else Install(desktop);
                    return 0;
                }
                var app = new Application();
                return app.Run(new SetupWindow(uninstall));
            }
            catch (Exception e)
            {
                if (!silent) MessageBox.Show(e.Message, "OpenPeriph setup", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }

        public static string InstalledVersion
        {
            get
            {
                using (var k = Registry.CurrentUser.OpenSubKey(UninstallKey))
                    return k == null || !File.Exists(AppExe) ? null : k.GetValue("DisplayVersion") as string;
            }
        }

        /// <summary>Copies of OpenPeriph started from the install folder (they lock the exe).</summary>
        public static Process[] RunningCopies()
        {
            return Process.GetProcessesByName("OpenPeriph").Where(p =>
            {
                try { return string.Equals(p.MainModule.FileName, AppExe, StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            }).ToArray();
        }

        /// <summary>Asks running copies to close (the same as clicking X). Never kills them. Returns true when none are left.</summary>
        public static bool CloseRunning()
        {
            foreach (var p in RunningCopies()) { try { p.CloseMainWindow(); p.WaitForExit(4000); } catch { } }
            return RunningCopies().Length == 0;
        }

        public static void Install(bool desktopShortcut)
        {
            if (!CloseRunning()) throw new Exception("OpenPeriph is still open. Close it and try again.");
            Directory.CreateDirectory(InstallDir);

            // App: write to a temp name first so a failed copy never leaves a half-written exe.
            string tmp = AppExe + ".new";
            using (var src = Assembly.GetExecutingAssembly().GetManifestResourceStream("OpenPeriph.exe"))
            {
                if (src == null) throw new Exception("This setup file is damaged (the app is missing from it).");
                using (var dst = File.Create(tmp)) src.CopyTo(dst);
            }
            if (File.Exists(AppExe)) File.Delete(AppExe);
            File.Move(tmp, AppExe);

            // Uninstaller = a copy of this setup file (skipped when we ARE the installed uninstaller).
            string self = Assembly.GetExecutingAssembly().Location;
            if (!string.Equals(Path.GetFullPath(self), Path.GetFullPath(Uninstaller), StringComparison.OrdinalIgnoreCase))
                File.Copy(self, Uninstaller, true);

            MakeShortcut(StartMenuLink);
            if (desktopShortcut) MakeShortcut(DesktopLink);

            // Shows up in Settings > Apps > Installed apps, with an Uninstall button.
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", Name);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "OpenPeriph (open source)");
                k.SetValue("DisplayIcon", AppExe + ",0");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", "\"" + Uninstaller + "\" /uninstall");
                k.SetValue("QuietUninstallString", "\"" + Uninstaller + "\" /uninstall /S");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)Math.Ceiling((new FileInfo(AppExe).Length + new FileInfo(Uninstaller).Length) / 1024.0), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        public static void Uninstall(bool removeSettings)
        {
            if (!CloseRunning()) throw new Exception("OpenPeriph is still open. Close it and try again.");
            TryDelete(StartMenuLink);
            TryDelete(DesktopLink);
            TryDelete(AppExe);
            try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
            try { if (Directory.Exists(CacheDir)) Directory.Delete(CacheDir, true); } catch { }   // start-up speed cache only
            if (removeSettings) { try { if (Directory.Exists(SettingsDir)) Directory.Delete(SettingsDir, true); } catch { } }

            // A running exe can't delete itself: if we are the installed uninstaller, a hidden cmd removes it a moment after we exit.
            string self = Path.GetFullPath(Assembly.GetExecutingAssembly().Location);
            if (string.Equals(self, Path.GetFullPath(Uninstaller), StringComparison.OrdinalIgnoreCase))
            {
                string cmd = string.Format("/c ping 127.0.0.1 -n 3 >nul & del /f /q \"{0}\" & rmdir \"{1}\"", Uninstaller, InstallDir);
                Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            }
            else
            {
                TryDelete(Uninstaller);
                try { Directory.Delete(InstallDir, false); } catch { }   // only if empty: never removes files we didn't put there
            }
        }

        static void MakeShortcut(string link)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(t);
            try
            {
                dynamic s = shell.CreateShortcut(link);
                s.TargetPath = AppExe;
                s.WorkingDirectory = InstallDir;
                s.IconLocation = AppExe + ",0";
                s.Description = "Headset, keyboard, mouse and updates";
                s.Save();
            }
            finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
        }

        static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }
    }

    /// <summary>One small window, themed like the app (dark/light from Windows, Windows accent colour).</summary>
    sealed class SetupWindow : Window
    {
        readonly bool uninstall;
        readonly Brush bg, card, text, dim, accent, onAccent, border;
        readonly StackPanel body = new StackPanel();
        readonly TextBlock status = new TextBlock();
        readonly StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

        public SetupWindow(bool uninstall)
        {
            this.uninstall = uninstall;
            bool light = ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0) == 1;
            // Same palette as the app's UiTheme.
            bg = Solid(light ? "#F4F4F6" : "#1A1A1E");
            card = Solid(light ? "#FAFAFB" : "#2C2C32");
            border = Solid(light ? "#E2E2E7" : "#33333A");
            text = Solid(light ? "#1A1A1F" : "#F1F1F4");
            dim = Solid(light ? "#5C5C66" : "#A6A6B0");
            Color a = AccentColor(light);
            accent = new SolidColorBrush(a);
            onAccent = (0.2126 * a.R + 0.7152 * a.G + 0.0722 * a.B) / 255.0 > 0.55 ? Solid("#101014") : Brushes.White;
            var bgc = ((SolidColorBrush)bg).Color; var txc = ((SolidColorBrush)text).Color;
            SourceInitialized += (s, e) => ApplyChrome(light, bgc, txc);

            Title = uninstall ? "Remove OpenPeriph" : "Install OpenPeriph";
            Width = 480; SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = bg;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            FontSize = 14;
            try
            {
                var ico = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
            catch { }

            var root = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
            root.Children.Add(new TextBlock { Text = "OpenPeriph", FontSize = 24, FontWeight = FontWeights.SemiBold, Foreground = text });
            root.Children.Add(body);
            status.Foreground = dim; status.TextWrapping = TextWrapping.Wrap; status.Margin = new Thickness(0, 14, 0, 0);
            status.Visibility = Visibility.Collapsed;
            root.Children.Add(status);
            buttons.Margin = new Thickness(0, 22, 0, 0);
            root.Children.Add(buttons);
            Content = root;

            if (uninstall) ShowUninstall(); else ShowInstall();
        }

        void ShowInstall()
        {
            string installed = Setup.InstalledVersion;
            body.Children.Add(Para(installed == null ? "Headset, keyboard, mouse and updates in one small app."
                : installed == Setup.Version ? "Version " + installed + " is already installed. Reinstalling keeps your settings."
                : "Version " + installed + " is installed. This updates it to " + Setup.Version + " and keeps your settings."));
            body.Children.Add(Para("Installs for you only: no admin rights, no drivers, nothing running in the background. About 0.5 MB.", dim, 13));
            body.Children.Add(Para(Setup.InstallDir, dim, 12));
            var desktop = Check("Desktop shortcut", false);
            var open = Check("Open OpenPeriph when done", true);
            body.Children.Add(desktop); body.Children.Add(open);

            var go = Primary(installed == null ? "Install" : installed == Setup.Version ? "Reinstall" : "Update");
            go.Click += (s, e) => Run(() => Setup.Install(desktop.IsChecked == true), () =>
            {
                if (open.IsChecked == true) { try { Process.Start(Setup.AppExe); } catch { } Close(); return; }
                Done("Installed. Find OpenPeriph in the Start menu. Remove it any time from Settings > Apps.");
            });
            buttons.Children.Add(Secondary("Cancel", Close));
            buttons.Children.Add(go);
        }

        void ShowUninstall()
        {
            body.Children.Add(Para("Remove OpenPeriph from this PC? Your devices keep their current settings."));
            var settings = Check("Also remove my OpenPeriph settings", false);
            body.Children.Add(settings);
            var go = Primary("Remove");
            go.Click += (s, e) => Run(() => Setup.Uninstall(settings.IsChecked == true), () => Done("OpenPeriph has been removed."));
            buttons.Children.Add(Secondary("Cancel", Close));
            buttons.Children.Add(go);
        }

        void Run(Action work, Action after)
        {
            if (Setup.RunningCopies().Length > 0)
            {
                var r = MessageBox.Show(this, "OpenPeriph is open. Close it and continue?", Title, MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (r != MessageBoxResult.OK) return;
            }
            buttons.IsEnabled = false;
            Cursor = System.Windows.Input.Cursors.Wait;
            try { work(); after(); }
            catch (Exception ex) { ShowStatus(ex.Message, true); buttons.IsEnabled = true; }
            finally { Cursor = null; }
        }

        void Done(string message)
        {
            body.Children.Clear();
            body.Children.Add(Para(message));
            buttons.Children.Clear();
            buttons.IsEnabled = true;
            buttons.Children.Add(Primary("Close", Close));
        }

        void ShowStatus(string s, bool bad)
        {
            status.Text = s; status.Visibility = Visibility.Visible;
            status.Foreground = bad ? Solid("#E5484D") : dim;
        }

        // ---- tiny widget kit ----
        TextBlock Para(string s, Brush fg = null, double size = 14)
        {
            return new TextBlock { Text = s, Foreground = fg ?? text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        }

        CheckBox Check(string label, bool on)
        {
            return new CheckBox { Content = new TextBlock { Text = label, Foreground = text }, IsChecked = on, Margin = new Thickness(0, 12, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        }

        Button Primary(string label, Action click = null) { var b = MakeButton(label, accent, onAccent, accent); if (click != null) b.Click += (s, e) => click(); b.IsDefault = true; return b; }
        Button Secondary(string label, Action click) { var b = MakeButton(label, card, text, border); b.Click += (s, e) => click(); b.Margin = new Thickness(0, 0, 10, 0); b.IsCancel = true; return b; }

        static Button MakeButton(string label, Brush fill, Brush fg, Brush edge)
        {
            // Flat rounded button with a simple hover fade, built without XAML.
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, fill);
            bd.SetValue(Border.BorderBrushProperty, edge);
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            bd.SetValue(Border.PaddingProperty, new Thickness(18, 7, 18, 8));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            bd.AppendChild(cp);
            var tpl = new ControlTemplate(typeof(Button)) { VisualTree = bd };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88));
            var off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5));
            tpl.Triggers.Add(hover); tpl.Triggers.Add(off);
            return new Button { Content = label, Template = tpl, Foreground = fg, MinWidth = 96, Cursor = System.Windows.Input.Cursors.Hand };
        }

        static SolidColorBrush Solid(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }

        static int ReadDword(string key, string name, int fallback)
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(key)) { object v = k == null ? null : k.GetValue(name); return v is int ? (int)v : fallback; } }
            catch { return fallback; }
        }

        // Same accent as the app (UiTheme.ReadAccent): AccentPalette light2 on dark backgrounds, dark1 on light ones.
        static Color AccentColor(bool light)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    var p = k == null ? null : k.GetValue("AccentPalette") as byte[];
                    if (p != null && p.Length >= 32) { int i = (light ? 4 : 1) * 4; return Color.FromRgb(p[i], p[i + 1], p[i + 2]); }
                }
            }
            catch { }
            return light ? Color.FromRgb(0x00, 0x5F, 0xB8) : Color.FromRgb(0x60, 0xCD, 0xFF);
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        // Title bar in the window's own colours, like the app.
        void ApplyChrome(bool light, Color bgc, Color txc)
        {
            try
            {
                IntPtr h = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int dark = light ? 0 : 1, cap = bgc.R | (bgc.G << 8) | (bgc.B << 16), txt = txc.R | (txc.G << 8) | (txc.B << 16);
                DwmSetWindowAttribute(h, 20, ref dark, 4);   // DWMWA_USE_IMMERSIVE_DARK_MODE
                DwmSetWindowAttribute(h, 35, ref cap, 4);    // DWMWA_CAPTION_COLOR
                DwmSetWindowAttribute(h, 36, ref txt, 4);    // DWMWA_TEXT_COLOR
            }
            catch { }
        }
    }
}

// UiUpdatesPage.cs - vendor firmware/driver update check, download + checksum verify (never installs). C# 5.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace Perifericious
{
    sealed class UpdatesFeature : UiFeature
    {
        public override string Id { get { return "updates"; } }
        public override NavGroup Group { get { return NavGroup.System; } }
        public override string Title { get { return "Updates"; } }
        public override string Glyph { get { return G.Updates; } }
        public override int Order { get { return 10; } }
        public override string Tip { get { return "Firmware and driver updates (checked when you open this page)"; } }
        public override UiPage CreatePage(FeatureContext c) { return new UiUpdatesPage(c.LiveVersions, c.DevicesReady); }
    }

    sealed class UiUpdatesPage : UiPage
    {
        readonly Func<IDictionary<string, string>> overrides;
        readonly Func<bool> devicesReady;
        Button checkBtn;
        StackPanel list;
        // status card: tile + glyph, big line, detail line, count pills
        Border statusTile;
        TextBlock statusGlyph, statusTitle, statusText;
        WrapPanel statusPills;
        bool checking, checkedOnce;
        DateTime? lastChecked;
        int available;

        public UiUpdatesPage(Func<IDictionary<string, string>> overrides, Func<bool> devicesReady) : base("Updates", G.Updates)
        {
            this.devicesReady = devicesReady;
            this.overrides = overrides;
            TitleText.Text = "Updates";
            SubText.Text = "Firmware and drivers for your devices and this PC. Perifericious never installs or flashes anything.";
            ChipRow.Visibility = Visibility.Collapsed;
            if (AppOptions.Offline) TitleTags.Children.Add(K.Tag("Demo", "Accent", "AccentSoft", "Testing mode (--offline): sample results, nothing goes online"));
            checkBtn = K.IconBtn(G.Refresh, "Check now", null, (o, e) => Check());
            checkBtn.ToolTip = "Ask the vendors' public update feeds again";
            HeaderRight.Children.Add(checkBtn);

            Body.Children.Add(StatusCard());
            list = new StackPanel();
            Body.Children.Add(list);
            SetStatus(G.Updates, "AccentSoft", "Accent", "Not checked yet", "Checks Corsair and Lenovo's public update feeds. It takes a few seconds.");
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return checking; } }
        public override string NavBattery { get { return available > 0 ? available.ToString() : null; } }

        public override void OnShown()
        {
            if (!checkedOnce) Check();
        }

        // ------------------------------------------------------------------ status card (the one thing to read first)

        Border StatusCard()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            statusTile = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top };
            statusGlyph = K.Glyph(G.Updates, 22, "Accent"); statusGlyph.HorizontalAlignment = HorizontalAlignment.Center;
            statusTile.Child = statusGlyph;
            g.Children.Add(statusTile);
            var sp = new StackPanel { Margin = new Thickness(K.S4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            statusTitle = K.T("", 20, "Text", FontWeights.Bold); statusTitle.FontFamily = UiTheme.DisplayFont;
            sp.Children.Add(statusTitle);
            statusText = K.T("", K.FsBody, "TextDim"); statusText.Margin = new Thickness(0, 2, 0, 0);
            sp.Children.Add(statusText);
            statusPills = K.Wrap(); statusPills.Margin = new Thickness(0, K.S3, 0, 0); statusPills.Visibility = Visibility.Collapsed;
            sp.Children.Add(statusPills);
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            var card = K.Card(g);
            card.Margin = new Thickness(0, 0, 0, K.S6);
            return card;
        }

        void SetStatus(string glyph, string tileBrush, string glyphBrush, string title, string text)
        {
            statusGlyph.Text = glyph;
            statusGlyph.SetResourceReference(TextBlock.ForegroundProperty, glyphBrush);
            statusTile.SetResourceReference(Border.BackgroundProperty, tileBrush);
            statusTitle.Text = title;
            statusText.Text = text ?? "";
            statusText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        void AddCountPill(int n, string glyph, string text, string fg, string bg)
        {
            if (n <= 0) return;
            var p = K.Pill(glyph, n + " " + text, fg, bg);
            p.Margin = new Thickness(0, 0, K.S2, K.S1);
            statusPills.Children.Add(p);
        }

        // ------------------------------------------------------------------ check

        void Check()
        {
            if (checking) return;
            checking = true; checkedOnce = true;
            checkBtn.IsEnabled = false;
            HideMessage();
            statusPills.Visibility = Visibility.Collapsed;
            SetStatus(G.Refresh, "AccentSoft", "Accent", "Checking for updates...", "Asking the vendors' public update feeds.");
            RaiseStatus();
            // Let the device probe finish first so live firmware versions are used instead of the iCUE log.
            var waited = Stopwatch.StartNew();
            var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            wait.Tick += (o, e) =>
            {
                bool ready = true;
                try { ready = devicesReady(); } catch { }
                if (!ready && waited.ElapsedMilliseconds < 5000) return;
                wait.Stop();
                RunCheck();
            };
            wait.Start();
        }

        void RunCheck()
        {
            IDictionary<string, string> ov = null;
            try { ov = overrides(); } catch { }
            var prog = new Progress<string>(s => { if (checking && !string.IsNullOrEmpty(s) && s != "Done") statusText.Text = s; });
            Task<List<UpdateItem>> t;
            // testing (--offline): never goes online; shows sample results so the page can be seen and checked
            if (AppOptions.Offline) t = Task.FromResult(DemoItems());
            else
            {
                try { t = UpdateChecker.CheckAsync(ov, prog); }
                catch (Exception ex) { t = Task.FromResult<List<UpdateItem>>(null); ShowError(K.Friendly(ex)); }
            }
            t.ContinueWith(r =>
            {
                checking = false;
                checkBtn.IsEnabled = true;
                if (r.IsFaulted || r.Result == null)
                {
                    string why = r.IsFaulted ? K.Friendly(r.Exception) : null;
                    SetStatus(G.Error, "BadSoft", "Bad", "Could not check for updates",
                              (why != null ? why + ". " : "") + "Check your internet connection, then press Check now.");
                    RaiseStatus();
                    return;
                }
                lastChecked = DateTime.Now;
                Show(r.Result);
                RaiseStatus();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Show(List<UpdateItem> items)
        {
            list.Children.Clear();
            statusPills.Children.Clear();
            available = items.Count(i => i.Status == UpdateStatus.UpdateAvailable);
            int ok = items.Count(i => i.Status == UpdateStatus.UpToDate);
            int unk = items.Count(i => i.Status == UpdateStatus.Unknown);
            int nf = items.Count(i => i.Status == UpdateStatus.NoFeed);
            string when = "Checked at " + lastChecked.Value.ToString("t", CultureInfo.CurrentCulture) + ".";

            if (items.Count == 0)
                SetStatus(G.Info, "NeutralSoft", "TextDim", "Nothing to check", when + " No supported devices or PC packages were found.");
            else if (available > 0)
                SetStatus(G.Download, "AccentGradientD", "OnGradient", available == 1 ? "1 update available" : available + " updates available",
                          when + " Downloads are checked against the vendor's checksum and never installed.");
            else if (unk + nf == 0)
                SetStatus(G.Check, "GoodSoft", "Good", "Everything is up to date", when);
            else
                SetStatus(G.Check, "GoodSoft", "Good", "No updates found",
                          when + " " + (unk + nf == 1 ? "One item" : (unk + nf) + " items") + " could not be compared; " + (unk + nf == 1 ? "its" : "their") + " vendor pages are below.");

            AddCountPill(ok, G.Check, "up to date", "Good", "GoodSoft");
            AddCountPill(nf, null, "without a feed", "TextDim", "NeutralSoft");
            AddCountPill(unk, null, "can't tell", "TextDim", "NeutralSoft");
            statusPills.Visibility = statusPills.Children.Count > 0 && (available > 0 || unk + nf > 0) ? Visibility.Visible : Visibility.Collapsed;

            if (items.Count == 0) return;

            // What needs attention first. Long lists without a clear action (up to date; can't tell - mostly PC
            // drivers that have nothing to do with a peripheral) are one collapsed "Show" row each.
            var groups = items.GroupBy(i => i.Status).OrderBy(g => g.Key == UpdateStatus.UpdateAvailable ? 0 : g.Key == UpdateStatus.NoFeed ? 1 : g.Key == UpdateStatus.Unknown ? 2 : 3);
            foreach (var grp in groups)
            {
                if (grp.Key == UpdateStatus.UpToDate || grp.Key == UpdateStatus.Unknown) { list.Children.Add(BuildCollapsed(grp.Key, grp.ToList(), list.Children.Count == 0)); continue; }
                var hdr = K.Caption(GroupTitle(grp.Key) + K.Dot + grp.Count());
                hdr.Margin = new Thickness(0, list.Children.Count == 0 ? 0 : K.S4, 0, K.S2);
                list.Children.Add(hdr);
                // every available update is its own card: one primary Download per card
                if (grp.Key == UpdateStatus.UpdateAvailable) foreach (var it in grp) list.Children.Add(RowsCard(new[] { it }, true));
                else list.Children.Add(RowsCard(grp, false));
            }
        }

        Border RowsCard(IEnumerable<UpdateItem> rows, bool hero)
        {
            var sp = new StackPanel();
            bool first = true;
            foreach (var it in rows)
            {
                if (!first) sp.Children.Add(RowGap());
                first = false;
                sp.Children.Add(BuildRow(it));
            }
            var card = K.Card(sp);
            card.Padding = new Thickness(K.S3, K.S2, K.S3, K.S2);
            return card;
        }

        static FrameworkElement RowGap()
        {
            var b = new Border { Height = 1, Margin = new Thickness(K.S3, 2, K.S3, 2), SnapsToDevicePixels = true };
            b.SetResourceReference(Border.BackgroundProperty, "Stroke");
            return b;
        }

        /// <summary>"15 up to date  Show" / "4 can't tell  Show" - expands in place to the full list.</summary>
        FrameworkElement BuildCollapsed(UpdateStatus status, List<UpdateItem> rows, bool firstInList)
        {
            var host = new StackPanel { Margin = new Thickness(0, firstInList ? 0 : K.S4, 0, 0) };
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bool good = status == UpdateStatus.UpToDate;
            var dot = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(Border.BackgroundProperty, good ? "GoodSoft" : "NeutralSoft");
            var g = K.Glyph(good ? G.Check : G.Info, 13, good ? "Good" : "TextDim"); g.HorizontalAlignment = HorizontalAlignment.Center;
            dot.Child = g;
            bar.Children.Add(dot);
            var lab = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S3, 0, K.S3, 0) };
            lab.Children.Add(K.T(rows.Count + (good ? " up to date" : " can't tell"), K.FsBody, "Text", FontWeights.SemiBold));
            var why = K.T(good ? "Nothing to do for these" : "No version to compare, mostly drivers of this PC", K.FsSmall, "TextDim");
            why.Margin = new Thickness(0, 1, 0, 0);
            lab.Children.Add(why);
            Grid.SetColumn(lab, 1); bar.Children.Add(lab);
            UIElement details = null;
            var toggle = K.Btn("Show", "GhostBtn", null);
            System.Windows.Automation.AutomationProperties.SetName(toggle, "Show " + (good ? "up to date items" : "items that can't be compared"));
            toggle.Click += (o, e) =>
            {
                if (details == null) { details = RowsCard(rows, false); ((FrameworkElement)details).Margin = new Thickness(0, K.S2, 0, K.S1); host.Children.Add(details); toggle.Content = "Hide"; return; }
                bool show = details.Visibility != Visibility.Visible;
                details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = show ? "Hide" : "Show";
            };
            toggle.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(toggle, 2); bar.Children.Add(toggle);
            var card = K.Card(bar);
            card.Padding = new Thickness(K.S4, K.S3, K.S3, K.S3); card.Margin = new Thickness(0);
            host.Children.Add(card);
            return host;
        }

        static string GroupTitle(UpdateStatus s)
        {
            switch (s)
            {
                case UpdateStatus.UpdateAvailable: return "Update available";
                case UpdateStatus.UpToDate: return "Up to date";
                case UpdateStatus.Unknown: return "Can't tell";
                default: return "No public feed";
            }
        }

        /// <summary>"Installed 5.12.0  ->  5.14.1" (the new version in the accent), never cut off (wraps if it must).</summary>
        static TextBlock Versions(UpdateItem it)
        {
            string inst = it.Installed ?? "unknown";
            if (it.Status == UpdateStatus.NoFeed && it.Installed == null) return null;
            var t = K.T("", K.FsSmall, "TextDim"); t.Margin = new Thickness(0, 3, 0, 0);
            t.Inlines.Add(new Run("Installed "));
            var iv = new Run(inst); iv.SetResourceReference(TextElement.ForegroundProperty, "Text");
            t.Inlines.Add(iv);
            // no "latest" for up to date rows: it is often an OLDER catalog entry
            if (it.Status == UpdateStatus.UpToDate || it.Status == UpdateStatus.NoFeed) return t;
            t.Inlines.Add(new Run("  \u2192  "));
            var lv = new Run(it.Latest ?? "unknown") { FontWeight = FontWeights.SemiBold };
            lv.SetResourceReference(TextElement.ForegroundProperty, it.Status == UpdateStatus.UpdateAvailable ? "Accent" : "Text");
            t.Inlines.Add(lv);
            return t;
        }

        // Row layout: [title, meta, versions, note | status + actions]. In a narrow card the download button drops its
        // label (tooltip keeps it) and, narrower still, the actions move under the text instead of squeezing the title.
        const double IconOnlyBelow = 600, StackBelow = 440;

        FrameworkElement BuildRow(UpdateItem it)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = K.T(Title(it.Device ?? "?"), K.FsBody, "Text", FontWeights.SemiBold);
            if (name.Text != it.Device) name.ToolTip = it.Device;
            left.Children.Add(name);
            string sub = it.Vendor;
            if (it.ReleaseDate.HasValue) sub += K.Dot + it.ReleaseDate.Value.ToString("d MMM yyyy", CultureInfo.CurrentCulture).Replace(' ', '\u00A0');
            if (it.DownloadSize > 0) sub += K.Dot + Size(it.DownloadSize).Replace(' ', '\u00A0');
            var subT = K.T(sub, K.FsSmall, "TextDim"); subT.Margin = new Thickness(0, 2, 0, 0);
            left.Children.Add(subT);
            var v = Versions(it);
            if (v != null)
            {
                if (it.Status == UpdateStatus.UpToDate && it.Latest != null && it.Installed != null && it.Latest != it.Installed)
                    v.ToolTip = "Vendor catalog lists " + it.Latest + ".";
                left.Children.Add(v);
            }
            if (!string.IsNullOrEmpty(it.Note))
            {
                var n = K.T(Sentence(it.Note), K.FsSmall, "TextFaint"); n.Margin = new Thickness(0, K.S1, 0, 0);
                left.Children.Add(n);
            }
            g.Children.Add(left);

            // no status badge per row: the group caption above already says it
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            Button dl = null;
            // Download only where it is useful: an update, or a package we could not compare. Never for up-to-date rows.
            if (!string.IsNullOrEmpty(it.DownloadUrl) && it.Status != UpdateStatus.UpToDate)
            {
                var prog = new ProgressBar { Width = 88, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, K.S3, 0) };
                // the one primary action: an update that is really available; a package we could not compare stays quiet
                dl = K.IconBtn(G.Download, "Download", it.Status == UpdateStatus.UpdateAvailable ? "AccentBtn" : null, (o, e) => ConfirmDownload(it, dl, prog));
                dl.ToolTip = "Download and verify: saves the vendor file and checks its checksum. Nothing is installed.";
                System.Windows.Automation.AutomationProperties.SetName(dl, "Download and verify " + name.Text);
                right.Children.Add(prog);
                right.Children.Add(dl);
            }
            var dlButton = dl;
            Action<double> layout = w =>
            {
                bool iconOnly = w > 0 && w < IconOnlyBelow, stack = w > 0 && w < StackBelow;
                if (dlButton != null)
                {
                    var sp = dlButton.Content as StackPanel;
                    if (sp != null && sp.Children.Count == 2)
                    {
                        sp.Children[1].Visibility = iconOnly && !stack ? Visibility.Collapsed : Visibility.Visible;
                        ((FrameworkElement)sp.Children[0]).Margin = new Thickness(0, 0, iconOnly && !stack ? 0 : K.S2, 0);
                    }
                }
                Grid.SetRow(right, stack ? 1 : 0); Grid.SetColumn(right, stack ? 0 : 1);
                right.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                right.Margin = stack ? new Thickness(0, K.S3, 0, 0) : new Thickness(K.S3, 0, 0, 0);
            };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout(0);
            g.SizeChanged += (o, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) layout(e.NewSize.Width); };
            Button vp;
            // Text label only where the vendor page IS the action (no-feed rows); elsewhere a quiet icon button.
            if (it.Status == UpdateStatus.NoFeed)
            {
                vp = K.IconBtn(G.Open, "Vendor page", null, (o, e) => K.OpenUrl(it.VendorPageUrl));
                vp.ToolTip = "Opens in your browser\n" + it.VendorPageUrl;
            }
            else
            {
                vp = K.GlyphBtn(G.Open, "Open vendor page", (o, e) => K.OpenUrl(it.VendorPageUrl));
                vp.ToolTip = "Open vendor page\n" + it.VendorPageUrl;
                vp.Margin = new Thickness(K.S1, 0, 0, 0);
            }
            System.Windows.Automation.AutomationProperties.SetName(vp, "Open vendor page for " + name.Text);
            right.Children.Add(vp);
            g.Children.Add(right);

            var row = K.ListRow(g);
            row.Padding = new Thickness(K.S3, K.S3, K.S3, K.S3);
            return row;
        }

        /// <summary>"VOID WIRELESS V2 RECEIVER" -> "Void Wireless V2 Receiver" (feeds shout; the app-wide display style).</summary>
        static string Title(string s)
        {
            // Lenovo appends the Windows versions to every name ("Audio Driver - 11", "Patch for X - 10/11"): noise here.
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+-\s+(10[^/]*/)?11$", "");
            return K.DisplayName(s);
        }

        static string Sentence(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        static TextBlock Mono(string s, string brush)
        {
            var t = K.T(s, K.FsSmall, brush); t.FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas");
            t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = s;
            return t;
        }

        static string Size(long b)
        {
            if (b >= 1024L * 1024 * 1024) return (b / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.CurrentCulture) + " GB";
            if (b >= 1024L * 1024) return (b / (1024.0 * 1024)).ToString("0.0", CultureInfo.CurrentCulture) + " MB";
            if (b >= 1024) return (b / 1024.0).ToString("0", CultureInfo.CurrentCulture) + " KB";
            return b + " bytes";
        }

        static string DownloadFolder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Perifericious"); }
        }

        void ConfirmDownload(UpdateItem it, Button dl, ProgressBar prog)
        {
            if (AppOptions.Offline) { ShowMessage("Demo mode: nothing was downloaded.", false); return; }
            Uri u;
            if (!Uri.TryCreate(it.DownloadUrl, UriKind.Absolute, out u)) { ShowError("The vendor link is not valid."); return; }
            string file = Path.GetFileName(u.AbsolutePath);
            string size = it.DownloadSize > 0 ? Size(it.DownloadSize) : "unknown size";
            string body =
                "File:  " + file + "\n" +
                "From:  " + u.Host + "\n" +
                "Size:  " + size + "\n" +
                "Saved to:  Downloads\\Perifericious\n\n" +
                "Perifericious checks it against the vendor's published checksum and deletes it if it does not match. " +
                "It is never installed, run or flashed: you decide what to do with it.";
            UiMainWindow.Ask("Download " + Title(it.Device ?? "this update") + "?", body, "Download", () => StartDownload(it, dl, prog));
        }

        void StartDownload(UpdateItem it, Button dl, ProgressBar prog)
        {
            dl.IsEnabled = false;
            prog.Value = 0; prog.Visibility = Visibility.Visible;
            var p = new Progress<double>(v => prog.Value = v);
            Task<string> t;
            try { t = UpdateChecker.DownloadAsync(it, DownloadFolder, p); }
            catch (Exception ex) { dl.IsEnabled = true; prog.Visibility = Visibility.Collapsed; ShowError(K.Friendly(ex)); return; }
            t.ContinueWith(r =>
            {
                prog.Visibility = Visibility.Collapsed;
                if (r.IsFaulted)
                {
                    dl.IsEnabled = true;
                    ShowError("Download failed: " + K.Friendly(r.Exception));
                    return;
                }
                string path = r.Result;
                var parent = (Panel)dl.Parent;
                int idx = parent.Children.IndexOf(dl);
                parent.Children.Remove(dl);
                var show = K.IconBtn(G.Folder, "Show file", null, (o, e) => ShowInFolder(path));
                show.ToolTip = path;
                parent.Children.Insert(idx, show);
                ShowMessage("Downloaded and checksum verified: " + Path.GetFileName(path) + ". Nothing was installed.", false);
                RaiseStatus();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>Testing (--offline): sample results for the demo devices. Nothing here is real and nothing goes online.</summary>
        static List<UpdateItem> DemoItems()
        {
            const string corsair = "https://www.corsair.com/us/en/s/downloads", lenovo = "https://pcsupport.lenovo.com/";
            var l = new List<UpdateItem>();
            l.Add(new UpdateItem { Vendor = "Corsair", Device = "VOID WIRELESS V2", Installed = "5.12.0", Latest = "5.14.1", Status = UpdateStatus.UpdateAvailable,
                                   ReleaseDate = new DateTime(2026, 10, 14), DownloadUrl = "https://example.invalid/void-wireless-v2-5.14.1.bin", DownloadSize = 1887436,
                                   Note = "Installed version read from the headset", VendorPageUrl = corsair });
            l.Add(new UpdateItem { Vendor = "Lenovo", Device = "Legion Spectrum Keyboard Firmware - 11", Installed = "1.0.0.12", Latest = "1.0.0.15", Status = UpdateStatus.UpdateAvailable,
                                   ReleaseDate = new DateTime(2026, 9, 2), DownloadUrl = "https://example.invalid/spectrum-fw.exe", DownloadSize = 8650752, VendorPageUrl = lenovo });
            l.Add(new UpdateItem { Vendor = "Logitech", Device = "G305 LIGHTSPEED mouse + receiver", Installed = "RQM 68.03.B0009", Status = UpdateStatus.NoFeed,
                                   Note = "Only updates through Logitech G HUB", VendorPageUrl = "https://support.logi.com/hc/en-us/search?query=G305" });
            l.Add(new UpdateItem { Vendor = "Lenovo", Device = "Realtek Audio Driver - 10/11", Status = UpdateStatus.Unknown, Latest = "6.0.9600.1",
                                   DownloadUrl = "https://example.invalid/realtek.exe", DownloadSize = 352321536, Note = "Can't tell whether this package applies to this PC", VendorPageUrl = lenovo });
            l.Add(new UpdateItem { Vendor = "Lenovo", Device = "Intel Bluetooth Driver - 11", Status = UpdateStatus.Unknown, Note = "Not found on this PC, so there is nothing to compare", VendorPageUrl = lenovo });
            l.Add(new UpdateItem { Vendor = "Corsair", Device = "VOID WIRELESS V2 RECEIVER", Installed = "3.4.2", Latest = "3.4.2", Status = UpdateStatus.UpToDate, VendorPageUrl = corsair });
            l.Add(new UpdateItem { Vendor = "Lenovo", Device = "BIOS Update - 11", Installed = "KWCN44WW", Latest = "KWCN44WW", Status = UpdateStatus.UpToDate, VendorPageUrl = lenovo });
            l.Add(new UpdateItem { Vendor = "Lenovo", Device = "Chipset Driver - 10/11", Installed = "10.1.19", Latest = "10.1.19", Status = UpdateStatus.UpToDate, VendorPageUrl = lenovo });
            l.Add(new UpdateItem { Vendor = "Lenovo", Device = "Intel Graphics Driver - 11", Installed = "31.0.101.5590", Latest = "31.0.101.5590", Status = UpdateStatus.UpToDate, VendorPageUrl = lenovo });
            return l;
        }

        static void ShowInFolder(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
        }
    }
}

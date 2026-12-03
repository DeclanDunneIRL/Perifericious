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

namespace OpenPeriph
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
        TextBlock progressText;
        StackPanel list;
        WrapPanel summary;
        bool checking, checkedOnce;
        DateTime? lastChecked;
        int available;

        public UiUpdatesPage(Func<IDictionary<string, string>> overrides, Func<bool> devicesReady) : base("Updates", G.Updates)
        {
            this.devicesReady = devicesReady;
            this.overrides = overrides;
            TitleText.Text = "Updates";
            SubText.Text = "Firmware and drivers for your devices and this PC. OpenPeriph never installs or flashes anything.";
            ChipRow.Visibility = Visibility.Collapsed;
            checkBtn = K.IconBtn(G.Refresh, "Check now", null, (o, e) => Check());
            HeaderRight.Children.Add(checkBtn);

            summary = K.Wrap(); summary.Margin = new Thickness(0, 0, 0, K.S3);
            Body.Children.Add(summary);
            progressText = K.T("", K.FsSmall, "TextDim"); progressText.Margin = new Thickness(0, 0, 0, K.S3);
            Body.Children.Add(progressText);
            list = new StackPanel();
            Body.Children.Add(list);
            ShowEmpty("Not checked yet", "Checks Corsair and Lenovo's public update feeds. Takes a couple of seconds.");
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return checking; } }
        public override string NavBattery { get { return available > 0 ? available.ToString() : null; } }

        public override void OnShown()
        {
            if (!checkedOnce) Check();
        }

        void ShowEmpty(string title, string text)
        {
            list.Children.Clear();
            var sp = new StackPanel { Margin = new Thickness(0, K.S6, 0, K.S6), HorizontalAlignment = HorizontalAlignment.Center };
            var g = K.Glyph(G.Updates, 32, "TextFaint"); g.HorizontalAlignment = HorizontalAlignment.Center;
            var t = K.T(title, K.FsCard, "Text", FontWeights.SemiBold); t.HorizontalAlignment = HorizontalAlignment.Center; t.Margin = new Thickness(0, K.S3, 0, 0);
            var d = K.T(text, K.FsSmall, "TextDim"); d.HorizontalAlignment = HorizontalAlignment.Center; d.TextAlignment = TextAlignment.Center; d.Margin = new Thickness(0, K.S1, 0, 0);
            sp.Children.Add(g); sp.Children.Add(t); sp.Children.Add(d);
            list.Children.Add(K.Card(sp));
        }

        void Check()
        {
            if (checking) return;
            checking = true; checkedOnce = true;
            checkBtn.IsEnabled = false;
            progressText.Text = "Checking...";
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
            var prog = new Progress<string>(s => progressText.Text = s);
            Task<List<UpdateItem>> t;
            try { t = UpdateChecker.CheckAsync(ov, prog); }
            catch (Exception ex) { t = Task.FromResult<List<UpdateItem>>(null); ShowError(K.Friendly(ex)); }
            t.ContinueWith(r =>
            {
                checking = false;
                checkBtn.IsEnabled = true;
                if (r.IsFaulted || r.Result == null)
                {
                    progressText.Text = "";
                    if (r.IsFaulted) ShowError("Update check failed: " + K.Friendly(r.Exception));
                    RaiseStatus();
                    return;
                }
                lastChecked = DateTime.Now;
                SubText.Text = "Firmware and drivers for your devices and this PC. Last checked " + lastChecked.Value.ToString("t", CultureInfo.CurrentCulture) + ".";
                progressText.Text = "";
                Show(r.Result);
                RaiseStatus();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Show(List<UpdateItem> items)
        {
            list.Children.Clear();
            summary.Children.Clear();
            available = items.Count(i => i.Status == UpdateStatus.UpdateAvailable);
            int ok = items.Count(i => i.Status == UpdateStatus.UpToDate);
            int unk = items.Count(i => i.Status == UpdateStatus.Unknown);
            int nf = items.Count(i => i.Status == UpdateStatus.NoFeed);
            // one plain line; green only when everything really was compared and is current
            var parts = new List<string>();
            if (available > 0) parts.Add(available + (available == 1 ? " update available" : " updates available"));
            else if (unk + nf > 0) parts.Add("Nothing new for " + ok + (ok == 1 ? " item" : " items"));
            if (unk > 0) parts.Add(unk + " unknown");
            if (nf > 0) parts.Add(nf + " without a public feed");
            bool allGood = available == 0 && unk + nf == 0;
            var line = K.T(allGood ? "Everything is up to date" : string.Join(K.Dot, parts.ToArray()), K.FsBody,
                           available > 0 ? "Accent" : allGood ? "Good" : "TextDim", available > 0 || allGood ? FontWeights.SemiBold : FontWeights.Normal);
            line.VerticalAlignment = VerticalAlignment.Center;
            summary.Children.Add(line);

            if (items.Count == 0) { ShowEmpty("Nothing to check", "No supported devices were found."); return; }

            // What needs attention first. Long lists without a clear action (up to date; can't tell - mostly PC
            // drivers that have nothing to do with a peripheral) are one collapsed "Show" row each.
            var groups = items.GroupBy(i => i.Status).OrderBy(g => g.Key == UpdateStatus.UpdateAvailable ? 0 : g.Key == UpdateStatus.NoFeed ? 1 : g.Key == UpdateStatus.Unknown ? 2 : 3);
            foreach (var grp in groups)
            {
                if (grp.Key == UpdateStatus.UpToDate || grp.Key == UpdateStatus.Unknown) { list.Children.Add(BuildCollapsed(grp.Key, grp.ToList(), list.Children.Count == 0)); continue; }
                var hdr = K.T(GroupTitle(grp.Key), K.FsSmall, "TextDim", FontWeights.SemiBold);
                hdr.Margin = new Thickness(0, list.Children.Count == 0 ? 0 : K.S4, 0, K.S2);
                list.Children.Add(hdr);
                list.Children.Add(RowsCard(grp));
            }
        }

        Border RowsCard(IEnumerable<UpdateItem> rows)
        {
            var sp = new StackPanel();
            bool first = true;
            foreach (var it in rows)
            {
                if (!first) sp.Children.Add(K.Divider());
                first = false;
                sp.Children.Add(BuildRow(it));
            }
            var card = K.Card(sp);
            card.Padding = new Thickness(K.S6, K.S3, K.S4, K.S3);
            return card;
        }

        /// <summary>"15 up to date  Show" / "4 can't tell  Show" - expands in place to the full list.</summary>
        FrameworkElement BuildCollapsed(UpdateStatus status, List<UpdateItem> rows, bool firstInList)
        {
            var host = new StackPanel { Margin = new Thickness(0, firstInList ? 0 : K.S4, 0, 0) };
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var lab = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bool good = status == UpdateStatus.UpToDate;
            var g = K.Glyph(good ? G.Check : G.Info, 13, good ? "Good" : "TextDim"); g.Margin = new Thickness(0, 0, K.S3, 0);
            lab.Children.Add(g);
            lab.Children.Add(K.T(rows.Count + (good ? " up to date" : " can't tell"), K.FsBody, "Text", FontWeights.SemiBold));
            if (!good)
            {
                var why = K.T("No version to compare, mostly drivers of this PC", K.FsSmall, "TextFaint");
                why.VerticalAlignment = VerticalAlignment.Center; why.Margin = new Thickness(K.S3, 1, 0, 0);
                lab.Children.Add(why);
            }
            bar.Children.Add(lab);
            UIElement details = null;
            var toggle = K.Btn("Show", "GhostBtn", null);
            toggle.Padding = new Thickness(K.S3, 4, K.S3, 4);
            toggle.Click += (o, e) =>
            {
                if (details == null) { details = RowsCard(rows); ((FrameworkElement)details).Margin = new Thickness(0, K.S2, 0, K.S3); host.Children.Add(details); toggle.Content = "Hide"; return; }
                bool show = details.Visibility != Visibility.Visible;
                details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                toggle.Content = show ? "Hide" : "Show";
            };
            Grid.SetColumn(toggle, 1); bar.Children.Add(toggle);
            var card = K.Card(bar);
            card.Padding = new Thickness(K.S6, K.S2, K.S3, K.S2); card.Margin = new Thickness(0);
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

        /// <summary>"Installed: 5.12.0  \u00B7  Latest: 5.14.1" in the body font, never cut off (wraps if it must).</summary>
        static string Versions(UpdateItem it)
        {
            if (it.Status == UpdateStatus.NoFeed) return it.Installed != null ? "Installed: " + it.Installed : null;
            string inst = "Installed: " + (it.Installed ?? "unknown");
            if (it.Status == UpdateStatus.UpToDate) return inst;   // no "latest" here: it is often an OLDER catalog entry
            return inst + K.Dot + "Latest: " + (it.Latest ?? "unknown");
        }

        // Row layout: [title, meta, versions, note | status + actions]. In a narrow card the download button drops its
        // label (tooltip keeps it) and, narrower still, the actions move under the text instead of squeezing the title.
        const double IconOnlyBelow = 600, StackBelow = 440;

        FrameworkElement BuildRow(UpdateItem it)
        {
            var g = new Grid { Margin = new Thickness(0, K.S1, 0, K.S1) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var name = K.T(Title(it.Device ?? "?"), K.FsBody, "Text", FontWeights.SemiBold);
            left.Children.Add(name);
            string sub = it.Vendor;
            if (it.ReleaseDate.HasValue) sub += K.Dot + it.ReleaseDate.Value.ToString("d MMM yyyy", CultureInfo.CurrentCulture).Replace(' ', '\u00A0');
            if (it.DownloadSize > 0) sub += K.Dot + Size(it.DownloadSize).Replace(' ', '\u00A0');
            var subT = K.T(sub, K.FsSmall, "TextDim"); subT.Margin = new Thickness(0, 2, 0, 0);
            left.Children.Add(subT);
            var vtext = Versions(it);
            if (vtext != null)
            {
                var v = K.T(vtext, K.FsSmall, it.Status == UpdateStatus.UpdateAvailable ? "Accent" : "TextDim"); v.Margin = new Thickness(0, 2, 0, 0);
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

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            var badge = Badge(it.Status);
            badge.Margin = new Thickness(0, 0, K.S2, 0);
            right.Children.Add(badge);
            Button dl = null;
            // Download only where it is useful: an update, or a package we could not compare. Never for up-to-date rows.
            if (!string.IsNullOrEmpty(it.DownloadUrl) && it.Status != UpdateStatus.UpToDate)
            {
                var prog = new ProgressBar { Width = 88, Minimum = 0, Maximum = 1, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, K.S3, 0) };
                dl = K.IconBtn(G.Download, "Download & verify", it.Status == UpdateStatus.UpdateAvailable ? "AccentBtn" : null, (o, e) => ConfirmDownload(it, dl, prog));
                dl.ToolTip = "Download & verify: downloads the vendor file and checks its checksum. Nothing is installed.";
                dl.Padding = new Thickness(K.S3, 4, K.S3, 4);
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
                        sp.Children[1].Visibility = iconOnly ? Visibility.Collapsed : Visibility.Visible;
                        ((FrameworkElement)sp.Children[0]).Margin = new Thickness(0, 0, iconOnly ? 0 : K.S2, 0);
                    }
                }
                Grid.SetRow(right, stack ? 1 : 0); Grid.SetColumn(right, stack ? 0 : 1);
                right.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                right.Margin = stack ? new Thickness(0, K.S2, 0, 0) : new Thickness(K.S3, 0, 0, 0);
            };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout(0);
            g.SizeChanged += (o, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) layout(e.NewSize.Width); };
            var vp = K.IconBtn(G.Open, "Vendor page", "GhostBtn", (o, e) => K.OpenUrl(it.VendorPageUrl));
            vp.ToolTip = it.VendorPageUrl;
            vp.Padding = new Thickness(K.S2, 4, K.S1, 4);
            // Text label only where the vendor page IS the action (no-feed rows); elsewhere a quiet icon button.
            if (it.Status != UpdateStatus.NoFeed)
            {
                vp = K.GlyphBtn(G.Open, "Open vendor page", (o, e) => K.OpenUrl(it.VendorPageUrl));
                vp.ToolTip = "Open vendor page\n" + it.VendorPageUrl;
            }
            right.Children.Add(vp);
            g.Children.Add(right);
            return g;
        }

        /// <summary>"VOID WIRELESS V2 RECEIVER" -> "VOID Wireless V2 Receiver" (feeds shout; keep short tokens as-is).</summary>
        static string Title(string s)
        {
            // Lenovo appends the Windows versions to every name ("Audio Driver - 11", "Patch for X - 10/11"): noise here.
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+-\s+(10[^/]*/)?11$", "");
            if (s.Any(char.IsLower)) return s;
            var parts = s.Split(' ').Select(w => w.Length <= 4 ? w : w.Substring(0, 1) + w.Substring(1).ToLowerInvariant());
            return string.Join(" ", parts.ToArray());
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

        static Border Badge(UpdateStatus s)
        {
            switch (s)
            {
                case UpdateStatus.UpdateAvailable: return K.Pill(null, "Update", "AccentText", "Accent");
                case UpdateStatus.UpToDate: return K.Pill(G.Check, "Up to date", "Good", "GoodSoft");
                case UpdateStatus.Unknown: return K.Pill(null, "Unknown", "TextDim", "NeutralSoft");
                default: return K.Pill(null, "No feed", "TextDim", "NeutralSoft");
            }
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
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "OpenPeriph"); }
        }

        void ConfirmDownload(UpdateItem it, Button dl, ProgressBar prog)
        {
            Uri u;
            if (!Uri.TryCreate(it.DownloadUrl, UriKind.Absolute, out u)) { ShowError("The vendor link is not valid."); return; }
            string file = Path.GetFileName(u.AbsolutePath);
            string size = it.DownloadSize > 0 ? Size(it.DownloadSize) : "unknown size";
            string body =
                "File:  " + file + "\n" +
                "From:  " + u.Host + "\n" +
                "Size:  " + size + "\n" +
                "Saved to:  Downloads\\OpenPeriph\n\n" +
                "OpenPeriph checks it against the vendor's published checksum and deletes it if it does not match. " +
                "It will NOT be installed, run or flashed - you decide what to do with it.";
            UiMainWindow.Ask("Download " + it.Device + "?", body, "Download", () => StartDownload(it, dl, prog));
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
                show.Padding = new Thickness(K.S3, 4, K.S3, 4);
                show.ToolTip = path;
                parent.Children.Insert(idx, show);
                ShowMessage("Downloaded and checksum verified: " + Path.GetFileName(path) + ". Nothing was installed.", false);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static void ShowInFolder(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
        }
    }
}

// UiSupportedPage.cs - "Supported devices": the catalog of every driver + model pack, grouped by kind and brand, with the
// verified/untested status, a search box and Verified / Untested filter chips, the device files that were ignored (and
// why), and how to add a device. The catalog is gathered off the UI thread the first time the page is shown; the rows are
// built once and filtering only flips their visibility. C# 5, ASCII only.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Perifericious
{
    sealed class SupportedFeature : UiFeature
    {
        public override string Id { get { return "supported"; } }
        public override NavGroup Group { get { return NavGroup.System; } }
        public override string Title { get { return "Supported devices"; } }
        public override string Glyph { get { return G.Library; } }
        public override int Order { get { return 20; } }
        public override string[] Aliases { get { return new[] { "supported devices", "devices", "catalog" }; } }
        public override string Tip { get { return "Every device Perifericious knows, and any device files it ignored"; } }
        public override UiPage CreatePage(FeatureContext c) { return new UiSupportedPage(); }
    }

    sealed class UiSupportedPage : UiPage
    {
        const string AddingDevicesUrl = UiAboutPage.RepoUrl + "/blob/main/app/docs/ADDING-DEVICES.md";
        const string GlyphSearch = "\uE721", GlyphBook = "\uE82D";
        const string VerifiedTip = "Tested on real hardware with a record / write / read back / restore check";

        bool built, building;

        sealed class Catalog
        {
            public List<SupportedModel> Models;
            public int Drivers;
            public List<Tuple<string, string>> Ignored;   // text shown, tooltip (full path)
        }

        // one model row and the text the search looks in
        sealed class Entry { public SupportedModel M; public FrameworkElement Row; public string Hay; }
        sealed class Brand { public TextBlock Caption; public List<Entry> Items = new List<Entry>(); }
        sealed class Kind { public Border Card; public TextBlock Desc; public List<Brand> Brands = new List<Brand>(); public int Total, Verified; }

        readonly List<Kind> kinds = new List<Kind>();
        readonly Border loadingCard, emptyCard;
        TextBlock emptyTitle;
        TextBox search;
        TextBlock searchHint;
        Button searchClear;
        RadioButton chipAll, chipVerified, chipUntested;
        Grid filterBar;
        readonly DispatcherTimer debounce;

        public UiSupportedPage() : base("Supported devices", G.Library)
        {
            TitleText.Text = "Supported devices";
            SubText.Text = "Gathering the catalog...";
            ChipRow.Visibility = Visibility.Collapsed;

            BuildFilterBar();

            loadingCard = K.Card(Empty(G.Library, "Gathering the catalog", "Reading every driver and device file. This takes a moment."));
            Body.Children.Add(loadingCard);

            var es = new StackPanel();
            TextBlock dummy;
            es.Children.Add(EmptyWithTitle(GlyphSearch, "Nothing matches", "Check the spelling, or try the brand or a shorter name. Not listed at all? See \"Adding a device\" below.", out emptyTitle, out dummy));
            var clear = K.Btn("Show all models", null, (o, e) => ClearFilters());
            clear.HorizontalAlignment = HorizontalAlignment.Left; clear.Margin = new Thickness(56, K.S2, 0, K.S1);
            es.Children.Add(clear);
            emptyCard = K.Card(es); emptyCard.Visibility = Visibility.Collapsed;
            Body.Children.Add(emptyCard);

            debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
            debounce.Tick += (o, e) => { debounce.Stop(); Apply(); };

            // Ctrl+F jumps to the search box while this page has focus
            Root.PreviewKeyDown += (o, e) =>
            {
                if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && search.IsEnabled) { search.Focus(); search.SelectAll(); e.Handled = true; }
            };
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return building; } }

        // ------------------------------------------------------------------ filter bar (search + chips), under the subtitle

        void BuildFilterBar()
        {
            filterBar = new Grid { Margin = new Thickness(0, K.S4, 0, 0), IsEnabled = false };
            filterBar.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 160, MaxWidth = 360 });
            filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            filterBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) });

            var box = new Grid { VerticalAlignment = VerticalAlignment.Center };
            // text starts at 34, right of the magnifier; 32 tall like the filter chips beside it
            search = new TextBox { Height = 32, Padding = new Thickness(34, 0, 34, 0), VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Search by name, brand, feature or USB ID (Ctrl+F)" };
            System.Windows.Automation.AutomationProperties.SetName(search, "Search models");
            box.Children.Add(search);
            var glass = K.Glyph(GlyphSearch, 13, "TextFaint");
            glass.IsHitTestVisible = false; glass.HorizontalAlignment = HorizontalAlignment.Left; glass.Margin = new Thickness(12, 0, 0, 0);
            box.Children.Add(glass);
            searchHint = K.T("Search models", K.FsBody, "TextFaint");
            searchHint.IsHitTestVisible = false; searchHint.VerticalAlignment = VerticalAlignment.Center; searchHint.Margin = new Thickness(35, 0, 34, 0);
            searchHint.TextWrapping = TextWrapping.NoWrap; searchHint.TextTrimming = TextTrimming.CharacterEllipsis;
            box.Children.Add(searchHint);
            searchClear = K.GlyphBtn(G.Close, "Clear search", (o, e) => { search.Clear(); search.Focus(); });
            ((TextBlock)searchClear.Content).FontSize = 10;
            searchClear.HorizontalAlignment = HorizontalAlignment.Right; searchClear.Visibility = Visibility.Collapsed;
            box.Children.Add(searchClear);
            search.TextChanged += (o, e) =>
            {
                searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                searchClear.Visibility = search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                debounce.Stop(); debounce.Start();
            };
            search.KeyDown += (o, e) => { if (e.Key == Key.Escape && search.Text.Length > 0) { search.Clear(); e.Handled = true; } };
            filterBar.Children.Add(box);

            var chips = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(K.S3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            chipAll = FilterChip("All", 0); chipAll.IsChecked = true;
            chipVerified = FilterChip("Verified", 1);
            chipUntested = FilterChip("Untested", 2);
            chipVerified.ToolTip = VerifiedTip;
            chipUntested.ToolTip = "Built from open-source protocol notes and checked with dry-run tests";
            chips.Children.Add(chipAll); chips.Children.Add(chipVerified); chips.Children.Add(chipUntested);
            chipUntested.Margin = new Thickness(0);
            Grid.SetColumn(chips, 1); filterBar.Children.Add(chips);

            // the header's subtitle stack: the bar stays put while the list scrolls
            var below = ChipRow.Parent as Panel;
            if (below != null) below.Children.Add(filterBar); else Body.Children.Insert(0, filterBar);
        }

        RadioButton FilterChip(string text, int mode)
        {
            var r = K.Chip(text, "supported-filter", mode);
            r.Margin = new Thickness(0, 0, K.S2, 0);
            r.Checked += (o, e) => { if (built) Apply(); };
            return r;
        }

        static void SetChip(RadioButton r, string text, int n)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            // the count rides along in the chip's own colour, a touch quieter
            sp.Children.Add(new TextBlock { Text = n.ToString(CultureInfo.InvariantCulture), Opacity = 0.75, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            r.Content = sp;
            System.Windows.Automation.AutomationProperties.SetName(r, text + ", " + n);
        }

        void ClearFilters()
        {
            search.Clear();
            chipAll.IsChecked = true;
            Apply();
        }

        // ------------------------------------------------------------------ gather + build

        public override void OnShown()
        {
            if (built || building) return;
            building = true;
            Task.Run(() =>
            {
                var c = new Catalog();
                var drivers = DriverCatalog.Drivers.Where(d => d.Id != DemoDriver.DriverId).ToList();
                c.Drivers = drivers.Count;
                c.Models = new List<SupportedModel>();
                foreach (var d in drivers) { try { c.Models.AddRange(d.Models); } catch { } }
                c.Ignored = ModelPacks.Problems.Select(p => Tuple.Create(
                        ShortFile(p.File) + (p.Model != null ? " (" + p.Model + ")" : "") + ": " + p.Reason, p.File))
                    .Concat(DriverCatalog.Problems.Select(s => Tuple.Create(s, (string)null)))
                    .Concat(FeatureCatalog.Problems.Select(s => Tuple.Create("Page: " + s, (string)null)))
                    .Concat(DemoDriver.Problems.Select(s => Tuple.Create("--demo " + s + ": no catalog model matches", (string)null)))
                    .ToList();
                return c;
            }).ContinueWith(t =>
            {
                building = false; built = true;
                if (t.IsFaulted)
                {
                    SubText.Text = "The catalog could not be read.";
                    loadingCard.Child = Empty(G.Error, "Could not read the catalog", K.Friendly(t.Exception) + ". Restart Perifericious to try again.");
                    RaiseStatus();
                    return;
                }
                Build(t.Result);
                RaiseStatus();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>"devices/corsair-bragi/x.json" stays as is; a local full path shows as its file name (full path in the tooltip).</summary>
        static string ShortFile(string f)
        {
            if (string.IsNullOrEmpty(f)) return "(unknown file)";
            try { return System.IO.Path.IsPathRooted(f) ? System.IO.Path.GetFileName(f) : f; } catch { return f; }
        }

        static string KindTitle(DeviceKind k)
        {
            switch (k)
            {
                case DeviceKind.Headset: return "Headsets";
                case DeviceKind.Keyboard: return "Keyboards";
                case DeviceKind.Mouse: return "Mice";
                default: return "Other";
            }
        }

        static string KindGlyph(DeviceKind k)
        {
            switch (k)
            {
                case DeviceKind.Headset: return G.Headset;
                case DeviceKind.Keyboard: return G.Keyboard;
                case DeviceKind.Mouse: return G.Mouse;
                default: return G.Device;
            }
        }

        void Build(Catalog c)
        {
            Body.Children.Remove(loadingCard);
            int verified = c.Models.Count(m => m.VerifiedOnHardware);
            SubText.Text = Plural(c.Models.Count, "model") + " from " + Plural(c.Drivers, "driver") + ". Hover a model for its USB IDs and source.";
            SetChip(chipAll, "All", c.Models.Count);
            SetChip(chipVerified, "Verified", verified);
            SetChip(chipUntested, "Untested", c.Models.Count - verified);
            filterBar.IsEnabled = true;

            int at = Body.Children.IndexOf(emptyCard);

            // ignored device files first: if something was skipped, that is what the user came here for
            if (c.Ignored.Count > 0)
            {
                var sp = new StackPanel();
                var pill = K.Pill(G.Warning, "Skipped", "Warn", "WarnSoft");
                sp.Children.Add(K.CardHeader(c.Ignored.Count == 1 ? "1 device file was ignored" : c.Ignored.Count + " device files were ignored",
                    "Nothing in these files is used. Fix the reason shown, then restart Perifericious.", pill));
                foreach (var s in c.Ignored)
                {
                    var t = K.T(s.Item1, K.FsSmall, "TextDim"); t.Margin = new Thickness(0, 2, 0, 2);
                    t.ToolTip = s.Item2;
                    sp.Children.Add(t);
                }
                var card = K.Card(sp);
                card.SetResourceReference(Border.BorderBrushProperty, "Warn");
                Body.Children.Insert(at++, card);
            }

            foreach (var kg in c.Models.GroupBy(m => m.Kind).OrderBy(g => (int)g.Key))
            {
                var kind = new Kind { Total = kg.Count(), Verified = kg.Count(m => m.VerifiedOnHardware) };
                var sp = new StackPanel();
                sp.Children.Add(KindHeader(kg.Key, out kind.Desc));
                foreach (var vg in kg.GroupBy(m => m.Vendor ?? "").OrderByDescending(g => g.Any(m => m.VerifiedOnHardware)).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    var brand = new Brand();
                    brand.Caption = K.Caption(string.Equals(vg.Key, "Any", StringComparison.OrdinalIgnoreCase) ? "Any brand" : vg.Key);
                    sp.Children.Add(brand.Caption);
                    foreach (var m in vg.OrderByDescending(x => x.VerifiedOnHardware).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
                    {
                        var e = new Entry { M = m, Row = ModelRow(m), Hay = Haystack(m) };
                        brand.Items.Add(e);
                        sp.Children.Add(e.Row);
                    }
                    kind.Brands.Add(brand);
                }
                kind.Card = K.Card(sp);
                kinds.Add(kind);
                Body.Children.Insert(at++, kind.Card);
            }

            Body.Children.Add(AddingCard());
            Apply();
        }

        /// <summary>Kind title with its glyph tile on the left and the counts underneath.</summary>
        static FrameworkElement KindHeader(DeviceKind k, out TextBlock desc)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, K.S3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var tile = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center };
            tile.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            var gl = K.Glyph(KindGlyph(k), 17, "Accent"); gl.HorizontalAlignment = HorizontalAlignment.Center;
            tile.Child = gl;
            g.Children.Add(tile);
            var sp = new StackPanel { Margin = new Thickness(K.S3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(K.T(KindTitle(k), K.FsCard, "Text", FontWeights.SemiBold));
            desc = K.T("", K.FsSmall, "TextDim"); desc.Margin = new Thickness(0, 2, 0, 0);
            sp.Children.Add(desc);
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            return g;
        }

        Border AddingCard()
        {
            var add = new StackPanel();
            add.Children.Add(K.CardHeader("Adding a device", "Most new devices are another model of a family Perifericious already speaks.", null));
            add.Children.Add(Step(1, "Describe the model in a small JSON file (a model pack)."));
            add.Children.Add(Step(2, "Put it in your devices folder, or a \"devices\" folder next to Perifericious.exe, and restart."));
            add.Children.Add(Step(3, "It appears here as Untested. Perifericious asks before it uses it."));
            var note = K.T("A whole new protocol is one driver file. How a model becomes Verified is in the guide.", K.FsSmall, "TextFaint");
            note.Margin = new Thickness(0, K.S2, 0, 0);
            add.Children.Add(note);
            var btns = K.Wrap(); btns.Margin = new Thickness(0, K.S4, 0, 0);
            var open = K.IconBtn(G.Folder, "Open my devices folder", null, (o, e) => OpenDevicesFolder());
            open.ToolTip = AppPaths.DevicesDir; open.Margin = new Thickness(0, 0, K.S2, 0);
            btns.Children.Add(open);
            var guide = K.IconBtn(GlyphBook, "Read the guide", "GhostBtn", (o, e) => K.OpenUrl(AddingDevicesUrl));
            guide.ToolTip = "How to add a device (opens in your browser)";
            btns.Children.Add(guide);
            add.Children.Add(btns);
            return K.Card(add);
        }

        static FrameworkElement Step(int n, string text)
        {
            var g = new Grid { Margin = new Thickness(0, K.S1, 0, K.S1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var num = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top };
            num.SetResourceReference(Border.BackgroundProperty, "NeutralSoft");   // like the EQ setup's to-do steps (gradient = state)
            var nt = K.T(n.ToString(CultureInfo.InvariantCulture), K.FsSmall, "TextDim", FontWeights.Bold);
            nt.HorizontalAlignment = HorizontalAlignment.Center; nt.VerticalAlignment = VerticalAlignment.Center;
            num.Child = nt;
            g.Children.Add(num);
            var t = K.T(text, K.FsBody, "TextDim"); t.Margin = new Thickness(K.S3, 2, 0, 0);
            Grid.SetColumn(t, 1); g.Children.Add(t);
            return g;
        }

        // ------------------------------------------------------------------ filtering

        void Apply()
        {
            if (!built) return;
            string q = (search.Text ?? "").Trim().ToLowerInvariant();
            string[] words = q.Length == 0 ? new string[0] : q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            int mode = chipVerified.IsChecked == true ? 1 : chipUntested.IsChecked == true ? 2 : 0;
            bool filtered = words.Length > 0 || mode != 0;
            int shown = 0;
            foreach (var k in kinds)
            {
                int inKind = 0;
                bool firstBrand = true;
                foreach (var b in k.Brands)
                {
                    int inBrand = 0;
                    foreach (var e in b.Items)
                    {
                        bool ok = (mode == 0 || (mode == 1) == e.M.VerifiedOnHardware) && words.All(w => e.Hay.Contains(w));
                        e.Row.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
                        if (ok) inBrand++;
                    }
                    b.Caption.Visibility = inBrand > 0 ? Visibility.Visible : Visibility.Collapsed;
                    b.Caption.Margin = new Thickness(0, firstBrand ? K.S1 : K.S4, 0, K.S1);
                    if (inBrand > 0) firstBrand = false;
                    inKind += inBrand;
                }
                k.Card.Visibility = inKind > 0 ? Visibility.Visible : Visibility.Collapsed;
                k.Desc.Text = filtered ? inKind + " of " + Plural(k.Total, "model")
                                       : Plural(k.Total, "model") + K.Dot + (k.Verified == 0 ? "none verified yet" : k.Verified + " verified");
                shown += inKind;
            }
            emptyCard.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (shown == 0)
                emptyTitle.Text = words.Length > 0 ? "No " + (mode == 1 ? "verified " : mode == 2 ? "untested " : "") + "models match \"" + search.Text.Trim() + "\""
                                                   : "No " + (mode == 1 ? "verified" : "untested") + " models yet";
        }

        static string Haystack(SupportedModel m)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(m.Vendor).Append(' ').Append(m.Name).Append(' ').Append(K.DisplayName(m.Name)).Append(' ').Append(m.Capabilities)
              .Append(' ').Append(K.KindWord(m.Kind)).Append(' ').Append(m.Driver).Append(' ').Append(m.Module)
              .Append(m.VerifiedOnHardware ? " verified" : " untested");
            if (m.Vid != 0 && m.Pids != null) foreach (var p in m.Pids) sb.Append(' ').Append(UsbIds.Format(m.Vid, p)).Append(' ').Append(p.ToString("x4"));
            return sb.ToString().ToLowerInvariant();
        }

        /// <summary>Creates %APPDATA%\Perifericious\devices if needed and shows it in Explorer (nothing else is started).</summary>
        void OpenDevicesFolder()
        {
            try
            {
                string dir = AppPaths.DevicesDir;
                System.IO.Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = false });
            }
            catch (Exception ex) { ShowError("Could not open the devices folder: " + ex.Message); }
        }

        /// <summary>"1 model", "2 models".</summary>
        internal static string Plural(int n, string word) { return n.ToString(CultureInfo.InvariantCulture) + " " + word + (n == 1 ? "" : "s"); }

        static readonly System.Text.RegularExpressions.Regex FeatureIds = new System.Text.RegularExpressions.Regex(@"0x[0-9A-Fa-f]{4}\s*,?\s*");
        static readonly System.Text.RegularExpressions.Regex Parens = new System.Text.RegularExpressions.Regex(@"\(([^()]*)\)");

        /// <summary>Capability text for people: protocol feature ids ("0x2202") stay in the tooltip, "host EQ" is the
        /// Equalizer link, and "(3 zones)" never breaks inside its parentheses.</summary>
        internal static string FriendlyCaps(string caps)
        {
            if (string.IsNullOrEmpty(caps)) return caps;
            string s = caps.Replace("host EQ", "Equalizer link");
            s = Parens.Replace(s, mm =>
            {
                var inner = FeatureIds.Replace(mm.Groups[1].Value, "").Trim().TrimEnd(',').Trim();
                return inner.Length == 0 ? "" : "(" + inner.Replace(' ', '\u00A0') + ")";
            });
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+([,;])", "$1");
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ").Trim();
            return K.Cap(s);
        }

        /// <summary>Model names in the list follow the app-wide display style ("VOID WIRELESS" -> "Void Wireless").</summary>
        internal static string DisplayName(string name) { return K.DisplayName(name); }

        static FrameworkElement ModelRow(SupportedModel m)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var n = K.T(K.DisplayName(m.Name), K.FsBody, "Text", FontWeights.SemiBold); n.TextWrapping = TextWrapping.Wrap;
            sp.Children.Add(n);
            if (!string.IsNullOrEmpty(m.Capabilities))
            {
                var cap = K.T(FriendlyCaps(m.Capabilities), K.FsSmall, "TextDim"); cap.Margin = new Thickness(0, 2, 0, 0);
                sp.Children.Add(cap);
            }
            if (m.FromLocalFile)
            {
                var lf = K.T("From your devices folder", K.FsSmall, "TextFaint"); lf.Margin = new Thickness(0, 2, 0, 0);
                sp.Children.Add(lf);
            }
            g.Children.Add(sp);
            Border status;
            if (m.VerifiedOnHardware)
            {
                status = K.Pill(G.Check, "Verified", "Good", "GoodSoft");
                status.ToolTip = VerifiedTip;
            }
            else
            {
                // quiet text, no fill: 135 grey pills would drown out the few Verified ones
                var ut = K.T("Untested", K.FsSmall, "TextFaint"); ut.TextWrapping = TextWrapping.NoWrap;
                status = new Border { Child = ut, Padding = new Thickness(0, 0, K.S3, 0) };   // text ends where "Verified" does
                status.ToolTip = m.FromLocalFile ? "From a local device file" + (string.IsNullOrEmpty(m.PackFile) ? "" : ": " + m.PackFile)
                                                 : "Built from open-source protocol notes; tell us if something is off";
            }
            status.VerticalAlignment = VerticalAlignment.Center; status.Margin = new Thickness(K.S3, 0, 0, 0);
            Grid.SetColumn(status, 1); g.Children.Add(status);

            var row = K.ListRow(g);
            row.Margin = new Thickness(-K.S3, 0, -K.S3, 0);
            var tip = new List<string>();
            if (n.Text != m.Name) tip.Add(m.Name);
            if (m.Vid != 0 && m.Pids != null && m.Pids.Length > 0) tip.Add("USB " + string.Join(", ", m.Pids.Select(p => UsbIds.Format(m.Vid, p))));
            if (!string.IsNullOrEmpty(m.Capabilities) && FriendlyCaps(m.Capabilities) != m.Capabilities) tip.Add(m.Capabilities);
            if (!string.IsNullOrEmpty(m.Source)) tip.Add("Source: " + m.Source);
            if (!string.IsNullOrEmpty(m.Notes)) tip.Add(m.Notes);
            if (tip.Count > 0) sp.ToolTip = string.Join("\n", tip);
            return row;
        }

        // ------------------------------------------------------------------ empty / loading content

        static FrameworkElement Empty(string glyph, string title, string text)
        {
            TextBlock t, d;
            return EmptyWithTitle(glyph, title, text, out t, out d);
        }

        /// <summary>UiPage.EmptyState, keeping hold of the title and text so they can change later.</summary>
        static FrameworkElement EmptyWithTitle(string glyph, string title, string text, out TextBlock titleText, out TextBlock bodyText)
        {
            var g = (Grid)UiPage.EmptyState(glyph, title, text);
            var sp = (StackPanel)g.Children[1];
            titleText = (TextBlock)sp.Children[0];
            bodyText = sp.Children.Count > 1 ? (TextBlock)sp.Children[1] : null;
            return g;
        }
    }
}

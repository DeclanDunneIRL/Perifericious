// UiSupportedPage.cs - "Supported devices": the catalog of every driver + model pack, grouped by kind and vendor, with the
// verified/untested status, the device files that were ignored (and why), and how to add a device. Opened from the footer
// link next to the version. The catalog is gathered off the UI thread the first time the page is shown. C# 5, ASCII only.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace OpenPeriph
{
    sealed class SupportedFeature : UiFeature
    {
        public override string Id { get { return "supported"; } }
        public override NavGroup Group { get { return NavGroup.System; } }
        public override string Title { get { return "Supported devices"; } }
        public override string Glyph { get { return G.Library; } }
        public override int Order { get { return 20; } }
        public override string[] Aliases { get { return new[] { "supported devices", "devices", "catalog" }; } }
        public override string Tip { get { return "Every device OpenPeriph knows, and any device files it ignored"; } }
        public override UiPage CreatePage(FeatureContext c) { return new UiSupportedPage(); }
    }

    sealed class UiSupportedPage : UiPage
    {
        bool built, building;

        sealed class Catalog
        {
            public List<SupportedModel> Models;
            public int Drivers;
            public List<Tuple<string, string>> Ignored;   // text shown, tooltip (full path)
        }

        public UiSupportedPage() : base("Supported devices", G.Library)
        {
            TitleText.Text = "Supported devices";
            SubText.Text = "Gathering the catalog...";
            ChipRow.Visibility = Visibility.Collapsed;
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return building; } }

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
                if (t.IsFaulted) { SubText.Text = "The catalog could not be read: " + K.Friendly(t.Exception); return; }
                Build(t.Result);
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

        void Build(Catalog c)
        {
            int verified = c.Models.Count(m => m.VerifiedOnHardware);
            // the pills on the right carry verified / untested; the subtitle just counts
            SubText.Text = Plural(c.Models.Count, "model") + " from " + Plural(c.Drivers, "driver");
            HeaderRight.Children.Clear();
            var good = K.Pill(G.Check, verified + " verified", "Good", "GoodSoft"); good.Margin = new Thickness(0, 0, K.S2, 0);
            good.ToolTip = "Tested on real hardware with a record / write / read back / restore check";
            HeaderRight.Children.Add(good);
            var un = K.Pill(null, (c.Models.Count - verified) + " untested", "TextDim", "NeutralSoft");
            un.ToolTip = "Built from open-source protocol notes and checked with dry-run frame tests";
            HeaderRight.Children.Add(un);

            var missing = K.T("Missing a device? Most are one small JSON file away: see \"Adding a device\" at the end of this page.", K.FsSmall, "TextDim");
            missing.Margin = new Thickness(0, 0, 0, K.S4);
            Body.Children.Add(missing);

            // ignored device files first: if something was skipped, that is what the user came here for
            if (c.Ignored.Count > 0)
            {
                var sp = new StackPanel();
                sp.Children.Add(K.CardHeader(c.Ignored.Count == 1 ? "1 device file ignored" : c.Ignored.Count + " device files ignored",
                    "These files were skipped, so nothing in them is used. Fix the reason and restart OpenPeriph.", null));
                foreach (var s in c.Ignored)
                {
                    var t = K.T(s.Item1, K.FsSmall, "TextDim"); t.Margin = new Thickness(0, 2, 0, 2);
                    t.ToolTip = s.Item2;
                    sp.Children.Add(t);
                }
                var card = K.Card(sp);
                card.SetResourceReference(Border.BorderBrushProperty, "Warn");
                Body.Children.Add(card);
            }

            foreach (var kg in c.Models.GroupBy(m => m.Kind).OrderBy(g => (int)g.Key))
            {
                var sp = new StackPanel();
                sp.Children.Add(K.CardHeader(KindTitle(kg.Key), Plural(kg.Count(), "model") + K.Dot + kg.Count(m => m.VerifiedOnHardware) + " verified", null));
                bool firstVendor = true;
                foreach (var vg in kg.GroupBy(m => m.Vendor ?? "").OrderByDescending(g => g.Any(m => m.VerifiedOnHardware)).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
                {
                    var vh = K.Caption(string.Equals(vg.Key, "Any", StringComparison.OrdinalIgnoreCase) ? "Any brand" : vg.Key);
                    vh.Margin = new Thickness(0, firstVendor ? 0 : K.S4, 0, K.S1);
                    sp.Children.Add(vh);
                    firstVendor = false;
                    foreach (var m in vg.OrderByDescending(x => x.VerifiedOnHardware).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
                        sp.Children.Add(ModelRow(m));
                }
                Body.Children.Add(K.Card(sp));
            }

            var add = new StackPanel();
            add.Children.Add(K.CardHeader("Adding a device", null, null));
            var a = K.T("Most new devices are another model of a family OpenPeriph already speaks: describe it in a small JSON model pack " +
                        "and put it in your devices folder (%APPDATA%\\OpenPeriph\\devices) or a 'devices' folder next to OpenPeriph.exe, then restart. " +
                        "Models from such files are always marked Untested, and OpenPeriph asks before it talks to a device that uses one. " +
                        "A new protocol is one driver file. The format, the required tests and how a model becomes Verified are in " +
                        "docs/ADDING-DEVICES.md of the OpenPeriph source.", K.FsSmall, "TextDim");
            add.Children.Add(a);
            var open = K.IconBtn(G.Open, "Open my devices folder", null, (o, e) => OpenDevicesFolder());
            open.HorizontalAlignment = HorizontalAlignment.Left; open.Margin = new Thickness(0, K.S4, 0, 0);
            open.ToolTip = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenPeriph", "devices");
            add.Children.Add(open);
            Body.Children.Add(K.Card(add));
        }

        /// <summary>Creates %APPDATA%\OpenPeriph\devices if needed and shows it in Explorer (nothing else is started).</summary>
        void OpenDevicesFolder()
        {
            try
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenPeriph", "devices");
                System.IO.Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = false });
            }
            catch (Exception ex) { ShowError("Could not open the devices folder: " + ex.Message); }
        }

        /// <summary>"1 model", "2 models".</summary>
        internal static string Plural(int n, string word) { return n.ToString(CultureInfo.InvariantCulture) + " " + word + (n == 1 ? "" : "s"); }

        static readonly System.Text.RegularExpressions.Regex FeatureIds = new System.Text.RegularExpressions.Regex(@"0x[0-9A-Fa-f]{4}\s*,?\s*");
        static readonly System.Text.RegularExpressions.Regex Parens = new System.Text.RegularExpressions.Regex(@"\(([^()]*)\)");
        static readonly System.Text.RegularExpressions.Regex AllCapsWord = new System.Text.RegularExpressions.Regex(@"\b[A-Z]{4,}\b");
        static readonly HashSet<string> Acronyms = new HashSet<string>(StringComparer.Ordinal) { "LIGHTSPEED", "HID", "USB", "RGB", "ANC", "DPI", "LED", "OLED" };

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
            return System.Text.RegularExpressions.Regex.Replace(s, @"\s{2,}", " ").Trim();
        }

        /// <summary>One capitalisation style for model names in the list: all-caps words of 4+ letters become title case
        /// ("VOID WIRELESS" -> "Void Wireless"); short codes and known acronyms (HS80, MAX, LIGHTSPEED) stay.</summary>
        internal static string DisplayName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            return AllCapsWord.Replace(name, mm => Acronyms.Contains(mm.Value) ? mm.Value : mm.Value[0] + mm.Value.Substring(1).ToLowerInvariant());
        }

        static FrameworkElement ModelRow(SupportedModel m)
        {
            var g = new Grid { Margin = new Thickness(0, K.S1, 0, K.S1) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(144) });
            var sp = new StackPanel();
            var n = K.T(DisplayName(m.Name), K.FsBody, "Text"); n.TextWrapping = TextWrapping.Wrap;
            if (n.Text != m.Name) n.ToolTip = m.Name;
            sp.Children.Add(n);
            if (!string.IsNullOrEmpty(m.Capabilities))
            {
                var cap = K.T(FriendlyCaps(m.Capabilities), K.FsSmall, "TextFaint"); cap.Margin = new Thickness(0, 1, K.S3, 0);
                if (cap.Text != m.Capabilities) cap.ToolTip = m.Capabilities;
                sp.Children.Add(cap);
            }
            g.Children.Add(sp);
            FrameworkElement status;
            if (m.VerifiedOnHardware)
            {
                var s = new StackPanel { Orientation = Orientation.Horizontal };
                var gl = K.Glyph(G.Check, 12, "Good"); gl.Margin = new Thickness(0, 0, K.S1, 0);
                s.Children.Add(gl);
                s.Children.Add(K.T("Verified", K.FsSmall, "Good", FontWeights.SemiBold));
                s.ToolTip = "Tested on real hardware with a record / write / read back / restore check";
                status = s;
            }
            else
            {
                var t = K.T(m.FromLocalFile ? "Untested (local file)" : "Untested", K.FsSmall, "TextFaint");
                t.ToolTip = m.FromLocalFile ? "From a local device file" + (string.IsNullOrEmpty(m.PackFile) ? "" : ": " + m.PackFile)
                                            : "Built from open-source protocol notes; tell us if something is off";
                status = t;
            }
            status.VerticalAlignment = VerticalAlignment.Top; status.Margin = new Thickness(0, 1, 0, 0);
            Grid.SetColumn(status, 1); g.Children.Add(status);
            var tip = new List<string>();
            if (m.Vid != 0 && m.Pids != null && m.Pids.Length > 0) tip.Add("USB " + string.Join(", ", m.Pids.Select(p => UsbIds.Format(m.Vid, p))));
            if (!string.IsNullOrEmpty(m.Source)) tip.Add("Source: " + m.Source);
            if (!string.IsNullOrEmpty(m.Notes)) tip.Add(m.Notes);
            if (tip.Count > 0) sp.ToolTip = string.Join("\n", tip);
            return g;
        }
    }
}

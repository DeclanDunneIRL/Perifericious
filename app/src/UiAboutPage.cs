// UiAboutPage.cs - who we are (wordmark, version, licence, source), what runs when, where settings live, shortcuts,
// credits. Links open in the browser only when clicked. C# 5, ASCII only.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Perifericious
{
    sealed class AboutFeature : UiFeature
    {
        public override string Id { get { return "about"; } }
        public override NavGroup Group { get { return NavGroup.System; } }
        public override string Title { get { return "About"; } }
        public override string Glyph { get { return G.About; } }
        public override int Order { get { return 30; } }
        public override UiPage CreatePage(FeatureContext c) { return new UiAboutPage(); }
    }

    sealed class UiAboutPage : UiPage
    {
        internal const string RepoUrl = "https://github.com/DeclanDunneIRL/Perifericious";
        const string ChangelogUrl = RepoUrl + "/blob/main/CHANGELOG.md";
        const string LicenseUrl = RepoUrl + "/blob/main/LICENSE";
        // Segoe Fluent glyphs this page needs that G does not have
        const string GlyphAccount = "\uE77B", GlyphLock = "\uE72E", GlyphPower = "\uE7E8", GlyphCode = "\uE943", GlyphNotes = "\uE70B", GlyphLicense = "\uE8A5";

        public UiAboutPage() : base("About", G.About)
        {
            TitleText.Text = "About";
            SubText.Text = "What Perifericious does on your PC, where it keeps your files, and the projects it builds on.";
            ChipRow.Visibility = Visibility.Collapsed;

            Body.Children.Add(Hero());
            Body.Children.Add(RunsCard());
            Body.Children.Add(FilesCard());
            Body.Children.Add(ShortcutsCard());
            Body.Children.Add(CreditsCard());

            var foot = K.T("Perifericious is an independent project, not affiliated with any vendor. Product names belong to their owners " +
                           "and are only used to say which devices work.", K.FsSmall, "TextFaint");
            foot.Margin = new Thickness(0, K.S2, 0, 0);
            Body.Children.Add(foot);
        }

        // ------------------------------------------------------------------ hero: mark + gradient wordmark, version, links

        FrameworkElement Hero()
        {
            var sp = new StackPanel();

            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition());
            var mark = K.Mark(64); mark.VerticalAlignment = VerticalAlignment.Center;
            top.Children.Add(mark);
            var name = new StackPanel { Margin = new Thickness(K.S4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            // the wordmark only ever shrinks to fit (compact window), never grows past its design size
            var word = new Viewbox { Stretch = System.Windows.Media.Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
                                     Child = K.Wordmark("PERIFERICIOUS", 36, 3, FontWeights.Black) };
            name.Children.Add(word);
            var tag = K.T("Open, lightweight control for your headset, keyboard and mouse.", K.FsBody, "TextDim");
            tag.Margin = new Thickness(0, K.S1, 0, 0);
            name.Children.Add(tag);
            Grid.SetColumn(name, 1); top.Children.Add(name);
            sp.Children.Add(top);

            var tags = K.Wrap(); tags.Margin = new Thickness(0, K.S4, 0, 0);
            tags.Children.Add(Spaced(K.Tag("Version " + UiMainWindow.Version, "Accent", "AccentSoft", null)));
            tags.Children.Add(Spaced(K.Tag("GPL-3.0", "TextDim", "NeutralSoft", "Free software under the GNU General Public License v3")));
            bool copied = false;
            try { copied = System.IO.File.Exists(System.IO.Path.Combine(AppPaths.SettingsDir, AppPaths.MigratedMarker)); } catch { }
            tags.Children.Add(Spaced(K.Tag("Formerly OpenPeriph", "TextDim", "NeutralSoft",
                copied ? "Your OpenPeriph settings were copied over the first time Perifericious started"
                       : "This app was called OpenPeriph up to version 0.2")));
            sp.Children.Add(tags);

            // three promises, one small tile each
            var promises = new UniformGrid { Columns = 3, Margin = new Thickness(-K.S1, K.S4, -K.S1, 0) };
            promises.Children.Add(Promise(GlyphAccount, "No account", "Nothing to sign in to"));
            promises.Children.Add(Promise(GlyphLock, "No telemetry", "Nothing about you is sent"));
            promises.Children.Add(Promise(GlyphPower, "Nothing left on", "Closing it ends it"));
            sp.Children.Add(promises);
            // three across while they fit; stacked in a narrow window so the short lines never break word by word
            sp.SizeChanged += (o, e) => { int cols = e.NewSize.Width < 560 ? 1 : 3; if (promises.Columns != cols) promises.Columns = cols; };

            var links = K.Wrap(); links.Margin = new Thickness(0, K.S4, 0, 0);
            var src = K.IconBtn(GlyphCode, "Source code", null, (o, e) => K.OpenUrl(RepoUrl));
            src.ToolTip = "Opens " + RepoUrl.Replace("https://", "") + " in your browser";
            links.Children.Add(Spaced(src));
            var notes = K.IconBtn(GlyphNotes, "What's new", "GhostBtn", (o, e) => K.OpenUrl(ChangelogUrl));
            notes.ToolTip = "Release notes, in your browser";
            links.Children.Add(Spaced(notes));
            var lic = K.IconBtn(GlyphLicense, "License", "GhostBtn", (o, e) => K.OpenUrl(LicenseUrl));
            lic.ToolTip = "The GNU GPL v3, in your browser";
            links.Children.Add(Spaced(lic));
            sp.Children.Add(links);

            return K.Card(sp);
        }

        static FrameworkElement Spaced(FrameworkElement e)
        {
            e.Margin = new Thickness(0, 0, K.S2, K.S1);
            return e;
        }

        static FrameworkElement Promise(string glyph, string title, string text)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(K.RSmall), VerticalAlignment = VerticalAlignment.Top };
            icon.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            var gl = K.Glyph(glyph, 15, "Accent"); gl.HorizontalAlignment = HorizontalAlignment.Center;
            icon.Child = gl;
            g.Children.Add(icon);
            var sp = new StackPanel { Margin = new Thickness(K.S3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(K.T(title, K.FsBody, "Text", FontWeights.SemiBold));
            var d = K.T(text, K.FsSmall, "TextDim"); d.Margin = new Thickness(0, 1, 0, 0);
            sp.Children.Add(d);
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            var tile = new Border { Child = g, Padding = new Thickness(K.S3), Margin = new Thickness(K.S1), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
            tile.SetResourceReference(Border.BackgroundProperty, "Control");
            tile.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            return tile;
        }

        // ------------------------------------------------------------------ cards

        Border RunsCard()
        {
            var a = new StackPanel();
            a.Children.Add(K.CardHeader("What runs, and when", "A replacement for vendor apps such as iCUE, G HUB and Lenovo Vantage, without the background baggage.", null));
            a.Children.Add(K.Row("While it is open", null, Text("Reads your devices. The Mixer reads sound levels only while its page is on screen. " +
                                                                 PcAudioCard.BoostName + ", when you switch it on, plays your mic into the headset.")));
            a.Children.Add(K.Row("When you close it", null, Text("Everything stops, " + PcAudioCard.BoostName + " too. No tray icon, no service, no start-up entry.")));
            a.Children.Add(K.Row("Still on after closing", null, Text(PcAudioCard.ListenName + " (part of Windows) and Equalizer APO (separate free software) keep working " +
                                                                 "until you turn them off on the Headset and Equalizer pages.")));
            a.Children.Add(K.Row("Internet", null, Text("Only the Updates page goes online, when you open it, to read the vendors' public update feeds. Links and downloads open in your browser.")));
            return K.Card(a);
        }

        Border FilesCard()
        {
            string dir = AppPaths.SettingsDir;
            var open = K.IconBtn(G.Folder, "Open folder", null, (o, e) => OpenFolder(dir));
            open.ToolTip = dir;
            var s = new StackPanel();
            s.Children.Add(K.CardHeader("Your files", "Remembered pages and colors, your EQ presets and your own device files.", open));
            // the path on its own line, never wrapped mid-path (full path on hover)
            var path = K.T(dir, K.FsBody, "TextDim");
            path.TextWrapping = TextWrapping.NoWrap; path.TextTrimming = TextTrimming.CharacterEllipsis; path.ToolTip = dir;
            path.Margin = new Thickness(0, 6, 0, 0);
            s.Children.Add(K.Row("Settings folder", null, path));
            return K.Card(s);
        }

        Border ShortcutsCard()
        {
            var s = new StackPanel();
            Grid.SetIsSharedSizeScope(s, true);   // one key column for every row
            s.Children.Add(K.CardHeader("Keyboard shortcuts", null, null));
            s.Children.Add(KeyRow(new[] { "Ctrl", "1" }, "to", new[] { "9" }, "Open the pages in the list on the left, top to bottom"));
            s.Children.Add(KeyRow(new[] { "F5" }, null, null, "Read every device again"));
            s.Children.Add(KeyRow(new[] { "Tab" }, "and", new[] { "Arrows" }, "Move between controls; every control can be reached"));
            return K.Card(s);
        }

        /// <summary>[Ctrl]+[1] to [Ctrl]+[9] in the label column, what it does on the right.</summary>
        static Grid KeyRow(string[] a, string join, string[] b, string what)
        {
            var g = new Grid { Margin = new Thickness(0, K.S1, 0, K.S1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "keys" });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var keys = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, K.S3, 0) };
            AddCombo(keys, a);
            if (join != null && b != null)
            {
                var j = K.T(join, K.FsSmall, "TextFaint"); j.VerticalAlignment = VerticalAlignment.Center; j.Margin = new Thickness(K.S1, 0, K.S2, 0);
                keys.Children.Add(j);
                AddCombo(keys, b);
            }
            g.Children.Add(keys);
            var t = K.T(what, K.FsBody, "TextDim"); t.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(t, 1); g.Children.Add(t);
            return g;
        }

        static void AddCombo(Panel p, string[] keys)
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (i > 0)
                {
                    var plus = K.T("+", K.FsSmall, "TextFaint"); plus.VerticalAlignment = VerticalAlignment.Center; plus.Margin = new Thickness(K.S1, 0, K.S1, 0);
                    p.Children.Add(plus);
                }
                p.Children.Add(KeyCap(keys[i]));
            }
        }

        static Border KeyCap(string key)
        {
            var t = K.T(key, K.FsSmall, "Text", FontWeights.SemiBold); t.TextWrapping = TextWrapping.NoWrap;
            var b = new Border { Child = t, MinWidth = 28, Padding = new Thickness(K.S2, 3, K.S2, 4), CornerRadius = new CornerRadius(6),
                                 BorderThickness = new Thickness(1, 1, 1, 2), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, 2) };
            t.HorizontalAlignment = HorizontalAlignment.Center;
            b.SetResourceReference(Border.BackgroundProperty, "Control");
            b.SetResourceReference(Border.BorderBrushProperty, "StrokeStrong");
            return b;
        }

        Border CreditsCard()
        {
            var c = new StackPanel();
            c.Children.Add(K.CardHeader("Credits", "Device facts come from these open-source projects. Each model names its source on the Supported devices page.", null));
            c.Children.Add(K.Caption("Devices"));
            Credit(c, "HeadsetControl", "SteelSeries, Logitech, HyperX, ROCCAT and Corsair headsets", "GPL-3.0", "https://github.com/Sapd/HeadsetControl");
            Credit(c, "OpenLinkHub", "Corsair headsets and wireless dongles", "GPL-3.0", "https://github.com/jurkovic-nikola/OpenLinkHub");
            Credit(c, "ckb-next", "Corsair headset notes", "GPL-2.0", "https://github.com/ckb-next/ckb-next");
            Credit(c, "Solaar", "Logitech receivers and devices", "GPL-2.0", "https://github.com/pwr-Solaar/Solaar");
            Credit(c, "libratbag", "Logitech mice: DPI, polling rate, profiles", "MIT", "https://github.com/libratbag/libratbag");
            Credit(c, "Lenovo Legion Toolkit", "Legion Spectrum and 4-zone keyboards", "GPL-3.0", "https://github.com/BartoszCichecki/LenovoLegionToolkit");
            Credit(c, "L5P-Keyboard-RGB", "Legion 4-zone keyboards", "GPL-3.0", "https://github.com/4JX/L5P-Keyboard-RGB");
            Credit(c, "OpenRGB", "Lenovo keyboard USB IDs", "GPL-2.0", "https://gitlab.com/CalcProgrammer1/OpenRGB");
            var audio = K.Caption("Audio"); audio.Margin = new Thickness(0, K.S4, 0, 0);
            c.Children.Add(audio);
            Credit(c, "Equalizer APO", "The system-wide EQ the Equalizer page writes settings for (not included)", "GPL-2.0", "https://sourceforge.net/projects/equalizerapo/");
            Credit(c, "EarTrumpet", "How to switch the default sound device", "MIT", "https://github.com/File-New-Project/EarTrumpet");
            Credit(c, "SoundSwitch", "How to switch the default sound device", "GPL-3.0", "https://github.com/Belphemur/SoundSwitch");
            return K.Card(c);
        }

        /// <summary>One credit: name + what it gave on the left, licence and an open-in-browser button on the right.</summary>
        static void Credit(Panel host, string name, string what, string license, string url)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(K.T(name, K.FsBody, "Text", FontWeights.SemiBold));
            var d = K.T(what, K.FsSmall, "TextDim"); d.Margin = new Thickness(0, 1, 0, 0);
            sp.Children.Add(d);
            g.Children.Add(sp);
            var lic = K.T(license, K.FsSmall, "TextFaint"); lic.TextWrapping = TextWrapping.NoWrap;
            lic.VerticalAlignment = VerticalAlignment.Center; lic.Margin = new Thickness(K.S3, 0, K.S2, 0);
            Grid.SetColumn(lic, 1); g.Children.Add(lic);
            var open = K.GlyphBtn(G.Open, "Open " + name + " in your browser", (o, e) => K.OpenUrl(url));
            open.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(open, 2); g.Children.Add(open);
            var row = K.ListRow(g);
            row.Padding = new Thickness(K.S3, K.S1 + 2, K.S1, K.S1 + 2);
            row.Margin = new Thickness(-K.S3, 0, -K.S2, 0);
            host.Children.Add(row);
        }

        static TextBlock Text(string s)
        {
            var t = K.T(s, K.FsBody, "TextDim");
            t.Margin = new Thickness(0, 6, 0, 0);
            return t;
        }

        void OpenFolder(string dir)
        {
            try
            {
                System.IO.Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = false });
            }
            catch (Exception ex) { ShowError("Could not open the folder: " + ex.Message); }
        }

        public override bool ShowsDot { get { return false; } }
    }
}

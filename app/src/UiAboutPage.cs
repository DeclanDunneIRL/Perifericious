// UiAboutPage.cs - version, licence, what runs when, where settings live, credits. C# 5, ASCII only.
using System;
using System.Windows;
using System.Windows.Controls;

namespace OpenPeriph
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
        public UiAboutPage() : base("About", G.About)
        {
            TitleText.Text = "About OpenPeriph";
            SubText.Text = "Version " + UiMainWindow.Version + K.Dot + "Free software under the GNU GPL v3";
            ChipRow.Visibility = Visibility.Collapsed;

            var a = new StackPanel();
            a.Children.Add(K.CardHeader("One small app for your headset, keyboard and mouse", "A replacement for vendor apps such as iCUE, G HUB and Lenovo Vantage. No account, no telemetry, no background service.", null));
            a.Children.Add(K.Row("While it is open", null, Text("Reads your devices. The Mixer reads levels only while its page is on screen.")));
            a.Children.Add(K.Row("When you close it", null, Text("Nothing keeps running - no tray icon, no service, no start-up entry.")));
            a.Children.Add(K.Row("Kept after closing", null, Text(PcAudioCard.ListenName + " (a Windows feature) and Equalizer APO (separate free software) keep running " +
                                                             "after you close OpenPeriph, until you switch them off on the headset and Equalizer pages.")));
            a.Children.Add(K.Row("Network", null, Text("Only the Updates page goes online, when you open it, to read the vendors' public update feeds. Download buttons open your browser.")));
            a.Children.Add(K.Row("Keyboard", null, Text("Ctrl+1 to Ctrl+9 open the pages in the list on the left. F5 reads every device again. Tab and the arrow keys reach every control.")));
            Body.Children.Add(K.Card(a));

            var s = new StackPanel();
            s.Children.Add(K.CardHeader("Your files", "Page and color memory, your EQ presets and your own device files.", null));
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenPeriph");
            var open = K.IconBtn(G.Folder, "Open settings folder", null, (o, e) => OpenFolder(dir));
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.ToolTip = dir;
            var fr = new StackPanel();
            // the path on its own line, never wrapped mid-path (full path on hover)
            var path = Text(dir);
            path.TextWrapping = TextWrapping.NoWrap; path.TextTrimming = TextTrimming.CharacterEllipsis; path.ToolTip = dir;
            fr.Children.Add(path);
            open.Margin = new Thickness(0, K.S3, 0, 0);
            fr.Children.Add(open);
            s.Children.Add(K.Row("Settings folder", null, fr));
            Body.Children.Add(K.Card(s));

            var c = new StackPanel();
            c.Children.Add(K.CardHeader("Credits", "Protocol facts come from these open-source projects; each model cites its source in Supported devices.", null));
            c.Children.Add(K.Row("Devices", null, Text("HeadsetControl, OpenLinkHub, ckb-next, Solaar, libratbag, Lenovo Legion Toolkit, OpenRGB, L5P-Keyboard-RGB")));
            c.Children.Add(K.Row("Audio", null, Text("Equalizer APO (the system EQ OpenPeriph writes settings for). EarTrumpet and SoundSwitch (default-device switching).")));
            Body.Children.Add(K.Card(c));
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

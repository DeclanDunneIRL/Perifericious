// UiBluetoothPage.cs - compact list of paired Bluetooth peripherals: connection state + battery, as Windows reports them.
// Only devices of the "bluetooth" family (real or demo) are listed here; they get no page of their own. Reads go through
// each device's registry worker (BtDevice re-reads the Windows property store; no radio traffic). C# 5, ASCII only.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;

namespace Perifericious
{
    sealed class UiBluetoothPage : UiPage
    {
        readonly DeviceRegistry reg;
        readonly TaskScheduler ui;
        readonly StackPanel list = new StackPanel();
        readonly Border card;
        readonly FrameworkElement empty;
        readonly TextBlock count;
        List<IDevice> devices = new List<IDevice>();
        readonly Dictionary<string, Row> rows = new Dictionary<string, Row>();
        int pending;
        DateTime lastRefresh = DateTime.MinValue;

        sealed class Row
        {
            public IDevice Device;
            public Border Root;
            public TextBlock Name, Sub, State;
            public Ellipse Dot;
            public ContentControl Battery;
            public bool Connected;
        }

        public UiBluetoothPage(DeviceRegistry reg) : base("Bluetooth", G.Bluetooth)
        {
            this.reg = reg;
            ui = TaskScheduler.FromCurrentSynchronizationContext();
            TitleText.Text = "Bluetooth";
            TitleTags.Children.Add(K.Tag("Read only", "TextDim", "NeutralSoft",
                "Perifericious only reads what Windows knows: it never connects, pairs or sends anything over Bluetooth."));
            SubText.Text = "Paired devices and their battery, as Windows reports them.";
            ChipRow.Visibility = Visibility.Collapsed;
            count = K.T("", K.FsSmall, "TextDim"); count.TextWrapping = TextWrapping.NoWrap;
            var panel = new StackPanel();
            panel.Children.Add(K.CardHeader("Paired devices", null, count));
            // rows hug the card edge with their own padding, so their text lines up with the card title
            list.Margin = new Thickness(-K.S3, -K.S1, -K.S3, 0);
            panel.Children.Add(list);
            empty = EmptyState(G.Bluetooth, "No paired devices yet",
                "Pair a headset, mouse or keyboard in Windows Settings, under Bluetooth & devices. It shows up here.");
            panel.Children.Add(empty);
            card = K.Card(panel);
            Body.Children.Add(card);
            Body.Children.Add(PairCard());
        }

        /// <summary>Quiet second card: where new devices come from (Windows pairs them; this page only reads).</summary>
        static Border PairCard()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tile = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(K.RSmall + 2), VerticalAlignment = VerticalAlignment.Center };
            tile.SetResourceReference(Border.BackgroundProperty, "NeutralSoft");
            var ic = K.Glyph(G.Add, 16, "TextDim"); ic.HorizontalAlignment = HorizontalAlignment.Center;
            tile.Child = ic;
            g.Children.Add(tile);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S3, 0, K.S3, 0) };
            sp.Children.Add(K.T("Pair something new", K.FsBody, "Text", FontWeights.SemiBold));
            var t = K.T("Pair it in Windows Settings. It shows up here, with its battery when Windows reports one.", K.FsSmall, "TextFaint");
            t.Margin = new Thickness(0, 2, 0, 0);
            sp.Children.Add(t);
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            var open = K.IconBtn(G.Settings, "Bluetooth settings", null, (o, e) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
            });
            open.ToolTip = "Opens Bluetooth & devices in Windows Settings";
            open.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(open, 2); g.Children.Add(open);
            return K.Card(g);
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return pending > 0; } }
        public int Count { get { return devices.Count; } }

        /// <summary>The devices to list (UI thread). Rows are kept for devices that stay.</summary>
        public void SetDevices(IList<IDevice> devs)
        {
            var keep = devs.OrderBy(d => d.Model != null ? d.Model.Name : d.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
            bool same = keep.Count == devices.Count && keep.Zip(devices, (a, b) => a == b).All(x => x);
            if (same) return;
            devices = keep;
            list.Children.Clear();
            var live = new HashSet<string>();
            for (int i = 0; i < keep.Count; i++)
            {
                var d = keep[i];
                Row r;
                if (!rows.TryGetValue(d.Key, out r) || r.Device != d) { r = MakeRow(d); rows[d.Key] = r; }
                live.Add(d.Key);
                list.Children.Add(r.Root);
            }
            foreach (var k in rows.Keys.ToList()) if (!live.Contains(k)) rows.Remove(k);
            empty.Visibility = keep.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateCount();
            Refresh();
        }

        void UpdateCount()
        {
            int n = devices.Count, on = rows.Values.Count(r => r.Connected);
            count.Text = n == 0 ? "" : on + " of " + n + " connected";
        }

        Row MakeRow(IDevice d)
        {
            var r = new Row { Device = d };
            var g = new Grid { MinHeight = 40 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 96 });
            // icon tile: tinted, rounded (no gradient on list icons)
            var tile = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(K.RSmall + 2), VerticalAlignment = VerticalAlignment.Center };
            tile.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            var ic = K.Glyph(G.ForKind(d.Kind), 16, "Accent"); ic.HorizontalAlignment = HorizontalAlignment.Center;
            tile.Child = ic;
            g.Children.Add(tile);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S3, 0, K.S3, 0) };
            r.Name = K.T(d.Model != null ? K.DisplayName(d.Model.Name) : "Bluetooth device", K.FsBody, "Text", FontWeights.SemiBold);
            r.Name.TextWrapping = TextWrapping.NoWrap; r.Name.TextTrimming = TextTrimming.CharacterEllipsis;
            r.Name.ToolTip = d.Model != null ? d.Model.Name : null;
            r.Sub = K.T(K.Dot + Kind(d), K.FsSmall, "TextFaint"); r.Sub.TextWrapping = TextWrapping.NoWrap; r.Sub.TextTrimming = TextTrimming.CharacterEllipsis;
            if (d.IsDemo)
            {
                // the tag hugs the name; a long name trims before the tag is pushed out (left-aligned grid: * acts as Auto)
                var nameRow = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
                nameRow.ColumnDefinitions.Add(new ColumnDefinition());
                nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var tag = K.Tag("Demo", "Accent", "AccentSoft", "A pretend device for trying Perifericious (--demo).");
                tag.Margin = new Thickness(K.S2, 0, 0, 0);
                Grid.SetColumn(tag, 1);
                nameRow.Children.Add(r.Name); nameRow.Children.Add(tag);
                sp.Children.Add(nameRow);
            }
            else sp.Children.Add(r.Name);
            // second line: status dot + state, then the kind ("Connected  .  Headset")
            var st = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
            r.Dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 6, 0) };
            r.State = K.T("", K.FsSmall, "TextDim"); r.State.VerticalAlignment = VerticalAlignment.Center; r.State.TextWrapping = TextWrapping.NoWrap;
            r.Sub.VerticalAlignment = VerticalAlignment.Center;
            st.Children.Add(r.Dot); st.Children.Add(r.State); st.Children.Add(r.Sub);
            sp.Children.Add(st);
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            r.Battery = new ContentControl { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            Grid.SetColumn(r.Battery, 2); g.Children.Add(r.Battery);
            r.Root = K.ListRow(g);
            ShowState(r, null);
            return r;
        }

        static string Kind(IDevice d)
        {
            string k = d.Model != null && !string.IsNullOrEmpty(d.Model.Notes) ? d.Model.Notes : d.Kind == DeviceKind.Other ? "Other" : d.Kind.ToString();
            return k;
        }

        void ShowState(Row r, BatteryReading b)
        {
            string st = r.Device.IsDemo ? "Connected" : r.Device.StateText ?? "Paired";
            bool on = st == "Connected";
            r.Connected = on;
            r.State.Text = st;
            r.Dot.SetResourceReference(Shape.FillProperty, on ? "Good" : "Neutral");
            UpdateCount();
            if (b == null) { r.Battery.Content = null; return; }
            if (b.Percent.Known) r.Battery.Content = BatteryBar(b.Percent.Value, b.Charging.Known && b.Charging.Value);
            else
            {
                var t = K.T(on ? "No battery info" : "", K.FsSmall, "TextFaint"); t.HorizontalAlignment = HorizontalAlignment.Right; t.TextWrapping = TextWrapping.NoWrap;
                t.ToolTip = "No battery level: " + b.Percent.Why;
                r.Battery.Content = t;
            }
        }

        /// <summary>Small battery gauge: a 44 px bar (gradient, Warn at 30 % and below, Bad at 15 % and below) + the percent.</summary>
        static FrameworkElement BatteryBar(double pct, bool charging)
        {
            double p = Math.Max(0, Math.Min(100, pct));
            string text = Math.Round(p).ToString("0") + "%";
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Battery " + text + (charging ? ", charging" : "") };
            System.Windows.Automation.AutomationProperties.SetName(sp, "Battery " + text + (charging ? ", charging" : ""));
            if (charging) { var bolt = K.Glyph("\uE945", 11, "Good"); bolt.Margin = new Thickness(0, 1, K.S1, 0); sp.Children.Add(bolt); }
            var track = new Grid { Width = 44, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, K.S2, 0) };
            var bg = new Border { CornerRadius = new CornerRadius(3) };
            bg.SetResourceReference(Border.BackgroundProperty, "Track");
            var fill = new Border { CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left, Width = Math.Max(6, 44 * p / 100) };
            fill.SetResourceReference(Border.BackgroundProperty, p <= 15 ? "Bad" : p <= 30 ? "Warn" : "AccentGradient");
            track.Children.Add(bg); track.Children.Add(fill);
            sp.Children.Add(track);
            var t = K.T(text, K.FsSmall, p <= 15 ? "Bad" : p <= 30 ? "Warn" : "Text", FontWeights.SemiBold);
            t.TextWrapping = TextWrapping.NoWrap; t.MinWidth = 32; t.TextAlignment = TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(t);
            return sp;
        }

        public override void OnShown()
        {
            if ((DateTime.Now - lastRefresh).TotalSeconds > 5) Refresh();
        }

        public override void OnTick() { Refresh(); }

        public void Refresh()
        {
            lastRefresh = DateTime.Now;
            foreach (var d0 in devices)
            {
                var d = d0;
                Row r;
                if (!rows.TryGetValue(d.Key, out r)) continue;
                var bat = d.Cap<IBattery>();
                if (bat == null) { ShowState(r, null); continue; }
                Interlocked.Increment(ref pending);
                reg.Run(d, () => bat.ReadBattery()).ContinueWith(t =>
                {
                    Interlocked.Decrement(ref pending);
                    Row now;
                    if (!rows.TryGetValue(d.Key, out now) || now != r) return;
                    ShowState(r, t.IsFaulted ? null : t.Result);
                }, CancellationToken.None, TaskContinuationOptions.None, ui);
            }
        }
    }
}

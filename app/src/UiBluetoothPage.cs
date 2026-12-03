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

namespace OpenPeriph
{
    sealed class UiBluetoothPage : UiPage
    {
        readonly DeviceRegistry reg;
        readonly TaskScheduler ui;
        readonly StackPanel list = new StackPanel();
        readonly Border card;
        List<IDevice> devices = new List<IDevice>();
        readonly Dictionary<string, Row> rows = new Dictionary<string, Row>();
        int pending;
        DateTime lastRefresh = DateTime.MinValue;

        sealed class Row
        {
            public IDevice Device;
            public Grid Root;
            public TextBlock Name, Sub, State;
            public Ellipse Dot;
            public ContentControl Battery;
        }

        public UiBluetoothPage(DeviceRegistry reg) : base("Bluetooth", G.Bluetooth)
        {
            this.reg = reg;
            ui = TaskScheduler.FromCurrentSynchronizationContext();
            TitleText.Text = "Bluetooth";
            SubText.Text = "Paired devices and their battery, as Windows reports them. Read only.";
            SubText.ToolTip = "OpenPeriph only reads what Windows knows: it never connects, pairs or sends anything over Bluetooth.";
            ChipRow.Visibility = Visibility.Collapsed;
            card = K.Card(list);
            card.Padding = new Thickness(K.S6, K.S2, K.S6, K.S2);
            Body.Children.Add(card);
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
                if (i > 0) list.Children.Add(K.Divider());
                list.Children.Add(r.Root);
            }
            foreach (var k in rows.Keys.ToList()) if (!live.Contains(k)) rows.Remove(k);
            Refresh();
        }

        Row MakeRow(IDevice d)
        {
            var r = new Row { Device = d };
            var g = new Grid { Margin = new Thickness(0, K.S2, 0, K.S2), MinHeight = 40 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            var ic = K.Glyph(G.ForKind(d.Kind), 18, "TextDim");
            g.Children.Add(ic);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            r.Name = K.T(d.Model != null ? d.Model.Name : "Bluetooth device", K.FsBody, "Text", FontWeights.SemiBold);
            r.Name.TextWrapping = TextWrapping.NoWrap; r.Name.TextTrimming = TextTrimming.CharacterEllipsis;
            r.Sub = K.T(Kind(d), K.FsSmall, "TextFaint"); r.Sub.TextWrapping = TextWrapping.NoWrap; r.Sub.TextTrimming = TextTrimming.CharacterEllipsis;
            sp.Children.Add(r.Name); sp.Children.Add(r.Sub);
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            var st = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S3, 0, K.S4, 0) };
            r.Dot = new Ellipse { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, K.S2, 0) };
            r.State = K.T("", K.FsSmall, "TextDim"); r.State.VerticalAlignment = VerticalAlignment.Center; r.State.TextWrapping = TextWrapping.NoWrap;
            st.Children.Add(r.Dot); st.Children.Add(r.State);
            Grid.SetColumn(st, 2); g.Children.Add(st);
            r.Battery = new ContentControl { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            Grid.SetColumn(r.Battery, 3); g.Children.Add(r.Battery);
            if (d.IsDemo)
            {
                var tag = K.Tag("Demo", "Accent", "AccentSoft", "A pretend device for trying OpenPeriph (--demo).");
                tag.Margin = new Thickness(0, 0, 0, 0);
                var nameRow = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Remove(r.Name);
                nameRow.Children.Add(r.Name); tag.Margin = new Thickness(8, 0, 0, 0); nameRow.Children.Add(tag);
                sp.Children.Insert(0, nameRow);
            }
            r.Root = g;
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
            r.State.Text = st;
            r.Dot.SetResourceReference(Shape.FillProperty, on ? "Good" : "TextFaint");
            if (b == null) { r.Battery.Content = null; return; }
            if (b.Percent.Known) r.Battery.Content = BatteryPill(b.Percent.Value, b.Charging.Known && b.Charging.Value);
            else
            {
                var t = K.T(on ? "No battery info" : "", K.FsSmall, "TextFaint"); t.HorizontalAlignment = HorizontalAlignment.Right; t.Margin = new Thickness(0, 0, K.S3, 0);
                t.ToolTip = "No battery level: " + b.Percent.Why;
                r.Battery.Content = t;
            }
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

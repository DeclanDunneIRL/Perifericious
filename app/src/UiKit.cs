// UiKit.cs - small building blocks shared by every page: glyphs, element factories, slider commit/debounce, a tiny settings
// file, and the page base class. C# 5. ASCII only: icon glyphs are written as \uXXXX escapes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Perifericious
{
    // ======================================================================== icon glyphs (Segoe Fluent Icons / MDL2 Assets)
    static class G
    {
        public const string Headset = "\uE7F6", Keyboard = "\uE765", Mouse = "\uE962", Device = "\uE772", Bluetooth = "\uE702";
        public const string Updates = "\uE895", Refresh = "\uE72C", Close = "\uE711", Error = "\uE783", Info = "\uE946";
        public const string Charging = "\uE83E", BatteryFull = "\uE83F", Battery0 = "\uE850", LightsOff = "\uE7E8", Open = "\uE8A7";
        public const string Eq = "\uE9E9", MicMuted = "\uE720", MicLive = "\uEC54", Check = "\uE73E", Download = "\uE896";
        public const string Forward = "\uE72A", Folder = "\uE838", Library = "\uE8F1";
        public const string Volume = "\uE767", Mute = "\uE74F", Mixer = "\uE9E9", Speaker = "\uE7F5", App = "\uECAA", About = "\uE946";
        public const string Save = "\uE74E", Rename = "\uE8AC", Delete = "\uE74D", Import = "\uE8B5", Export = "\uEDE1", Add = "\uE710";
        public const string Warning = "\uE7BA", Mic = "\uE720", Compare = "\uE8EF", Settings = "\uE713", Star = "\uE734", ChevronRight = "\uE76C";

        public static string ForKind(DeviceKind k)
        {
            switch (k)
            {
                case DeviceKind.Headset: return Headset;
                case DeviceKind.Keyboard: return Keyboard;
                case DeviceKind.Mouse: return Mouse;
                default: return Device;
            }
        }
    }

    // ======================================================================== factories
    static class K
    {
        public const string Dot = "  \u00B7  ";

        // ---- one spacing scale (DIP) and one type ramp, used by every page
        public const double S1 = 4, S2 = 8, S3 = 12, S4 = 16, S6 = 24, S8 = 32;
        /// <summary>Page title (bold, display face) / card title / body / secondary text / caption (section labels, axis labels).
        /// FsHero is for big numbers and the welcome title (see docs\Design.md).</summary>
        /// <summary>Page title size in a narrow window (long model names stay on one line with their tags).</summary>
        public const double FsTitleCompact = 22;
        public const double FsTitle = 28, FsCard = 15, FsBody = 13, FsSmall = 12, FsCaption = 11, FsHero = 32;
        /// <summary>Corner radii: cards, inputs (text box, combo), small surfaces (rows, menus, tiles), pills (buttons, chips,
        /// switches, tags; any value >= half the height draws a full pill).</summary>
        public const double RCard = 16, RInput = 10, RSmall = 8, RPill = 16;

        public static void Ref(FrameworkElement e, DependencyProperty p, string key) { e.SetResourceReference(p, key); }

        public static TextBlock T(string text, double size, string brush, FontWeight weight)
        {
            var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }
        public static TextBlock T(string text, double size, string brush) { return T(text, size, brush, FontWeights.Normal); }
        public static TextBlock T(string text) { return T(text, 13, "Text", FontWeights.Normal); }

        public static TextBlock Glyph(string glyph, double size, string brush)
        {
            var t = new TextBlock { Text = glyph, FontFamily = UiTheme.Icons, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }

        public static Border Card(UIElement child)
        {
            var b = new Border { CornerRadius = new CornerRadius(RCard), BorderThickness = new Thickness(1), Padding = new Thickness(S6, S4 + S1, S6, S4 + S1), Margin = new Thickness(0, 0, 0, S3), Child = child, SnapsToDevicePixels = true };
            b.SetResourceReference(Border.BackgroundProperty, "Card");
            b.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            return b;
        }

        /// <summary>Card title + optional one-line description, optional element on the right (vertically centred on the title).</summary>
        public static FrameworkElement CardHeader(string title, string desc, UIElement right)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, S4) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(T(title, FsCard, "Text", FontWeights.SemiBold));
            if (!string.IsNullOrEmpty(desc)) { var d = T(desc, FsSmall, "TextDim"); d.Margin = new Thickness(0, S1, 0, 0); sp.Children.Add(d); }
            g.Children.Add(sp);
            if (right != null)
            {
                Grid.SetColumn(right, 1);
                var fe = (FrameworkElement)right;
                fe.VerticalAlignment = string.IsNullOrEmpty(desc) ? VerticalAlignment.Center : VerticalAlignment.Top;
                fe.Margin = new Thickness(S3, 0, 0, 0);
                g.Children.Add(right);
                // a button (or a group of buttons) beside a long description squeezes it into a narrow column: in a narrow
                // card the buttons move under the description instead (switches and pills always stay on the right)
                if (!string.IsNullOrEmpty(desc) && IsActions(right))
                {
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                    var align = fe.HorizontalAlignment;
                    int under = -1;
                    g.SizeChanged += (o, e) =>
                    {
                        double w = e.NewSize.Width;
                        int u = w < 560 || fe.DesiredSize.Width > w * 0.4 ? 1 : 0;
                        if (u == under) return;
                        under = u;
                        Grid.SetRow(fe, u); Grid.SetColumn(fe, u == 1 ? 0 : 1);
                        fe.HorizontalAlignment = u == 1 ? HorizontalAlignment.Left : align;
                        fe.Margin = u == 1 ? new Thickness(0, S3, 0, 0) : new Thickness(S3, 0, 0, 0);
                    };
                }
            }
            return g;
        }

        /// <summary>True for a button, or a panel holding only buttons (not switches or check boxes).</summary>
        static bool IsActions(UIElement e)
        {
            if (e is ButtonBase) return !(e is ToggleButton);
            var p = e as Panel;
            if (p == null || p.Children.Count == 0) return false;
            foreach (UIElement c in p.Children) if (!(c is ButtonBase) || c is ToggleButton) return false;
            return true;
        }

        /// <summary>Width of the label column in every settings row, so controls line up across cards and pages. Below
        /// CompactWidth (window) it narrows to LabelColCompact; every row, note and indent follows (see SetCompact).</summary>
        public const double LabelCol = 176, LabelColCompact = 112, CompactWidth = 900;
        /// <summary>Width of the value text right of every slider (one right edge for all values).</summary>
        public const double ValueCol = 56;

        static double labelNow = LabelCol;
        static readonly List<KeyValuePair<WeakReference, Thickness>> indented = new List<KeyValuePair<WeakReference, Thickness>>();

        /// <summary>The label column width right now (176, or 112 in a narrow window).</summary>
        public static double LabelNow { get { return labelNow; } }

        static void EnsureLabelRes()
        {
            var app = Application.Current;
            if (app != null && !app.Resources.Contains("LabelColW")) app.Resources["LabelColW"] = new GridLength(labelNow);
            if (app != null && !app.Resources.Contains("TitleFs")) app.Resources["TitleFs"] = labelNow == LabelCol ? FsTitle : FsTitleCompact;
        }

        /// <summary>Page title size that follows the window width (28, or 22 in a narrow window).</summary>
        public static void TitleSize(TextBlock t)
        {
            EnsureLabelRes();
            if (Application.Current != null) t.SetResourceReference(TextBlock.FontSizeProperty, "TitleFs");
        }

        /// <summary>A label column that follows the current width (176 / 112).</summary>
        public static ColumnDefinition LabelColumn()
        {
            EnsureLabelRes();
            var c = new ColumnDefinition { Width = new GridLength(labelNow) };
            if (Application.Current != null) c.SetResourceReference(ColumnDefinition.WidthProperty, "LabelColW");
            return c;
        }

        /// <summary>Indents e to the control column (left margin = label column + rest.Left); follows SetCompact.</summary>
        public static void Indent(FrameworkElement e, Thickness rest)
        {
            e.Margin = new Thickness(labelNow + rest.Left, rest.Top, rest.Right, rest.Bottom);
            lock (indented)
            {
                if (indented.Count > 64) indented.RemoveAll(x => !x.Key.IsAlive);
                indented.Add(new KeyValuePair<WeakReference, Thickness>(new WeakReference(e), rest));
            }
        }

        /// <summary>Narrow window: label column 112 instead of 176 (the main window calls this on resize).</summary>
        public static void SetCompact(bool compact)
        {
            double w = compact ? LabelColCompact : LabelCol;
            if (w == labelNow) return;
            labelNow = w;
            if (Application.Current != null)
            {
                Application.Current.Resources["LabelColW"] = new GridLength(w);
                Application.Current.Resources["TitleFs"] = compact ? FsTitleCompact : FsTitle;
                // chips: a little tighter so a row of 6 profiles or 4 polling rates stays on one line
                Application.Current.Resources["ChipPad"] = compact ? new Thickness(10, 4, 10, 4) : new Thickness(14, 4, 14, 4);
                Application.Current.Resources["ChipMinW"] = compact ? 36.0 : 44.0;
                Application.Current.Resources["ChipGap"] = compact ? new Thickness(0, 0, 6, 6) : new Thickness(0, 0, 8, 8);
            }
            lock (indented)
            {
                indented.RemoveAll(x => !x.Key.IsAlive);
                foreach (var x in indented)
                {
                    var e = x.Key.Target as FrameworkElement;
                    if (e != null) e.Margin = new Thickness(w + x.Value.Left, x.Value.Top, x.Value.Right, x.Value.Bottom);
                }
            }
        }

        /// <summary>Settings row: label (+ hint) on the left, control on the right, both top-aligned so the label
        /// lines up with the first line of wrapped content.</summary>
        public static Grid Row(string label, string hint, UIElement control)
        {
            var g = new Grid { Margin = new Thickness(0, S1, 0, S1) };
            g.ColumnDefinitions.Add(LabelColumn());
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, S3, 0) };
            sp.Children.Add(T(label, FsBody, "Text", FontWeights.Normal));
            if (!string.IsNullOrEmpty(hint)) { var h = T(hint, FsSmall, "TextFaint"); h.Margin = new Thickness(0, 2, 0, 0); sp.Children.Add(h); }
            g.Children.Add(sp);
            var fe = control as FrameworkElement;
            if (fe != null && fe.VerticalAlignment == VerticalAlignment.Stretch) fe.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return g;
        }

        /// <summary>Slider + value text. The slider fills the control column; the value sits in the fixed value column
        /// at the card's right padding, so every value on every page shares one right edge (with header switches/pills).</summary>
        public static Grid SliderRow(Slider s, TextBlock val)
        {
            var g = new Grid { MinHeight = 32 };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(s);
            Grid.SetColumn(val, 1); g.Children.Add(val);
            return g;
        }

        /// <summary>Value text that sits right of a slider: ValueCol wide (at least), right-aligned.</summary>
        public static TextBlock ValueText(double width)
        {
            var t = T("", FsBody, "TextDim"); t.Width = Math.Max(ValueCol, width); t.TextAlignment = TextAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center;
            t.TextWrapping = TextWrapping.NoWrap;
            return t;
        }

        /// <summary>Secondary note under a row or at the end of a card (12 px, faint), indented to the control column when asked.</summary>
        public static TextBlock Note(string text, bool indent)
        {
            var t = T(text, FsSmall, "TextFaint");
            if (indent) Indent(t, new Thickness(0, S2, 0, 0)); else t.Margin = new Thickness(0, S2, 0, 0);
            return t;
        }

        /// <summary>Quiet inline status under a control ("Not reported - pick a level"): 12 px faint, no baseline nudges.</summary>
        public static TextBlock Status(string text)
        {
            var t = T(text, FsSmall, "TextFaint");
            t.Margin = new Thickness(0, 0, 0, S1);
            if (string.IsNullOrEmpty(text)) t.Visibility = Visibility.Collapsed;
            return t;
        }

        /// <summary>Sets a Status line (empty text = hidden).</summary>
        public static void SetStatus(TextBlock t, string text, string tip)
        {
            t.Text = text ?? "";
            t.ToolTip = string.IsNullOrEmpty(tip) ? null : tip;
            t.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>Small upper-case section label ("DEVICES", "UPDATE AVAILABLE"), faint and semibold.</summary>
        public static TextBlock Caption(string text)
        {
            var t = T(text.ToUpperInvariant(), FsCaption, "TextFaint", FontWeights.SemiBold);
            t.TextWrapping = TextWrapping.NoWrap;
            return t;
        }

        /// <summary>Styled drop-down. Items are ComboBoxItems whose Content is the text and Tag the value.</summary>
        public static ComboBox Combo(double maxWidth)
        {
            var c = new ComboBox { HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200, MaxWidth = maxWidth };
            return c;
        }

        public static ComboBoxItem ComboItem(string text, object tag, string tip)
        {
            var i = new ComboBoxItem { Content = text, Tag = tag };
            if (tip != null) i.ToolTip = tip;
            return i;
        }

        /// <summary>Combo entry whose text ends in "..." when the drop-down is narrower than the text (the selected text too).
        /// Use it for long names such as Windows audio device names.</summary>
        public static ComboBoxItem ComboItemTrimmed(string text, object tag, string tip)
        {
            var i = ComboItem(text, tag, tip);
            i.ContentTemplate = TrimmedText;
            return i;
        }

        static DataTemplate trimmedText;
        public static DataTemplate TrimmedText
        {
            get
            {
                if (trimmedText != null) return trimmedText;
                var f = new FrameworkElementFactory(typeof(TextBlock));
                f.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
                f.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
                f.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
                var t = new DataTemplate { VisualTree = f };
                t.Seal();
                trimmedText = t;
                return t;
            }
        }

        /// <summary>Thin level meter (0..1 via Set). Cheap: one scale transform per update, no layout pass.</summary>
        public static Meter Meter() { return new Meter(); }
        /// <summary>Level meter in another brush ("Good" for a plain live/healthy level).</summary>
        public static Meter Meter(string brush) { return new Meter(brush); }

        /// <summary>#RRGGBB entry with a placeholder (WPF's TextBox has none), left-aligned under a swatch row.</summary>
        public static Grid HexBox(out TextBox box)
        {
            var g = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
            var tb = new TextBox { Width = 104, ToolTip = "Any color as #RRGGBB (as in an image editor), press Enter" };
            var hint = T("#RRGGBB", 13, "TextFaint");
            hint.IsHitTestVisible = false; hint.VerticalAlignment = VerticalAlignment.Center; hint.Margin = new Thickness(11, 0, 0, 0);
            System.Action sync = () => hint.Visibility = string.IsNullOrEmpty(tb.Text) && !tb.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
            tb.TextChanged += (o, e) => sync();
            tb.GotKeyboardFocus += (o, e) => sync();
            tb.LostKeyboardFocus += (o, e) => sync();
            g.Children.Add(tb); g.Children.Add(hint);
            box = tb;
            return g;
        }

        public static Border Divider()
        {
            var b = new Border { Height = 1, Margin = new Thickness(0, S3, 0, S3), SnapsToDevicePixels = true };
            b.SetResourceReference(Border.BackgroundProperty, "Stroke");
            return b;
        }

        public static Button Btn(string text, string style, RoutedEventHandler click)
        {
            var b = new Button { Content = text };
            if (style != null) b.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (click != null) b.Click += click;
            return b;
        }

        public static Button IconBtn(string glyph, string text, string style, RoutedEventHandler click)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var g = new TextBlock { Text = glyph, FontFamily = UiTheme.Icons, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, S2, 0) };
            sp.Children.Add(g);
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = sp };
            System.Windows.Automation.AutomationProperties.SetName(b, text);
            if (style != null) b.SetResourceReference(FrameworkElement.StyleProperty, style);
            if (click != null) b.Click += click;
            return b;
        }

        /// <summary>Icon-only ghost button with a tooltip (for secondary per-row actions).</summary>
        public static Button GlyphBtn(string glyph, string tip, RoutedEventHandler click)
        {
            var b = new Button { Content = new TextBlock { Text = glyph, FontFamily = UiTheme.Icons, FontSize = 13 }, ToolTip = tip, Padding = new Thickness(8, 4, 8, 4), MinHeight = 32, MinWidth = 32 };
            b.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            System.Windows.Automation.AutomationProperties.SetName(b, tip);
            if (click != null) b.Click += click;
            return b;
        }

        public static RadioButton Chip(string text, string group, object tag)
        {
            var r = new RadioButton { Content = text, GroupName = group, Tag = tag, Margin = new Thickness(0, 0, S2, S2) };
            r.SetResourceReference(FrameworkElement.StyleProperty, "Chip");
            if (Application.Current != null && Application.Current.Resources.Contains("ChipGap")) r.SetResourceReference(FrameworkElement.MarginProperty, "ChipGap");
            return r;
        }

        public static RadioButton Swatch(Color c, string group, string tip)
        {
            var r = new RadioButton { GroupName = group, Tag = c, Background = new SolidColorBrush(c), Margin = new Thickness(0, 0, S1, S1), ToolTip = tip };
            r.SetResourceReference(FrameworkElement.StyleProperty, "Swatch");
            return r;
        }

        public static CheckBox Switch()
        {
            var c = new CheckBox { VerticalAlignment = VerticalAlignment.Center };
            c.SetResourceReference(FrameworkElement.StyleProperty, "Switch");
            return c;
        }

        /// <summary>Rounded pill: optional glyph + text, coloured by a brush pair (e.g. "Good"/"GoodSoft").</summary>
        public static Border Pill(string glyph, string text, string fg, string bg)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (glyph != null) { var g = Glyph(glyph, 12, fg); g.Margin = new Thickness(0, 0, 6, 0); sp.Children.Add(g); }
            var t = T(text, 12, fg, FontWeights.SemiBold); t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.NoWrap;
            sp.Children.Add(t);
            var b = new Border { CornerRadius = new CornerRadius(RPill), Padding = new Thickness(S3, S1 + 1, S3, S1 + 1), Child = sp, VerticalAlignment = VerticalAlignment.Center };
            b.SetResourceReference(Border.BackgroundProperty, bg);
            return b;
        }

        /// <summary>Small, calm tag next to a title ("Untested model", "Demo"): lighter than a pill, never alarming.</summary>
        public static Border Tag(string text, string fg, string bg, string tip)
        {
            var t = T(text, FsCaption, fg, FontWeights.SemiBold); t.TextWrapping = TextWrapping.NoWrap;
            var b = new Border { CornerRadius = new CornerRadius(RPill), Padding = new Thickness(10, 3, 10, 3), Child = t, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, S2, 0), ToolTip = tip };
            b.SetResourceReference(Border.BackgroundProperty, bg);
            return b;
        }

        public static WrapPanel Wrap() { return new WrapPanel { Orientation = Orientation.Horizontal }; }

        // ---------------------------------------------------------------- Neon arcade helpers (see docs\Design.md)

        /// <summary>Primary action: gradient pill, dark ink text, glow on hover. One per card at most.</summary>
        public static Button Primary(string text, RoutedEventHandler click) { return Btn(text, "AccentBtn", click); }

        /// <summary>Destructive action (delete, remove, reset everything): soft red pill.</summary>
        public static Button Danger(string text, RoutedEventHandler click) { return Btn(text, "DangerBtn", click); }

        /// <summary>Adds the soft accent glow to an active/hovered primary element (static effect; use sparingly).</summary>
        public static void Glow(FrameworkElement e) { e.SetResourceReference(UIElement.EffectProperty, "GlowFx"); }
        /// <summary>The smaller glow, for small marks (a selected bar, a dot, a thumb).</summary>
        public static void GlowSoft(FrameworkElement e) { e.SetResourceReference(UIElement.EffectProperty, "GlowSoftFx"); }
        public static void NoGlow(FrameworkElement e) { e.ClearValue(UIElement.EffectProperty); }

        /// <summary>A rounded bar filled with the signature gradient (accents, dividers under a hero, progress you draw yourself).</summary>
        public static Border GradientBar(double width, double height)
        {
            var b = new Border { Width = width, Height = height, CornerRadius = new CornerRadius(height / 2), SnapsToDevicePixels = true };
            b.SetResourceReference(Border.BackgroundProperty, "AccentGradient");
            return b;
        }

        /// <summary>Text painted with a gradient brush key ("AccentGradient", "WordmarkGradient"). For big numbers and short
        /// highlights only (the gradient is not text-safe below 18 px on light backgrounds).</summary>
        public static TextBlock GradientText(string text, double size, FontWeight weight, string brush)
        {
            var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, FontFamily = UiTheme.DisplayFont, TextWrapping = TextWrapping.NoWrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush ?? "AccentGradient");
            return t;
        }

        /// <summary>Big bold display text (hero numbers, welcome titles): display face, Text colour.</summary>
        public static TextBlock Display(string text, double size)
        {
            var t = T(text, size, "Text", FontWeights.Bold);
            t.FontFamily = UiTheme.DisplayFont;
            return t;
        }

        /// <summary>A hover-tinted list row (mixer apps, catalog entries, update items): 10 px radius, 12x8 padding, >= 40 tall.</summary>
        public static Border ListRow(UIElement child)
        {
            var b = new Border { Child = child, SnapsToDevicePixels = true };
            b.SetResourceReference(FrameworkElement.StyleProperty, "ListRow");
            return b;
        }

        /// <summary>Card title with a small gradient tick on its left: for the one hero card of a page (keep plain CardHeader elsewhere).</summary>
        public static FrameworkElement CardHeaderAccent(string title, string desc, UIElement right)
        {
            var h = (Grid)CardHeader(title, desc, right);
            var sp = (StackPanel)h.Children[0];
            var titleText = (TextBlock)sp.Children[0];
            sp.Children.RemoveAt(0);
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var tick = GradientBar(4, 16); tick.Margin = new Thickness(0, 0, S2, 0); tick.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(tick); row.Children.Add(titleText);
            sp.Children.Insert(0, row);
            return h;
        }

        /// <summary>The PERIFERICIOUS wordmark: bold display caps with letter spacing, painted with WordmarkGradient. Built once
        /// as one frozen geometry (WPF text has no letter spacing).</summary>
        public static FrameworkElement Wordmark(string text, double size, double spacing)
        {
            return Wordmark(text, size, spacing, FontWeights.Bold);
        }

        /// <summary>Wordmark in another weight. ExtraBold and heavier use Segoe UI's Black face (Segoe UI Variable stops at
        /// Bold): chunky arcade caps for the logo in the rail and on About.</summary>
        public static FrameworkElement Wordmark(string text, double size, double spacing, FontWeight weight)
        {
            bool heavy = weight.ToOpenTypeWeight() >= FontWeights.ExtraBold.ToOpenTypeWeight();
            var face = new Typeface(heavy ? new FontFamily("Segoe UI") : UiTheme.DisplayFont, FontStyles.Normal, heavy ? FontWeights.Black : weight, FontStretches.Normal);
            var geo = new GeometryGroup { FillRule = FillRule.Nonzero };
            double x = 0;
            foreach (char ch in text)
            {
#pragma warning disable 618
                var ft = new FormattedText(ch.ToString(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.Black);
#pragma warning restore 618
                geo.Children.Add(ft.BuildGeometry(new Point(x, 0)));
                x += ft.WidthIncludingTrailingWhitespace + spacing;
            }
            geo.Freeze();
            var path = new System.Windows.Shapes.Path { Data = geo, SnapsToDevicePixels = false, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            path.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WordmarkGradient");
            System.Windows.Automation.AutomationProperties.SetName(path, text);
            return path;
        }

        /// <summary>The app mark: dark violet rounded tile with a gradient diamond and a centre gem (same art as app.ico).</summary>
        public static FrameworkElement Mark(double size)
        {
            var g = new Grid { Width = size, Height = size, SnapsToDevicePixels = true };
            var tile = new Border { CornerRadius = new CornerRadius(size * 0.28), BorderThickness = new Thickness(1) };
            tile.SetResourceReference(Border.BackgroundProperty, "MarkBg");
            var edge = new LinearGradientBrush(Color.FromArgb(0x90, 0xFF, 0x3C, 0xAC), Color.FromArgb(0x90, 0x2B, 0xD2, 0xFF), new Point(0, 0), new Point(1, 1)); edge.Freeze();
            tile.BorderBrush = edge;
            g.Children.Add(tile);
            double s = size;
            var ring = new StreamGeometry();
            using (var c = ring.Open())
            {
                c.BeginFigure(new Point(s * 0.5, s * 0.21), false, true);
                c.LineTo(new Point(s * 0.79, s * 0.5), true, true);
                c.LineTo(new Point(s * 0.5, s * 0.79), true, true);
                c.LineTo(new Point(s * 0.21, s * 0.5), true, true);
            }
            ring.Freeze();
            var ringPath = new System.Windows.Shapes.Path { Data = ring, StrokeThickness = Math.Max(1.6, s * 0.085), StrokeLineJoin = PenLineJoin.Round };
            ringPath.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentGradientD");
            g.Children.Add(ringPath);
            var gem = new StreamGeometry();
            using (var c = gem.Open())
            {
                c.BeginFigure(new Point(s * 0.5, s * 0.39), true, true);
                c.LineTo(new Point(s * 0.61, s * 0.5), true, true);
                c.LineTo(new Point(s * 0.5, s * 0.61), true, true);
                c.LineTo(new Point(s * 0.39, s * 0.5), true, true);
            }
            gem.Freeze();
            var gemPath = new System.Windows.Shapes.Path { Data = gem };
            gemPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentGradientD");
            g.Children.Add(gemPath);
            return g;
        }

        public static string Friendly(Exception ex)
        {
            if (ex is AggregateException) ex = ((AggregateException)ex).GetBaseException();
            if (ex is DeviceException) return ex.Message;
            if (ex is ArgumentException) return ex.Message.Split('\n')[0].Split(new[] { "\r" }, StringSplitOptions.None)[0];
            if (ex is UnauthorizedAccessException) return "Windows denied access: " + ex.Message;
            return "Something went wrong: " + ex.Message;
        }

        public static string Hex(Color c) { return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }

        public static bool TryParseHex(string s, out Color c)
        {
            c = Colors.Black;
            if (s == null) return false;
            s = s.Trim().TrimStart('#');
            if (s.Length == 3) s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            if (s.Length != 6) return false;
            int v;
            if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out v)) return false;
            c = Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
            return true;
        }

        public static readonly Color[] Palette = {
            Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xFF, 0x3B, 0x30), Color.FromRgb(0xFF, 0x95, 0x00), Color.FromRgb(0xFF, 0xD6, 0x0A),
            Color.FromRgb(0x34, 0xC7, 0x59), Color.FromRgb(0x00, 0xC7, 0xBE), Color.FromRgb(0x32, 0xAD, 0xE6), Color.FromRgb(0x0A, 0x5C, 0xFF),
            Color.FromRgb(0xAF, 0x52, 0xDE), Color.FromRgb(0xFF, 0x2D, 0x78) };
        public static readonly string[] PaletteNames = { "White", "Red", "Orange", "Yellow", "Green", "Teal", "Cyan", "Blue", "Purple", "Pink" };

        /// <summary>Opens an http(s) link in the default browser (nothing else is ever started).</summary>
        public static void OpenUrl(string url)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) return;
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
        }

        /// <summary>Model name for titles and the nav rail: drops a trailing "(...)" note ("... keyboard (Pro 7 16IRX8 tested)").</summary>
        public static string ShortName(SupportedModel m, string fallback)
        {
            string n = m != null && !string.IsNullOrEmpty(m.Name) ? m.Name : (fallback ?? "Device");
            int p = n.IndexOf(" (", StringComparison.Ordinal);
            if (p > 3 && n.EndsWith(")")) n = n.Substring(0, p);
            return DisplayName(n.Trim());
        }

        static readonly Dictionary<string, string> brandCase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "HYPERX", "HyperX" }, { "STEELSERIES", "SteelSeries" }, { "LIGHTSPEED", "Lightspeed" }, { "LIGHTSYNC", "Lightsync" }
        };

        /// <summary>Calm title case for names a device reports in capitals: "VOID WIRELESS v2" -> "Void Wireless v2",
        /// "ARCTIS NOVA 7" -> "Arctis Nova 7". Short all-caps words stay (RGB, USB, PRO, G305, Gen 8) and mixed case is kept.
        /// Works inside brackets too ("Headset Earphone (CORSAIR VOID ...)" -> "Headset Earphone (Corsair Void ...)"), and a
        /// shouted version token in an all-caps name is calmed ("VOID WIRELESS V2" -> "Void Wireless v2").</summary>
        public static string DisplayName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name;
            bool shouted = true;
            foreach (char ch in name) if (char.IsLetter(ch) && !char.IsUpper(ch)) { shouted = false; break; }
            var words = name.Split(' ');
            for (int i = 0; i < words.Length; i++)
            {
                string all = words[i];
                int a = 0, b = all.Length;
                while (a < b && !char.IsLetterOrDigit(all[a])) a++;
                while (b > a && !char.IsLetterOrDigit(all[b - 1])) b--;
                if (b <= a) continue;
                string w = all.Substring(a, b - a), outW = w;
                string fixedCase;
                if (brandCase.TryGetValue(w, out fixedCase)) { if (w.ToUpperInvariant() == w) outW = fixedCase; }
                else if (shouted && w.Length >= 2 && w[0] == 'V' && IsDigits(w, 1)) outW = "v" + w.Substring(1);
                else if (w.Length >= 4)
                {
                    bool allCapsLetters = true;
                    foreach (char ch in w) if (!char.IsLetter(ch) || !char.IsUpper(ch)) { allCapsLetters = false; break; }
                    if (allCapsLetters) outW = w.Substring(0, 1) + w.Substring(1).ToLowerInvariant();
                }
                if (!ReferenceEquals(outW, w)) words[i] = all.Substring(0, a) + outW + all.Substring(b);
            }
            return string.Join(" ", words);
        }

        static bool IsDigits(string s, int from)
        {
            if (from >= s.Length) return false;
            for (int i = from; i < s.Length; i++) if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        /// <summary>Short label for the nav rail when several devices of a kind are present: no vendor, no "(...)" note, no
        /// "Wireless", no "keyboard" suffix; "A / B Gen 8" keeps the first name plus a generation or year token.
        /// "Legion 7 / Pro 7 Gen 8 Spectrum keyboard" -> "Legion 7 Gen 8", "G305 / G304 LIGHTSPEED" -> "G305",
        /// "Arctis Nova 7 Wireless Gen 2" -> "Arctis Nova 7 Gen 2", "VOID WIRELESS v2" -> "VOID v2".</summary>
        public static string NavName(SupportedModel m, string fallback)
        {
            string n = ShortName(m, fallback);
            if (m != null && !string.IsNullOrEmpty(m.Vendor) && n.StartsWith(m.Vendor + " ", StringComparison.OrdinalIgnoreCase)) n = n.Substring(m.Vendor.Length + 1);
            n = System.Text.RegularExpressions.Regex.Replace(n, @"\s+(Spectrum keyboard|4-zone keyboard|keyboard)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            n = System.Text.RegularExpressions.Regex.Replace(n, @"\bwireless\b", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            int slash = n.IndexOf(" / ", StringComparison.Ordinal);
            if (slash > 0)
            {
                string head = n.Substring(0, slash), tail = n.Substring(slash + 3);
                var keep = System.Text.RegularExpressions.Regex.Match(tail, @"\bGen\s*\d+\b|\(?\b(19|20)\d\d\b\)?", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                n = head + (keep.Success && head.IndexOf(keep.Value, StringComparison.OrdinalIgnoreCase) < 0 ? " " + keep.Value : "");
            }
            n = System.Text.RegularExpressions.Regex.Replace(n, @"\s{2,}", " ").Trim();
            return n.Length == 0 ? ShortName(m, fallback) : n;
        }

        public static string KindWord(DeviceKind k)
        {
            return k == DeviceKind.Headset ? "headset" : k == DeviceKind.Mouse ? "mouse" : k == DeviceKind.Keyboard ? "keyboard" : "device";
        }

        public static string Cap(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        /// <summary>"Rainbow wave" from "RainbowWave" (US spelling, like the rest of the UI).</summary>
        public static string Words(string camel)
        {
            if (string.IsNullOrEmpty(camel)) return camel;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < camel.Length; i++)
            {
                char ch = camel[i];
                if (i > 0 && char.IsUpper(ch) && !char.IsUpper(camel[i - 1])) { sb.Append(' '); sb.Append(char.ToLowerInvariant(ch)); }
                else sb.Append(ch);
            }
            return sb.ToString();
        }
    }

    // ======================================================================== slider commit
    /// <summary>Calls commit when the user releases the thumb, or 350 ms after a click/keyboard change. Programmatic sets are silent.</summary>
    sealed class SliderCommit
    {
        readonly Slider s;
        readonly Action<double> commit;
        readonly DispatcherTimer timer;
        bool silent, dragging;

        public SliderCommit(Slider slider, Action<double> commit)
        {
            s = slider; this.commit = commit;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            timer.Tick += (o, e) => { timer.Stop(); this.commit(s.Value); };
            s.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((o, e) => { dragging = true; timer.Stop(); }));
            s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((o, e) => { dragging = false; timer.Stop(); this.commit(s.Value); }));
            s.ValueChanged += (o, e) => { if (silent || dragging) return; timer.Stop(); timer.Start(); };
        }

        public void Set(double v)
        {
            if (dragging) return;   // never fight the user's hand
            silent = true;
            try { s.Value = v; } finally { silent = false; }
        }

        public bool Dragging { get { return dragging; } }
    }

    // ======================================================================== level meter
    /// <summary>A 4 px gradient bar that shows a 0..1 level. Set() only changes a ScaleTransform (render-only, no layout), with a
    /// short fall-off so the bar does not flicker at 20 Hz.</summary>
    sealed class Meter : Grid
    {
        readonly ScaleTransform scale = new ScaleTransform(0, 1);
        double shown;

        public Meter() : this("AccentGradient") { }

        public Meter(string brush)
        {
            // only the live level is drawn (no grey track of its own): a second grey track under the slider read as a
            // duplicate, disabled slider
            Height = 4; SnapsToDevicePixels = true; IsHitTestVisible = false;
            var fill = new Border { CornerRadius = new CornerRadius(2), RenderTransform = scale };
            fill.SetResourceReference(Border.BackgroundProperty, brush);
            Children.Add(fill);
        }

        public void Set(double level)
        {
            if (double.IsNaN(level) || level < 0) level = 0;
            if (level > 1) level = 1;
            double v = level >= shown ? level : Math.Max(level, shown * 0.82);
            if (v < 0.004) v = 0;
            if (Math.Abs(v - shown) < 0.002) return;
            shown = v;
            scale.ScaleX = v;
        }
    }

    // ======================================================================== icons of other programs (mixer rows)
    /// <summary>Loads "file" or "file,index" icons (exe, dll, ico) as frozen bitmaps; cached per path. Safe off the UI thread.</summary>
    static class IconLoader
    {
        static readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        /// <summary>Icon for a CoreAudio icon reference (already normalized: no '@', variables expanded), or null.</summary>
        public static ImageSource Load(string iconRef, bool large)
        {
            if (string.IsNullOrEmpty(iconRef)) return null;
            string key = iconRef + (large ? "|L" : "|S");
            lock (cache) { ImageSource hit; if (cache.TryGetValue(key, out hit)) return hit; }
            ImageSource img = null;
            try
            {
                string file = iconRef; int index = 0;
                int comma = iconRef.LastIndexOf(',');
                int parsed;
                if (comma > 0 && int.TryParse(iconRef.Substring(comma + 1).Trim(), out parsed)) { file = iconRef.Substring(0, comma); index = parsed; }
                file = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));
                if (File.Exists(file))
                {
                    var l = new IntPtr[1]; var s = new IntPtr[1];
                    if (ExtractIconEx(file, index, l, s, 1) > 0)
                    {
                        IntPtr h = large ? l[0] : s[0];
                        if (h == IntPtr.Zero) h = large ? s[0] : l[0];
                        try
                        {
                            if (h != IntPtr.Zero)
                            {
                                var b = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
                                b.Freeze();
                                img = b;
                            }
                        }
                        finally
                        {
                            if (l[0] != IntPtr.Zero) DestroyIcon(l[0]);
                            if (s[0] != IntPtr.Zero) DestroyIcon(s[0]);
                        }
                    }
                }
            }
            catch { img = null; }
            lock (cache) cache[key] = img;
            return img;
        }
    }

    // ======================================================================== settings
    /// <summary>Tiny key=value file in %APPDATA%\Perifericious (UI memory only: last page, last colours).</summary>
    static class UiSettings
    {
        static Dictionary<string, string> map;
        static string PathName { get { return System.IO.Path.Combine(AppPaths.SettingsDir, "settings.txt"); } }

        static void Load()
        {
            if (map != null) return;
            map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(PathName)) return;
                foreach (var line in File.ReadAllLines(PathName))
                {
                    int i = line.IndexOf('=');
                    if (i > 0) map[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
            }
            catch { }
        }

        public static string Get(string key, string def)
        {
            Load();
            string v; return map.TryGetValue(key, out v) ? v : def;
        }

        public static int GetInt(string key, int def)
        {
            int v; return int.TryParse(Get(key, null), out v) ? v : def;
        }

        public static void Set(string key, string value)
        {
            Load();
            string old;
            if (map.TryGetValue(key, out old) && old == value) return;
            map[key] = value;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName));
                var lines = new List<string>();
                foreach (var kv in map) lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(PathName, lines.ToArray());
            }
            catch { }
        }

        /// <summary>Settings-key-safe slug: "Corsair VOID WIRELESS v2" -> "corsair-void-wireless-v2".</summary>
        public static string Slug(string s)
        {
            var sb = new System.Text.StringBuilder();
            foreach (char c in (s ?? "").ToLowerInvariant())
            {
                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) sb.Append(c);
                else if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
            }
            return sb.ToString().Trim('-');
        }
    }

    // ======================================================================== page base
    enum DevState { Probing, Connected, Asleep, Absent }

    abstract class UiPage
    {
        public readonly Grid Root = new Grid();
        public string NavTitle, NavGlyph;
        public event Action StatusChanged;

        protected readonly TextBlock TitleText, SubText;
        /// <summary>Small tags right of the title ("Untested model", "Demo").</summary>
        protected readonly StackPanel TitleTags;
        protected readonly StackPanel HeaderRight, ChipRow;
        protected readonly StackPanel Body = new StackPanel();
        protected readonly ScrollViewer Scroll;
        protected readonly Grid ContentHost = new Grid();
        readonly Border msgBar;
        readonly TextBlock msgText, msgGlyph;
        readonly DispatcherTimer msgTimer;

        public const double ColumnMax = 820;

        protected UiPage(string navTitle, string navGlyph)
        {
            NavTitle = navTitle; NavGlyph = navGlyph;
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition());

            // header: [title + tags | pill/button] on the first line; subtitle and status line span the full width below.
            // The bottom margin keeps the scroll clip edge S4 below the header (never on the subtitle or status baseline).
            var head = new Grid { MaxWidth = ColumnMax, Margin = new Thickness(K.S8, K.S6 + K.S1, K.S8, K.S4) };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            head.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TitleTags = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, K.S1, 0, 0) };
            TitleText = K.T(navTitle, K.FsTitle, "Text", FontWeights.Bold);
            TitleText.FontFamily = UiTheme.DisplayFont;
            K.TitleSize(TitleText);
            TitleText.TextWrapping = TextWrapping.NoWrap; TitleText.TextTrimming = TextTrimming.CharacterEllipsis;
            TitleText.Margin = new Thickness(0, 0, K.S3, 0);
            // tags hug the title; when the line is too short for both they wrap under the title instead of squeezing
            // the model name (the name only gets an ellipsis when it alone is wider than the line)
            var tg = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            tg.Children.Add(TitleText);
            tg.Children.Add(TitleTags);
            head.Children.Add(tg);
            var below = new StackPanel();
            SubText = K.T("", K.FsBody, "TextDim"); SubText.Margin = new Thickness(0, K.S1, 0, 0);
            below.Children.Add(SubText);
            ChipRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, K.S3, 0, 0) };
            below.Children.Add(ChipRow);
            Grid.SetRow(below, 1); Grid.SetColumnSpan(below, 2);
            head.Children.Add(below);
            SizeChangedEventHandler fit = (s, e) => { TitleText.MaxWidth = Math.Max(120, tg.ActualWidth - TitleText.Margin.Right); };
            tg.SizeChanged += fit;
            // centred on the title line, like the tags beside the title
            HeaderRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S4, 0, 0, 0) };
            Grid.SetColumn(HeaderRight, 1);
            head.Children.Add(HeaderRight);
            Root.Children.Add(head);

            // inline message bar (errors / notes) - never modal
            msgGlyph = K.Glyph(G.Error, 14, "Bad");
            msgText = K.T("", K.FsBody, "Text"); msgText.VerticalAlignment = VerticalAlignment.Center; msgText.Margin = new Thickness(K.S3, 0, K.S3, 0);
            var close = K.Btn(G.Close, "GhostBtn", (o, e) => HideMessage());
            close.FontFamily = UiTheme.Icons; close.FontSize = 10; close.MinHeight = 24; close.Padding = new Thickness(8, 4, 8, 4);
            close.SetResourceReference(Control.ForegroundProperty, "TextDim");
            close.ToolTip = "Dismiss";
            var mg = new Grid();
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mg.ColumnDefinitions.Add(new ColumnDefinition());
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mg.Children.Add(msgGlyph);
            Grid.SetColumn(msgText, 1); mg.Children.Add(msgText);
            Grid.SetColumn(close, 2); mg.Children.Add(close);
            msgBar = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(K.S4, K.S2, K.S2, K.S2), Margin = new Thickness(K.S8, K.S4, K.S8, 0), MaxWidth = ColumnMax, Child = mg, Visibility = Visibility.Collapsed };
            msgBar.SetResourceReference(Border.BackgroundProperty, "BadSoft");
            Grid.SetRow(msgBar, 1);
            Root.Children.Add(msgBar);
            msgTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            msgTimer.Tick += (o, e) => HideMessage();

            // body (header margin S4 + body margin S2 = the same 24 DIP gap as before while not scrolled)
            Body.MaxWidth = ColumnMax;
            Body.Margin = new Thickness(K.S8, K.S2, K.S8, K.S8);
            Scroll = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            ContentHost.Children.Add(Scroll);
            // once content scrolls under the header, a 1 px line marks the clip edge
            var edge = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed, SnapsToDevicePixels = true };
            edge.SetResourceReference(Border.BackgroundProperty, "Stroke");
            ContentHost.Children.Add(edge);
            Scroll.ScrollChanged += (o, e) => edge.Visibility = Scroll.VerticalOffset > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetRow(ContentHost, 2);
            Root.Children.Add(ContentHost);
        }

        public void ShowError(string text) { ShowMessage(text, true); }

        public void ShowMessage(string text, bool error)
        {
            msgText.Text = text;
            msgGlyph.Text = error ? G.Error : G.Info;
            msgGlyph.SetResourceReference(TextBlock.ForegroundProperty, error ? "Bad" : "Accent");
            msgBar.SetResourceReference(Border.BackgroundProperty, error ? "BadSoft" : "AccentSoft");
            msgBar.Visibility = Visibility.Visible;
            msgTimer.Stop(); msgTimer.Start();
        }

        public void HideMessage() { msgTimer.Stop(); msgBar.Visibility = Visibility.Collapsed; }

        /// <summary>Scrolls the page body so e (inside it) starts near the top of the view. A jump, not an animation.</summary>
        public void ScrollIntoView(FrameworkElement e)
        {
            if (e == null || !Body.IsAncestorOf(e)) return;
            Body.UpdateLayout();
            double y = e.TransformToAncestor(Body).Transform(new Point(0, 0)).Y + Body.Margin.Top - K.S2;
            Scroll.ScrollToVerticalOffset(Math.Max(0, y));
        }

        /// <summary>Testing (--scroll): scroll the page body (PositiveInfinity = to the end).</summary>
        public void ScrollTo(double y) { if (double.IsPositiveInfinity(y)) Scroll.ScrollToEnd(); else Scroll.ScrollToVerticalOffset(y); }

        protected void RaiseStatus() { var h = StatusChanged; if (h != null) h(); }

        // nav rail status
        public virtual DevState NavState { get { return DevState.Connected; } }
        public virtual string NavBattery { get { return null; } }
        public virtual bool ShowsDot { get { return true; } }
        public virtual bool Busy { get { return false; } }
        /// <summary>Tooltip of the nav entry (defaults to the title).</summary>
        public virtual string NavTip { get { return NavTitle; } }

        /// <summary>Page became visible.</summary>
        public virtual void OnShown() { }
        /// <summary>Page left the screen (another page, or the window was minimised). Stop anything live (meters, timers).</summary>
        public virtual void OnHidden() { }
        /// <summary>Opened from another page with a hint (e.g. the equalizer opened for one headset's output).</summary>
        public virtual void OnArgument(object arg) { }
        /// <summary>Periodic refresh (60 s while the window is not minimised, F5, device change).</summary>
        public virtual void OnTick() { }
        /// <summary>App is closing.</summary>
        public virtual void Close() { }

        public static Border BatteryPill(double pct, bool charging)
        {
            string fg = pct <= 15 ? "Bad" : pct <= 30 ? "Warn" : "Good";
            string glyph = charging ? G.Charging : BatteryGlyph(pct);
            return K.Pill(glyph, Math.Round(pct).ToString("0") + "%" + (charging ? " charging" : ""), fg, fg + "Soft");
        }

        /// <summary>Battery pill when the level could not be read: "--", neutral, with the reason on hover.</summary>
        public static Border UnknownBatteryPill(bool charging, string why)
        {
            var p = K.Pill(charging ? G.Charging : G.Battery0, charging ? "Charging" : "No reading", "TextDim", "NeutralSoft");
            p.ToolTip = "Battery level unavailable right now" + (string.IsNullOrEmpty(why) ? "" : " (" + why + ")");
            return p;
        }

        static string BatteryGlyph(double pct)
        {
            // Segoe battery glyphs: E850 Battery0 .. E859 Battery9, E83F Battery10
            int step = (int)Math.Round(Math.Max(0, Math.Min(100, pct)) / 10.0);
            return step >= 10 ? G.BatteryFull : ((char)(0xE850 + step)).ToString();
        }

        /// <summary>Quiet empty state inside a card: glyph, one bold line, one secondary line.</summary>
        public static FrameworkElement EmptyState(string glyph, string title, string text)
        {
            var g = new Grid { Margin = new Thickness(0, K.S2, 0, K.S2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            var icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top };
            icon.SetResourceReference(Border.BackgroundProperty, "AccentSoft");
            var gl = K.Glyph(glyph, 18, "Accent"); gl.HorizontalAlignment = HorizontalAlignment.Center;
            icon.Child = gl;
            g.Children.Add(icon);
            var sp = new StackPanel { Margin = new Thickness(K.S4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(K.T(title, K.FsBody, "Text", FontWeights.SemiBold));
            if (!string.IsNullOrEmpty(text)) { var d = K.T(text, K.FsSmall, "TextDim"); d.Margin = new Thickness(0, 2, 0, 0); sp.Children.Add(d); }
            Grid.SetColumn(sp, 1); g.Children.Add(sp);
            return g;
        }

        /// <summary>Centred empty/absent state block (glyph, title, text, optional button).</summary>
        public static StackPanel StateBlock(string glyph, string brush, out TextBlock glyphText, out TextBlock title, out TextBlock msg)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S8, 0, K.S8, 64), MaxWidth = 440 };
            glyphText = K.Glyph(glyph, 34, brush); glyphText.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = new Border { Width = 80, Height = 80, CornerRadius = new CornerRadius(24), HorizontalAlignment = HorizontalAlignment.Center, BorderThickness = new Thickness(1), Child = glyphText };
            tile.SetResourceReference(Border.BackgroundProperty, "Card");
            tile.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            title = K.T("", 20, "Text", FontWeights.Bold); title.FontFamily = UiTheme.DisplayFont; title.HorizontalAlignment = HorizontalAlignment.Center; title.TextAlignment = TextAlignment.Center; title.Margin = new Thickness(0, K.S4, 0, 0);
            msg = K.T("", K.FsBody, "TextDim"); msg.TextAlignment = TextAlignment.Center; msg.HorizontalAlignment = HorizontalAlignment.Center; msg.Margin = new Thickness(0, K.S2, 0, 0);
            sp.Children.Add(tile); sp.Children.Add(title); sp.Children.Add(msg);
            return sp;
        }
    }
}

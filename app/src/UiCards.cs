// UiCards.cs - one card per capability interface (src\Core\Capabilities.cs). C# 5, ASCII only.
// UiCards.For(page, device) composes a device page from whatever the device implements:
//   ISidetone / IAutoOff / IChatMix -> Audio      IBrightness -> Backlight     IPerKeyEffects -> Profile + Effect
//   IDpi -> Sensitivity                          IOnboardProfiles -> Onboard profile   IReportRate -> Polling rate
//   IZoneLighting -> Lighting                    IZoneEffects -> Effects       any headset -> On this PC (after Audio)
//   IBattery / IFirmwareInfo / IMicState go into the page header (UiDevicePage).
// Rules every card follows:
//   - Read() runs on the device's worker thread and only talks to the device; Render() runs on the UI thread.
//   - A Reading that is not Known is never shown as a value: the control is left alone and a quiet "Not reported" line
//     says so (tooltip = Why).
//   - Writes happen only on a user action, through Page.Write (device worker, errors inline). Values pushed into controls
//     while Page.Rendering is true never write back.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Perifericious
{
    abstract class UiCard
    {
        protected readonly UiDevicePage Page;
        protected readonly IDevice Dev;
        public readonly Border Root;
        protected readonly StackPanel Panel = new StackPanel();
        public readonly string Title;

        protected UiCard(UiDevicePage page, IDevice dev, string title)
        {
            Page = page; Dev = dev; Title = title;
            Root = K.Card(Panel);
        }

        /// <summary>Worker thread: read what the card shows. May throw DeviceException (= device not answering).</summary>
        public virtual object Read(IDevice d, bool full) { return null; }
        /// <summary>UI thread, with Page.Rendering set: show a Read result.</summary>
        public virtual void Render(object snap) { }
        /// <summary>UI thread: the page is going away (device gone, or the app is closing). Stop anything the card runs.</summary>
        public virtual void Close() { }

        protected bool Rendering { get { return Page.Rendering; } }

        /// <summary>A value that could not be read: a fixed-width value column shows a dash, free text says "Not reported";
        /// the reason is in the tooltip.</summary>
        protected static void MarkUnknown(TextBlock t, string why, string what)
        {
            t.Text = double.IsNaN(t.Width) ? "Not reported" : "\u2013";
            t.ToolTip = Why(why, what);
        }

        protected static string Why(string why, string what)
        {
            return "Couldn't read " + what + (string.IsNullOrEmpty(why) ? "" : " (" + why + ")");
        }

        /// <summary>"Custom..." button after a swatch row: shows/hides the colour-code box (codes are not for everyone).</summary>
        protected static Button CustomColorButton(Action toggle)
        {
            var b = K.IconBtn(G.Add, "Custom", "GhostBtn", (o, e) => toggle());
            b.Margin = new Thickness(K.S1, 0, 0, K.S1); b.MinHeight = 32; b.Padding = new Thickness(10, 2, 12, 2);
            b.VerticalAlignment = VerticalAlignment.Center;
            b.ToolTip = "Any color by its code (#RRGGBB)";
            return b;
        }

        /// <summary>Swatches in groups of five: one line when there is room, otherwise two even lines (never 9 + 1).</summary>
        protected static void AddSwatchRows(WrapPanel pal, IList<RadioButton> swatches)
        {
            StackPanel g = null;
            for (int i = 0; i < swatches.Count; i++)
            {
                if (i % 5 == 0) { g = new StackPanel { Orientation = Orientation.Horizontal }; pal.Children.Add(g); }
                g.Children.Add(swatches[i]);
            }
        }

        protected static string Number(int n)
        {
            string[] w = { "No", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Ten" };
            return n >= 0 && n < w.Length ? w[n] : n.ToString(CultureInfo.InvariantCulture);
        }

        protected string KindWord { get { return Dev.Kind == DeviceKind.Headset ? "headset" : Dev.Kind == DeviceKind.Mouse ? "mouse" : Dev.Kind == DeviceKind.Keyboard ? "keyboard" : "device"; } }
    }

    static class UiCards
    {
        /// <summary>The cards for a device, in page order. Only capabilities the device has get a card.</summary>
        public static List<UiCard> For(UiDevicePage p, IDevice d)
        {
            var l = new List<UiCard>();
            var side = d.Cap<ISidetone>(); var ao = d.Cap<IAutoOff>(); var mix = d.Cap<IChatMix>();
            AudioCard ac = null;
            if (side != null || ao != null || mix != null) { ac = new AudioCard(p, d, side, ao, mix); l.Add(ac); }
            // host side (any headset that is also a Windows audio device): mic through Windows, mic level, Equalizer link.
            // Paired to the Windows endpoints by name (MicMonitor); IHostEq's pack name is only the first matching hint.
            if (d.Kind == DeviceKind.Headset)
            {
                var pc = new PcAudioCard(p, d);
                l.Add(pc);
                if (ac != null) ac.Link(pc);   // "Want it louder?" under the sidetone slider points at Sidetone boost
            }
            var br = d.Cap<IBrightness>();
            if (br != null) l.Add(new BacklightCard(p, d, br));
            var pk = d.Cap<IPerKeyEffects>();
            if (pk != null) { var pc = new ProfileCard(p, d, pk); l.Add(pc); l.Add(new PerKeyEffectCard(p, d, pk, pc)); }
            var dpi = d.Cap<IDpi>();
            if (dpi != null) l.Add(new DpiCard(p, d, dpi));
            OnboardCard oc = null;
            var ob = d.Cap<IOnboardProfiles>();
            if (ob != null) { oc = new OnboardCard(p, d, ob); l.Add(oc); }   // above polling rate: it is what unlocks the rate chips
            var rr = d.Cap<IReportRate>();
            if (rr != null) l.Add(new RateCard(p, d, rr, oc));
            LightingCard lc = null;
            var zl = d.Cap<IZoneLighting>();
            if (zl != null && zl.Zones != null && zl.Zones.Length > 0) { lc = new LightingCard(p, d, zl); l.Add(lc); }
            var ze = d.Cap<IZoneEffects>();
            if (ze != null) l.Add(new ZoneEffectsCard(p, d, ze, lc));
            return l;
        }

        /// <summary>Worker thread: extra subtitle facts for devices that expose them through their adapter ("" = none).</summary>
        public static string ExtraSubtitle(IDevice d)
        {
            var pk = d.Cap<IPerKeyEffects>();
            if (pk != null)
            {
                string s = "";
                try { s = pk.LayoutSummary ?? ""; } catch { }
                return "Per-key RGB" + string.Concat(s.Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries).Select(x => K.Dot + x));
            }
            return "";
        }
    }

    // ======================================================================== audio
    sealed class AudioCard : UiCard
    {
        readonly ISidetone side; readonly IAutoOff ao; readonly IChatMix mix;
        Slider slider; SliderCommit commit; TextBlock sideVal, sideStatus;
        readonly List<RadioButton> sideChips = new List<RadioButton>();
        readonly List<RadioButton> aoChips = new List<RadioButton>();
        TextBlock aoStatus, mixText;
        int? sideSet, aoSet;   // what Perifericious set this session (shown when the device cannot report it)
        // under the sidetone control: "mic is muted" (boom up) and "that's the maximum, want it louder?" (see UpdateHints)
        FrameworkElement micNote, louder;
        TextBlock louderText;
        Button louderLink;
        PcAudioCard pc;
        bool micMuted;

        sealed class S { public Reading<int> Side, AutoOff, Mix; public Reading<bool> Mic; }

        public AudioCard(UiDevicePage p, IDevice d, ISidetone side, IAutoOff ao, IChatMix mix) : base(p, d, "Audio")
        {
            this.side = side; this.ao = ao; this.mix = mix;
            Panel.Children.Add(K.CardHeader("Audio", d.Kind == DeviceKind.Headset ? "Stored on the headset" : "Stored on the device", null));
            bool any = false;
            if (side != null)
            {
                if (side.SidetoneSteps <= 5)
                {
                    // few device levels (on/off, or Off/Low/Medium/High): chips instead of a slider that pretends 0-100
                    var w = K.Wrap();
                    var vals = ChipPercents(side.SidetoneSteps);
                    var names = ChipNames(side.SidetoneSteps);
                    for (int i = 0; i < vals.Length; i++)
                    {
                        var c = K.Chip(names[i], "side" + GetHashCode(), vals[i]);
                        c.MinWidth = 52;
                        int pct = vals[i];
                        c.Checked += (o, e) => { if (!Rendering) SetSidetone(pct); UpdateHints(); };
                        c.Unchecked += (o, e) => UpdateHints();
                        sideChips.Add(c); w.Children.Add(c);
                    }
                    sideStatus = K.Status("");
                    var col = new StackPanel(); col.Children.Add(w); col.Children.Add(sideStatus); col.Children.Add(Hints());
                    Panel.Children.Add(K.Row("Sidetone", "Hear your voice", col));
                }
                else
                {
                    slider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
                    if (side.SidetoneSteps < 101) { slider.TickFrequency = 100.0 / (side.SidetoneSteps - 1); slider.IsSnapToTickEnabled = true; slider.SmallChange = slider.TickFrequency; }
                    sideVal = K.ValueText(K.ValueCol);
                    slider.ValueChanged += (o, e) => { int v = (int)Math.Round(slider.Value); sideVal.Text = v == 0 ? "Off" : v + "%"; sideVal.ToolTip = null; slider.Opacity = 1; K.SetStatus(sideStatus, null, null); if (commit == null || !commit.Dragging) UpdateHints(); };
                    // while the thumb is dragged the louder hint waits for the release (no page jump as the thumb crosses 100 %)
                    commit = new SliderCommit(slider, v => { SetSidetone((int)Math.Round(v)); UpdateHints(); });
                    sideStatus = K.Status("");
                    var col = new StackPanel(); col.Children.Add(K.SliderRow(slider, sideVal)); col.Children.Add(sideStatus); col.Children.Add(Hints());
                    Panel.Children.Add(K.Row("Sidetone", "Hear your voice", col));
                }
                any = true;
            }
            if (ao != null)
            {
                if (any) Panel.Children.Add(K.Divider());
                var w = K.Wrap();
                foreach (int m in ao.AutoOffChoices ?? new int[0])
                {
                    var c = K.Chip(m == 0 ? "Never" : m.ToString(CultureInfo.InvariantCulture), "autooff" + GetHashCode(), m);
                    int mins = m;
                    c.Checked += (o, e) =>
                    {
                        if (Rendering) return;
                        Page.Write("Auto power-off", dv => ao.SetAutoOff(mins), () => { aoSet = mins; K.SetStatus(aoStatus, null, null); });
                    };
                    aoChips.Add(c); w.Children.Add(c);
                }
                aoStatus = K.Status("");
                var aoCol = new StackPanel(); aoCol.Children.Add(w); aoCol.Children.Add(aoStatus);
                Panel.Children.Add(K.Row("Auto power-off", "Idle minutes", aoCol));
                any = true;
            }
            if (mix != null)
            {
                if (any) Panel.Children.Add(K.Divider());
                mixText = K.T("", K.FsSmall, "TextDim"); mixText.Margin = new Thickness(0, 2, 0, K.S1);
                // spans the control column like the sliders above it (their value column stays empty here)
                var mc = new StackPanel { Margin = new Thickness(0, 0, K.ValueCol, 0) };
                mc.Children.Add(MixBar()); mc.Children.Add(mixText);
                Panel.Children.Add(K.Row("Chat mix", "Set with the headset dial", mc));
            }
        }

        /// <summary>Read-only balance between game and chat audio: a soft gradient track with a round marker (the dial is on
        /// the headset, so nothing here can be dragged).</summary>
        FrameworkElement MixBar()
        {
            var g = new Grid { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 2, 0, 0), IsHitTestVisible = false };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var game = K.T("Game", K.FsCaption, "TextFaint", FontWeights.SemiBold);
            var chat = K.T("Chat", K.FsCaption, "TextFaint", FontWeights.SemiBold); chat.HorizontalAlignment = HorizontalAlignment.Right;
            g.Children.Add(game); g.Children.Add(chat);
            var bar = new Grid { Height = 18 };
            mixLeft = new ColumnDefinition(); mixRight = new ColumnDefinition();
            bar.ColumnDefinitions.Add(mixLeft); bar.ColumnDefinitions.Add(mixRight);
            var track = new Border { Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center };
            track.SetResourceReference(Border.BackgroundProperty, "AccentGradient");
            Grid.SetColumnSpan(track, 2); bar.Children.Add(track);
            mixMark = new Ellipse { Width = 16, Height = 16, StrokeThickness = 3, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(-8, 0, 0, 0), Visibility = Visibility.Hidden };
            mixMark.SetResourceReference(Shape.FillProperty, "ThumbFill");
            mixMark.SetResourceReference(Shape.StrokeProperty, "AccentGradientD");
            Grid.SetColumn(mixMark, 1); bar.Children.Add(mixMark);
            Grid.SetRow(bar, 1); g.Children.Add(bar);
            return g;
        }

        ColumnDefinition mixLeft, mixRight;
        Ellipse mixMark;

        /// <summary>The two quiet lines under the sidetone control (both hidden until they apply):
        ///   - the headset reports its mic muted (boom up): sidetone is silent then, so say why;
        ///   - sidetone is at its maximum: the headset can't go louder (VOID v2 firmware refuses more than 100 %), so point
        ///     at Sidetone boost on the On this PC card (the better option: extra gain, short delay, calls unchanged). The link
        ///     only scrolls there; it never switches it on.</summary>
        FrameworkElement Hints()
        {
            var sp = new StackPanel();
            var mic = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, K.S1), Visibility = Visibility.Collapsed };
            var mg = K.Glyph(G.MicMuted, 12, "Warn"); mg.Margin = new Thickness(0, 1, K.S2, 0);
            // "boom up" only where the mute is a boom (Corsair); elsewhere MicBoomUp can be a mute button or switch
            bool boom = Dev.Model != null && string.Equals(Dev.Model.Vendor, "Corsair", StringComparison.OrdinalIgnoreCase);
            var mt = K.T(boom ? "Mic is muted (boom up), so you won't hear yourself." : "Mic is muted, so you won't hear yourself.", K.FsSmall, "Text");
            mt.VerticalAlignment = VerticalAlignment.Center;
            mic.Children.Add(mg); mic.Children.Add(mt);
            micNote = mic; sp.Children.Add(mic);

            // text and link each sit in a 32-tall line, so the hint looks the same on one line and wrapped onto two (compact)
            var w = new WrapPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(0, -K.S1, 0, 0) };
            louderText = K.T("", K.FsSmall, "TextFaint");
            louderText.VerticalAlignment = VerticalAlignment.Center;
            var tl = new Border { MinHeight = 32, Child = louderText, Margin = new Thickness(0, 0, K.S2, 0) };
            var lc = new StackPanel { Orientation = Orientation.Horizontal };
            lc.Children.Add(new TextBlock { Text = PcAudioCard.BoostName, VerticalAlignment = VerticalAlignment.Center });
            var chev = new TextBlock { Text = G.ChevronRight, FontFamily = UiTheme.Icons, FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(K.S1 + 2, 1, 0, 0) };
            lc.Children.Add(chev);
            louderLink = new Button { Content = lc, FontSize = K.FsSmall, FontWeight = FontWeights.SemiBold, Padding = new Thickness(K.S2, 2, K.S2, 2), MinHeight = 32, Margin = new Thickness(-K.S2, 0, 0, 0) };   // link text lines up with the text when it wraps
            louderLink.SetResourceReference(FrameworkElement.StyleProperty, "GhostBtn");
            louderLink.ToolTip = "Shows it on this page. It stays off until you switch it on.";
            System.Windows.Automation.AutomationProperties.SetName(louderLink, "Show " + PcAudioCard.BoostName);
            louderLink.Click += (o, e) => { if (pc != null) pc.Reveal(); };
            w.Children.Add(tl); w.Children.Add(louderLink);
            louder = w; sp.Children.Add(w);
            return sp;
        }

        /// <summary>UI thread: the On this PC card of the same headset (its state decides what the louder hint says).</summary>
        public void Link(PcAudioCard card)
        {
            pc = card;
            if (pc != null) pc.Changed += UpdateHints;
            UpdateHints();
        }

        /// <summary>Sidetone shown at the top level (slider at 100 %, or the highest chip), a real value and not "Not reported".</summary>
        bool SidetoneAtMax()
        {
            if (slider != null) return slider.Opacity >= 1 && !string.IsNullOrEmpty(sideVal.Text) && Math.Round(slider.Value) >= slider.Maximum;
            int max = 0;
            foreach (var c in sideChips) max = Math.Max(max, (int)c.Tag);
            return max > 0 && sideChips.Any(c => c.IsChecked == true && (int)c.Tag == max);
        }

        void UpdateHints()
        {
            if (micNote == null || louder == null) return;
            micNote.Visibility = micMuted ? Visibility.Visible : Visibility.Collapsed;
            // muted: louder is beside the point; no On this PC card (not a headset): nothing to point at
            if (micMuted || pc == null || !SidetoneAtMax()) { louder.Visibility = Visibility.Collapsed; return; }
            // already louder: say which one instead of linking (boost first, it is the one the link points at). A boost that
            // is switched on but paused or waiting adds nothing: keep the link, it leads to the reason under the switch
            string on = pc.BoostRunning ? PcAudioCard.BoostName : pc.ListenOn ? PcAudioCard.ListenName : null;
            if (on != null) louderText.Text = on + " is on, adding extra loudness.";
            else if (pc.BoostOn) louderText.Text = PcAudioCard.BoostName + " is switched on but not running right now.";
            else louderText.Text = "That's the headset's maximum. Want it louder?";
            louderLink.Visibility = on != null ? Visibility.Collapsed : Visibility.Visible;
            louder.Visibility = Visibility.Visible;
        }

        /// <summary>Percent per chip. 4 device levels (HeadsetControl SIDETONE_LEVELS {0,43,85,128} via mapSidetoneToDiscrete<4>,
        /// Thresh4, Nova Pro 0-3): 30 / 55 / 100 % land on level 1 / 2 / 3. Other counts: evenly spaced.</summary>
        static int[] ChipPercents(int steps)
        {
            if (steps <= 2) return new[] { 0, 100 };
            if (steps == 4) return new[] { 0, 30, 55, 100 };
            return Enumerable.Range(0, steps).Select(i => (int)Math.Round(100.0 * i / (steps - 1))).ToArray();
        }

        static string[] ChipNames(int steps)
        {
            if (steps <= 2) return new[] { "Off", "On" };
            if (steps == 3) return new[] { "Off", "Low", "High" };
            if (steps == 4) return new[] { "Off", "Low", "Medium", "High" };
            return new[] { "Off" }.Concat(Enumerable.Range(1, steps - 1).Select(i => i.ToString(CultureInfo.InvariantCulture))).ToArray();
        }

        void SetSidetone(int pct)
        {
            Page.Write("Sidetone", d => side.SetSidetone(pct), () => { sideSet = pct; if (!side.SidetoneReadable) ShowSidetone(pct, true); });
        }

        public override object Read(IDevice d, bool full)
        {
            var s = new S();
            s.Side = side != null ? side.ReadSidetone() : Reading<int>.Unknown("none");
            s.AutoOff = ao != null ? ao.ReadAutoOff() : Reading<int>.Unknown("none");
            s.Mix = mix != null ? mix.ReadChatMix() : Reading<int>.Unknown("none");
            var mic = side != null ? d.Cap<IMicState>() : null;   // shares the header's status read (cached)
            s.Mic = mic != null ? mic.ReadMicMuted() : Reading<bool>.Unknown("none");
            return s;
        }

        void ShowSidetone(int v, bool fromSession)
        {
            if (commit != null) { commit.Set(v); slider.Opacity = 1; slider.ToolTip = null; }
            // chips: the one nearest to the reported percent (0 is only "Off")
            int best = -1, bestD = int.MaxValue;
            foreach (var c in sideChips)
            {
                int t = (int)c.Tag;
                if ((t > 0) != (v > 0)) continue;
                int dd = Math.Abs(t - v);
                if (dd < bestD) { bestD = dd; best = t; }
            }
            foreach (var c in sideChips) c.IsChecked = (int)c.Tag == best;
            string tip = fromSession ? "Set by Perifericious - the " + KindWord + " can't report this setting" : null;
            if (slider != null) { sideVal.Text = v == 0 ? "Off" : v + "%"; sideVal.ToolTip = tip; }
            else foreach (var c in sideChips) c.ToolTip = (int)c.Tag == best ? tip : null;
            K.SetStatus(sideStatus, null, null);
        }

        public override void Render(object snap)
        {
            var s = (S)snap;
            // A value that could not be read is never shown as a real setting: the control is left alone and marked "?".
            if (side != null)
            {
                if (s.Side.Known) ShowSidetone(s.Side.Value, false);
                else if (sideSet.HasValue) ShowSidetone(sideSet.Value, true);
                else
                {
                    foreach (var c in sideChips) c.IsChecked = false;
                    // no value: say so in words; the slider thumb must not look like a real setting
                    K.SetStatus(sideStatus, "Not reported - pick a level", Why(s.Side.Why, "the sidetone setting"));
                    if (slider != null) { sideVal.Text = ""; slider.Opacity = 0.45; slider.ToolTip = "Not reported - pick a level"; }
                }
                micMuted = s.Mic.Known && s.Mic.Value;
                UpdateHints();
            }
            if (ao != null)
            {
                int? v = s.AutoOff.Known ? s.AutoOff.Value : aoSet;
                foreach (var c in aoChips) c.IsChecked = v.HasValue && (int)c.Tag == v.Value;
                bool shown = v.HasValue && aoChips.Any(c => (int)c.Tag == v.Value);
                if (shown) K.SetStatus(aoStatus, null, null);
                else if (!s.AutoOff.Known) K.SetStatus(aoStatus, "Not reported - pick one", Why(s.AutoOff.Why, "the auto power-off setting"));
                else K.SetStatus(aoStatus, "Set to " + s.AutoOff.Value + " min on the " + KindWord, "A value Perifericious doesn't offer");
                if (!s.AutoOff.Known && aoSet.HasValue)
                    foreach (var c in aoChips) if ((int)c.Tag == aoSet.Value) c.ToolTip = "Set by Perifericious - the " + KindWord + " can't report this setting";
            }
            if (mix != null)
            {
                if (!s.Mix.Known) { MarkUnknown(mixText, s.Mix.Why, "the chat mix"); mixMark.Visibility = Visibility.Hidden; return; }
                int v = Math.Max(0, Math.Min(128, s.Mix.Value));
                int chat = (int)Math.Round(v * 100.0 / 128), game = 100 - chat;
                mixLeft.Width = new GridLength(Math.Max(0.001, chat), GridUnitType.Star);
                mixRight.Width = new GridLength(Math.Max(0.001, game), GridUnitType.Star);
                mixMark.Visibility = Visibility.Visible;
                mixText.Text = Math.Abs(v - 64) <= 2 ? "Balanced" : "Game " + game + "%" + K.Dot + "Chat " + chat + "%";
                mixText.ToolTip = null;
            }
        }
    }

    // ======================================================================== backlight (IBrightness)
    sealed class BacklightCard : UiCard
    {
        readonly IBrightness b;
        readonly CheckBox power; readonly TextBlock powerLabel;
        readonly Slider slider; readonly SliderCommit commit; readonly TextBlock val;
        int lastOn;

        public BacklightCard(UiDevicePage p, IDevice d, IBrightness b) : base(p, d, "Backlight")
        {
            this.b = b;
            lastOn = b.MaxBrightness;
            power = K.Switch();
            powerLabel = K.T("", 13, "TextDim"); powerLabel.VerticalAlignment = VerticalAlignment.Center; powerLabel.Margin = new Thickness(0, 0, 10, 0);
            power.Checked += (o, e) => powerLabel.Text = "On"; power.Unchecked += (o, e) => powerLabel.Text = "Off";
            power.Click += (o, e) =>
            {
                int lvl = power.IsChecked == true ? Math.Max(b.MinBrightness + 1, lastOn) : 0;
                Page.Write("Backlight", dv => { b.SetBrightness(lvl); return b.ReadBrightness(); }, r => Show(r.Known ? r : Reading<int>.Of(lvl)));
            };
            var pw = new StackPanel { Orientation = Orientation.Horizontal };
            pw.Children.Add(powerLabel); pw.Children.Add(power);
            bool hasOff = b.MinBrightness == 0;
            if (!hasOff) pw.Visibility = Visibility.Collapsed;
            Panel.Children.Add(K.CardHeader("Backlight", d.Kind == DeviceKind.Keyboard ? "The keyboard's own backlight key changes this too." : null, pw));

            slider = new Slider { Minimum = b.MinBrightness, Maximum = b.MaxBrightness, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 1, VerticalAlignment = VerticalAlignment.Center };
            val = K.ValueText(K.ValueCol);
            slider.ValueChanged += (o, e) => { val.Text = Level((int)slider.Value); val.ToolTip = null; };
            commit = new SliderCommit(slider, v =>
            {
                int lvl = (int)Math.Round(v);
                Page.Write("Brightness", dv => b.SetBrightness(lvl), () => { if (lvl > 0) lastOn = lvl; SetPower(lvl > 0); });
            });
            Panel.Children.Add(K.Row("Brightness", null, K.SliderRow(slider, val)));
        }

        void SetPower(bool on) { bool old = Page.Rendering; Page.Rendering = true; try { power.IsChecked = on; powerLabel.Text = on ? "On" : "Off"; } finally { Page.Rendering = old; } }

        void Show(Reading<int> r)
        {
            if (!r.Known) { MarkUnknown(val, r.Why, "the brightness"); power.IsChecked = null; powerLabel.Text = "?"; return; }
            int v = r.Value;
            if (v > 0) lastOn = v;
            SetPower(v > 0);
            commit.Set(v);
            val.Text = Level(v);
        }

        /// <summary>"6 of 9" for a few hardware steps, a percent for a fine scale.</summary>
        string Level(int v)
        {
            int max = b.MaxBrightness;
            if (max <= 20) return v.ToString(CultureInfo.InvariantCulture) + " of " + max.ToString(CultureInfo.InvariantCulture);
            return Math.Round(100.0 * v / Math.Max(1, max)).ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        public override object Read(IDevice d, bool full) { return b.ReadBrightness(); }
        public override void Render(object snap) { Show((Reading<int>)snap); }
    }

    // ======================================================================== per-key profiles + effects (IPerKeyEffects)
    sealed class ProfileCard : UiCard
    {
        readonly IPerKeyEffects fx;
        readonly List<RadioButton> chips = new List<RadioButton>();
        readonly TextBlock desc;
        public PerKeyEffectCard Effects;
        public int Profile;
        volatile int lastDescribed = -1;

        sealed class S { public Reading<int> Profile; public string Desc; public PerKeyProfileInfo Info; }

        public ProfileCard(UiDevicePage p, IDevice d, IPerKeyEffects fx) : base(p, d, "Profile")
        {
            this.fx = fx;
            Profile = fx.MinProfile;
            int n = fx.MaxProfile - fx.MinProfile + 1;
            Panel.Children.Add(K.CardHeader("Profile", Number(n) + " lighting presets stored in the " + KindWord + ".", null));
            var w = K.Wrap();
            for (int i = fx.MinProfile; i <= fx.MaxProfile; i++)
            {
                var c = K.Chip(i.ToString(CultureInfo.InvariantCulture), "prof" + GetHashCode(), i);
                int pp = i;
                c.Checked += (o, e) =>
                {
                    if (Rendering) return;
                    Page.Write("Profile", dv => { fx.SetProfile(pp); return Describe(dv, pp); }, s =>
                    {
                        Profile = pp; lastDescribed = pp;
                        ShowDesc(pp, s);
                        if (Effects != null) Effects.OnProfile(pp, s.Info);
                        Page.Refresh(false);
                    });
                };
                chips.Add(c); w.Children.Add(c);
            }
            // what the active profile shows, right under its chips (same columns as every other card)
            desc = K.T("", K.FsSmall, "TextDim"); desc.Margin = new Thickness(0, 0, 0, K.S1);
            var col = new StackPanel();
            col.Children.Add(w); col.Children.Add(desc);
            Panel.Children.Add(K.Row("Active profile", null, col));
        }

        /// <summary>Worker thread: the profile's effects in words, plus its first effect (the driver's PerKeyProfileInfo).</summary>
        S Describe(IDevice d, int profile)
        {
            var s = new S { Profile = Reading<int>.Of(profile) };
            try { s.Info = fx.ReadProfileInfo(profile); s.Desc = s.Info != null ? s.Info.Description : fx.DescribeProfile(profile); }
            catch (DeviceException) { s.Desc = null; }
            return s;
        }

        public override object Read(IDevice d, bool full)
        {
            var r = fx.ReadProfile();
            if (r.Known && (full || r.Value != lastDescribed)) { var s = Describe(d, r.Value); return s; }
            return new S { Profile = r };
        }

        void ShowDesc(int p, S s)
        {
            if (s.Desc != null) desc.Text = "Profile " + p + ": " + s.Desc;
        }

        public override void Render(object snap)
        {
            var s = (S)snap;
            if (!s.Profile.Known)
            {
                foreach (var c in chips) c.IsChecked = false;
                desc.Text = "Couldn't read the active profile (" + s.Profile.Why + ")";
                return;
            }
            Profile = s.Profile.Value;
            foreach (var c in chips) c.IsChecked = (int)c.Tag == Profile;
            if (s.Desc != null) { lastDescribed = Profile; ShowDesc(Profile, s); }
            if (Effects != null) Effects.OnProfile(Profile, s.Desc != null ? s.Info : null);
        }

        public void ShowDescription(int p, string d) { desc.Text = "Profile " + p + ": " + d; lastDescribed = p; }
    }

    sealed class PerKeyEffectCard : UiCard
    {
        readonly IPerKeyEffects fx;
        readonly ProfileCard prof;
        readonly List<RadioButton> effectChips = new List<RadioButton>();
        readonly List<RadioButton> speedChips = new List<RadioButton>();
        readonly List<RadioButton> swatches = new List<RadioButton>();
        readonly RadioButton randomChip;
        readonly FrameworkElement speedRow, colorRow;
        readonly Button applyBtn, undoBtn;
        readonly TextBox hexBox; readonly Grid hexHost;
        readonly Dictionary<int, byte[]> backups = new Dictionary<int, byte[]>();   // profile -> original effect bytes (this session)
        string kind;
        int speed;
        Color? color;

        public PerKeyEffectCard(UiDevicePage p, IDevice d, IPerKeyEffects fx, ProfileCard prof) : base(p, d, "Effect")
        {
            this.fx = fx; this.prof = prof;
            prof.Effects = this;
            Color c0;
            color = K.TryParseHex(UiSettings.Get(SettingKey, null), out c0) ? c0 : Colors.White;
            var names = fx.EffectNames ?? new string[0];
            kind = names.FirstOrDefault(n => IsStatic(n)) ?? names.FirstOrDefault() ?? "Static";
            speed = Math.Max(fx.MinSpeed, Math.Min(fx.MaxSpeed, 2));

            applyBtn = K.Btn("Apply", "AccentBtn", (o, e) => ApplyEffect());
            undoBtn = K.Btn("Restore original", null, (o, e) => RestoreOriginal());
            undoBtn.Margin = new Thickness(0, 0, 8, 0); undoBtn.Visibility = Visibility.Collapsed;
            undoBtn.ToolTip = "Puts back this profile's lighting exactly as it was before Perifericious changed it";
            var eb = new StackPanel { Orientation = Orientation.Horizontal };
            eb.Children.Add(undoBtn); eb.Children.Add(applyBtn);
            Panel.Children.Add(K.CardHeader("Effect", "Replaces the active profile's lighting with one whole-" + KindWord + " effect. The original is kept so you can restore it.", eb));

            var echips = K.Wrap();
            foreach (var n in names)
            {
                var c = K.Chip(K.Words(n), "fx" + GetHashCode(), n);
                c.Checked += (o, e) => { if (!Rendering) { kind = (string)((RadioButton)o).Tag; SyncUi(); } };
                effectChips.Add(c); echips.Children.Add(c);
            }
            Panel.Children.Add(K.Row("Effect", null, echips));

            var schips = K.Wrap();
            for (int sp = fx.MinSpeed; sp <= fx.MaxSpeed; sp++)
            {
                var c = K.Chip(sp.ToString(CultureInfo.InvariantCulture), "fxs" + GetHashCode(), sp);
                c.Checked += (o, e) => { if (!Rendering) speed = (int)((RadioButton)o).Tag; };
                speedChips.Add(c); schips.Children.Add(c);
            }
            speedRow = K.Row("Speed", null, schips);
            Panel.Children.Add(speedRow);

            var colCol = new StackPanel();
            var pal = K.Wrap();
            // "Random" first: when it is the active choice it is the first thing read
            randomChip = K.Chip("Random", "fxc" + GetHashCode(), null);
            randomChip.Margin = new Thickness(0, 0, 8, 4);
            randomChip.Checked += (o, e) => { if (!Rendering) { color = null; SyncUi(); } };
            pal.Children.Add(randomChip);
            for (int i = 0; i < K.Palette.Length; i++)
            {
                var sw = K.Swatch(K.Palette[i], "fxc" + GetHashCode(), K.PaletteNames[i]);
                sw.Checked += (o, e) => { if (!Rendering) { color = (Color)((RadioButton)o).Tag; SyncUi(); } };
                swatches.Add(sw);
            }
            AddSwatchRows(pal, swatches);
            colCol.Children.Add(pal);
            hexHost = K.HexBox(out hexBox);
            colCol.Children.Add(hexHost);
            hexBox.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter) ApplyHex(); };
            hexBox.LostKeyboardFocus += (o, e) => ApplyHex();
            customBtn = CustomColorButton(() => { customOpen = !customOpen; SyncUi(); });
            pal.Children.Add(customBtn);
            colorRow = K.Row("Color", null, colCol);
            Panel.Children.Add(colorRow);
            SyncUi();
            applyBtn.Content = "Apply to profile " + prof.Profile;
        }

        string SettingKey { get { return Dev.Kind == DeviceKind.Keyboard ? "keyboard.color" : "fx." + UiSettings.Slug(Dev.Model != null ? Dev.Model.Name : "device") + ".color"; } }
        static bool IsStatic(string n) { return string.Equals(n, "Static", StringComparison.OrdinalIgnoreCase); }
        static bool UsesColour(string n) { return n == null || n.IndexOf("Rainbow", StringComparison.OrdinalIgnoreCase) < 0; }
        Button customBtn;
        bool customOpen;

        /// <summary>Profile shown/changed: button label, undo button, and (when the effects are known) preselect the first one.</summary>
        public void OnProfile(int p, PerKeyProfileInfo info)
        {
            applyBtn.Content = "Apply to profile " + p;
            SyncUndo();
            if (info == null || info.FirstEffect == null) return;
            if (!effectChips.Any(c => (string)c.Tag == info.FirstEffect)) return;
            kind = info.FirstEffect;
            if (info.FirstSpeed >= fx.MinSpeed && info.FirstSpeed <= fx.MaxSpeed) speed = info.FirstSpeed;
            if (info.FirstColor == null) { if (!IsStatic(kind)) color = null; }
            else if (info.FirstColor.Value != Colors.Transparent) color = info.FirstColor;
            SyncUi();
        }

        void ApplyHex()
        {
            Color c;
            if (K.TryParseHex(hexBox.Text, out c)) color = c;
            SyncUi();
        }

        void SyncUi()
        {
            bool old = Page.Rendering;
            Page.Rendering = true;
            try
            {
                foreach (var c in effectChips) c.IsChecked = (string)c.Tag == kind;
                foreach (var c in speedChips) c.IsChecked = (int)c.Tag == speed;
                bool st = IsStatic(kind);
                speedRow.Visibility = st || fx.MaxSpeed <= fx.MinSpeed ? Visibility.Collapsed : Visibility.Visible;
                colorRow.Visibility = UsesColour(kind) ? Visibility.Visible : Visibility.Collapsed;
                randomChip.Visibility = st ? Visibility.Collapsed : Visibility.Visible;
                if (st && color == null) color = Colors.White;
                foreach (var s in swatches) s.IsChecked = color.HasValue && (Color)s.Tag == color.Value;
                randomChip.IsChecked = !color.HasValue;
                // the code box only on request ("Custom..."), or when the colour is not one of the swatches
                bool offPalette = color.HasValue && !swatches.Any(s => (Color)s.Tag == color.Value);
                hexHost.Visibility = color.HasValue && (customOpen || offPalette) ? Visibility.Visible : Visibility.Collapsed;
                customBtn.Visibility = color.HasValue ? Visibility.Visible : Visibility.Collapsed;
                if (!hexBox.IsKeyboardFocused) hexBox.Text = color.HasValue ? K.Hex(color.Value) : "";
            }
            finally { Page.Rendering = old; }
        }

        // Applying an effect replaces the whole effect list stored in the active profile. Before the first write to a profile in
        // this session its original bytes are captured, so "Restore original" can put them back.
        sealed class Original { public int Profile; public byte[] Raw; public PerKeyProfileInfo Info; public string Desc; }
        sealed class Applied { public int Profile; public string Desc; }

        void ApplyEffect()
        {
            int shown = prof.Profile;
            bool have;
            lock (backups) have = backups.ContainsKey(shown);
            if (have) { DoApply(shown); return; }
            // First write to this profile in this session: read and keep its original description first.
            applyBtn.IsEnabled = false;
            Page.Write("Effect", d =>
            {
                var r = fx.ReadProfile();
                if (!r.Known) throw new DeviceException("Couldn't read the active profile - nothing was applied");
                var o = new Original { Profile = r.Value, Raw = fx.ReadProfileRaw(r.Value) };
                o.Info = o.Raw != null ? fx.ParseProfileRaw(o.Raw) : null;
                try { o.Desc = o.Info != null ? o.Info.Description : fx.DescribeProfile(r.Value); } catch (DeviceException) { o.Desc = "unknown effects"; }
                return o;
            }, o =>
            {
                prof.Profile = o.Profile;
                bool restorable = o.Raw != null && fx.CanRestore(o.Raw);
                if (restorable)
                {
                    lock (backups) backups[o.Profile] = o.Raw;
                    SyncUndo();
                    if (o.Info != null && o.Info.Layers > 1)
                    {
                        UiMainWindow.Ask("Replace profile " + o.Profile + "'s lighting?",
                            "This profile has " + o.Info.Layers + " lighting layers (" + o.Desc + "). " +
                            "Applying replaces all of them with one whole-" + KindWord + " effect, stored in the " + KindWord + ".\n\n" +
                            "Perifericious keeps a copy first, so \"Restore original\" can put it back while the app is open.",
                            "Replace", () => DoApply(o.Profile));
                        return;
                    }
                    DoApply(o.Profile);
                    return;
                }
                UiMainWindow.Ask("Replace profile " + o.Profile + "'s lighting?",
                    "Profile " + o.Profile + " currently has: " + o.Desc + ".\n\n" +
                    "Applying replaces it with one whole-" + KindWord + " effect, stored in the " + KindWord + ". " +
                    (o.Raw == null ? "Perifericious couldn't read a copy of it first" : "This profile holds extra data Perifericious can't copy exactly") +
                    ", so this can't be undone from here (the vendor's own app can reset it).",
                    "Replace anyway", () => DoApply(o.Profile));
            }, () => applyBtn.IsEnabled = true);
        }

        void DoApply(int expect)
        {
            string k = kind; int sp = speed; Color? c = color;
            if (IsStatic(k) && !c.HasValue) c = Colors.White;
            if (c.HasValue) UiSettings.Set(SettingKey, K.Hex(c.Value));
            applyBtn.IsEnabled = false;
            Page.Write("Effect", d =>
            {
                var r = fx.ReadProfile();
                if (!r.Known) throw new DeviceException("Couldn't read the active profile - nothing was applied");
                if (r.Value != expect) throw new DeviceException("The active profile changed to " + r.Value + " - nothing was applied. Press Apply again.");
                if (IsStatic(k)) fx.SetStaticColor(c.Value);
                else fx.SetEffect(k, UsesColour(k) ? c : null, sp);
                var a = new Applied { Profile = r.Value };
                try { a.Desc = fx.DescribeProfile(r.Value); }
                catch (DeviceException) { }
                return a;
            }, a =>
            {
                prof.Profile = a.Profile;
                if (a.Desc != null) prof.ShowDescription(a.Profile, a.Desc);
                SyncUndo();
            }, () => applyBtn.IsEnabled = true);
        }

        void RestoreOriginal()
        {
            int p = prof.Profile;
            byte[] raw;
            lock (backups) { if (!backups.TryGetValue(p, out raw)) return; }
            undoBtn.IsEnabled = false;
            Page.Write("Restore", d =>
            {
                var r = fx.ReadProfile();
                if (!r.Known || r.Value != p) throw new DeviceException("The active profile changed - pick profile " + p + " first");
                fx.RestoreProfileRaw(raw);
                PerKeyProfileInfo t = null;
                try { t = fx.ReadProfileInfo(p); } catch (DeviceException) { }
                return Tuple.Create(t, t != null ? t.Description : "restored");
            }, res =>
            {
                lock (backups) backups.Remove(p);
                prof.ShowDescription(p, res.Item2);
                OnProfile(p, res.Item1);
                SyncUndo();
                Page.ShowMessage("Profile " + p + "'s original lighting is back.", false);
            }, () => undoBtn.IsEnabled = true);
        }

        void SyncUndo()
        {
            bool has;
            lock (backups) has = backups.ContainsKey(prof.Profile);
            undoBtn.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    // ======================================================================== zone lighting (IZoneLighting)
    sealed class LightingCard : UiCard
    {
        readonly IZoneLighting L;
        readonly string[] zones;
        readonly Color[] cols;
        int bright, zone = -1;            // -1 = all zones
        bool lightSet;                    // false until a colour is known (written by Perifericious or read back)
        readonly string prefix, legacy;
        readonly List<RadioButton> swatches = new List<RadioButton>();
        readonly List<RadioButton> onOffChips = new List<RadioButton>();
        readonly List<RadioButton> brightChips = new List<RadioButton>();   // devices with a few hardware levels (BrightnessLevels)
        TextBox hexBox; FrameworkElement hexHost; bool customOpen; Slider brightSlider; SliderCommit brightCommit; TextBlock brightVal;
        TextBlock prevCap;
        List<Shape>[] lit, halos;         // preview: per zone, the parts lit in its colour and the soft glows behind them
        readonly DispatcherTimer timer;

        public LightingCard(UiDevicePage p, IDevice d, IZoneLighting l) : base(p, d, "Lighting")
        {
            L = l;
            zones = l.Zones;
            cols = new Color[zones.Length];
            prefix = "light." + UiSettings.Slug((d.Model != null ? d.Model.Vendor + " " + d.Model.Name : "device"));
            legacy = d.Kind == DeviceKind.Headset ? "headset" : null;   // settings keys of the earlier single-headset UI
            string first = Setting(0);
            lightSet = first != null;
            for (int i = 0; i < zones.Length; i++) cols[i] = ParseOr(Setting(i), Colors.White);
            int b0;
            bright = int.TryParse(Get(".brightness", null), out b0) ? Math.Max(0, Math.Min(100, b0)) : 60;
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            timer.Tick += (o, e) => { timer.Stop(); Push(); };

            Button hw = null;
            if (l.CanReleaseLighting)   // only where the device really has a mode to hand back to
            {
                hw = K.Btn("Let " + KindWord + " control lighting", null, (o, e) =>
                    Page.Write("Hardware mode", dv => L.ReleaseLighting(), () => { Page.ShowMessage("The " + KindWord + " is back in control of its own lighting.", false); Page.Refresh(false); }));
                hw.ToolTip = "Switches the " + KindWord + " back to hardware mode, so it uses the lighting stored on it.";
            }
            string desc = d.Kind == DeviceKind.Headset ? "Applies instantly and stays after you close Perifericious, until the headset is turned off."
                        : d.Kind == DeviceKind.Mouse ? "Applies instantly. Not stored on the mouse: it can return to its own lighting after sleep."
                        : "Applies instantly.";
            if (!l.LightingReadable && !l.OnOffOnly) desc += " The " + KindWord + " can't report its colors, so the preview shows what Perifericious last set.";
            Panel.Children.Add(K.CardHeader("Lighting", desc, hw));

            if (l.OnOffOnly) BuildOnOff();
            else BuildColours();
            if (!l.LightingVerified && d.Model != null && d.Model.VerifiedOnHardware && !d.IsDemo)
            {
                var n = K.T("This lighting control has not been tested on this model's hardware yet.", 12, "TextFaint");
                n.Margin = new Thickness(0, K.S3, 0, 0);
                Panel.Children.Add(n);
            }
        }

        string Get(string suffix, string def)
        {
            string v = UiSettings.Get(prefix + suffix, null);
            if (v == null && legacy != null) v = UiSettings.Get(legacy + suffix, null);
            return v ?? def;
        }

        /// <summary>Short chip text for a zone (the row is already labelled "Zone"): "Zone 1 (left)" -> "1 Left", "Zone 2" -> "2".
        /// Other names stay as they are.</summary>
        static string ZoneChipText(string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(name ?? "", @"^Zone (\d+)(?: \((\w+)\))?$");
            if (!m.Success) return name;
            string side = m.Groups[2].Value;
            return m.Groups[1].Value + (side.Length > 0 ? " " + char.ToUpperInvariant(side[0]) + side.Substring(1) : "");
        }

        string Setting(int i) { return Get("." + UiSettings.Slug(zones[i]), null); }

        static Color ParseOr(string s, Color def) { Color c; return K.TryParseHex(s, out c) ? c : def; }

        /// <summary>Current zone colours (what the preview shows), for the effects card.</summary>
        public Color[] ZoneColors { get { return (Color[])cols.Clone(); } }
        /// <summary>Brightness chosen here (0-100), for the effects card (one brightness control per device page).</summary>
        public int Brightness { get { return bright; } }

        void BuildOnOff()
        {
            var w = K.Wrap();
            foreach (var on in new[] { true, false })
            {
                var c = K.Chip(on ? "On" : "Off", "lonoff" + GetHashCode(), on);
                c.MinWidth = 52;
                bool v = on;
                c.Checked += (o, e) =>
                {
                    if (Rendering) return;
                    var colors = zones.Select(z => v ? Colors.White : Colors.Black).ToArray();
                    Page.Write("Lighting", dv => L.SetZones(colors, v ? 100 : 0), null);
                };
                onOffChips.Add(c); w.Children.Add(c);
            }
            var note = K.T("This " + KindWord + " only switches its lights on or off.", 12, "TextFaint");
            note.VerticalAlignment = VerticalAlignment.Center; note.Margin = new Thickness(6, 0, 0, 6);
            w.Children.Add(note);
            Panel.Children.Add(K.Row("Lights", null, w));
        }

        void BuildColours()
        {
            // controls first (same label column as every other card), preview on the right; in a narrow card the
            // preview moves above the controls so the swatches and chips keep their room
            var lg = new Grid();
            lg.ColumnDefinitions.Add(new ColumnDefinition());
            lg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            lg.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var prev = BuildPreview();
            lg.Children.Add(prev);
            var ctl = new StackPanel();
            lg.Children.Add(ctl);
            Action<double> place = w =>
            {
                bool narrow = w > 0 && w < 640;
                Grid.SetRow(prev, 0); Grid.SetColumn(prev, narrow ? 0 : 1);
                Grid.SetRow(ctl, narrow ? 1 : 0); Grid.SetColumn(ctl, 0); Grid.SetColumnSpan(ctl, narrow ? 2 : 1);
                prev.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
                prev.Margin = narrow ? new Thickness(K.LabelNow, 0, 0, K.S4) : new Thickness(K.S4, 0, 0, 0);
            };
            place(0);
            lg.SizeChanged += (o, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) place(e.NewSize.Width); };

            if (zones.Length > 1)
            {
                var zw = K.Wrap();
                var all = K.Chip(zones.Length == 2 ? "Both" : "All", "zone" + GetHashCode(), -1);
                all.IsChecked = true;
                all.Checked += (o, e) => { zone = -1; SyncSwatches(); };
                zw.Children.Add(all);
                for (int i = 0; i < zones.Length; i++)
                {
                    var c = K.Chip(ZoneChipText(zones[i]), "zone" + GetHashCode(), i);
                    c.ToolTip = zones[i]; System.Windows.Automation.AutomationProperties.SetName(c, zones[i]);
                    int zi = i;
                    c.Checked += (o, e) => { zone = zi; SyncSwatches(); };
                    zw.Children.Add(c);
                }
                ctl.Children.Add(K.Row("Zone", null, zw));
            }

            var colCol = new StackPanel();
            var pal = K.Wrap();
            for (int i = 0; i < K.Palette.Length; i++)
            {
                var sw = K.Swatch(K.Palette[i], "lcol" + GetHashCode(), K.PaletteNames[i]);
                sw.Checked += (o, e) => { if (!Rendering) SetZoneColor((Color)((RadioButton)o).Tag); };
                swatches.Add(sw);
            }
            AddSwatchRows(pal, swatches);
            pal.Children.Add(CustomColorButton(() => { customOpen = !customOpen; SyncSwatches(); if (customOpen) hexBox.Focus(); }));
            colCol.Children.Add(pal);
            // code box on its own line (only after "Custom...", or for a colour that is not a swatch)
            hexHost = K.HexBox(out hexBox);
            colCol.Children.Add(hexHost);
            hexBox.KeyDown += (o, e) => { if (e.Key == System.Windows.Input.Key.Enter) ApplyHex(); };
            hexBox.LostKeyboardFocus += (o, e) => ApplyHex();
            ctl.Children.Add(K.Row("Color", null, colCol));

            int levels = L.BrightnessLevels;
            if (levels >= 2 && levels <= 10)
            {
                // the hardware has only a few levels (Legion 4-zone: low / high): chips, not a 0-100 slider that pretends
                // more. "Off" is the first chip (no separate "Lights off" button).
                var bw = K.Wrap();
                var offChip = K.Chip("Off", "lbr" + GetHashCode(), 0);
                offChip.MinWidth = 52;
                offChip.Checked += (o, e) => { if (Rendering) return; bright = 0; UpdatePreview(); Queue(); };
                brightChips.Add(offChip); bw.Children.Add(offChip);
                for (int i = 1; i <= levels; i++)
                {
                    int v = LevelValue(i, levels);
                    var c = K.Chip(levels == 2 ? (i == 1 ? "Low" : "High") : i.ToString(CultureInfo.InvariantCulture), "lbr" + GetHashCode(), v);
                    c.MinWidth = 52;
                    c.Checked += (o, e) => { if (Rendering) return; bright = (int)((RadioButton)o).Tag; UpdatePreview(); Queue(); };
                    brightChips.Add(c); bw.Children.Add(c);
                }
                if (bright > 0) bright = Snap(bright);
                ctl.Children.Add(K.Row("Brightness", null, bw));
                ShowBright(bright);
            }
            else
            {
                brightSlider = new Slider { Minimum = 0, Maximum = 100, SmallChange = 5, LargeChange = 10, Value = bright, VerticalAlignment = VerticalAlignment.Center };
                brightVal = K.ValueText(K.ValueCol); brightVal.Text = BrightText(bright);
                brightSlider.ValueChanged += (o, e) => { bright = (int)Math.Round(brightSlider.Value); brightVal.Text = BrightText(bright); UpdatePreview(); };
                brightCommit = new SliderCommit(brightSlider, v => Queue());
                brightSlider.ToolTip = "0 turns the lights off";
                ctl.Children.Add(K.Row("Brightness", null, K.SliderRow(brightSlider, brightVal)));
            }
            Panel.Children.Add(lg);
            SyncSwatches();
            UpdatePreview();
        }

        static int LevelValue(int i, int levels) { return (int)Math.Round(100.0 * i / levels); }
        static string BrightText(int v) { return v <= 0 ? "Off" : v + "%"; }

        /// <summary>The level value a brightness 1-100 lands on (the driver maps the same way: 1-50 low, 51-100 high for 2 levels).</summary>
        int Snap(int v)
        {
            int n = L.BrightnessLevels;
            if (v <= 0 || n < 2) return v;
            return LevelValue(Math.Max(1, Math.Min(n, (int)Math.Ceiling(v * n / 100.0))), n);
        }

        void ShowBright(int v)
        {
            bool old = Page.Rendering;
            Page.Rendering = true;
            try
            {
                if (brightCommit != null) { brightCommit.Set(v); brightVal.Text = BrightText(v); }
                foreach (var c in brightChips) c.IsChecked = (int)c.Tag == (v > 0 ? Snap(v) : 0);
            }
            finally { Page.Rendering = old; }
        }

        /// <summary>Preview "stage": a small drawing of the device (ear cup, mouse, keyboard, or one block per zone) whose
        /// lit parts take the zone colours, with a soft radial glow behind each. Static shapes only (no effects).</summary>
        FrameworkElement BuildPreview()
        {
            lit = new List<Shape>[zones.Length]; halos = new List<Shape>[zones.Length];
            for (int i = 0; i < zones.Length; i++) { lit[i] = new List<Shape>(); halos[i] = new List<Shape>(); }
            FrameworkElement art;
            if (Dev.Kind == DeviceKind.Headset && zones.Length <= 3) art = HeadsetArt();
            else if (Dev.Kind == DeviceKind.Mouse && zones.Length <= 4) art = MouseArt();
            else if (Dev.Kind == DeviceKind.Keyboard && zones.Length <= 8) art = KeyboardArt();
            else art = BlocksArt();
            art.HorizontalAlignment = HorizontalAlignment.Center;
            var stage = new Border { CornerRadius = new CornerRadius(K.S3), BorderThickness = new Thickness(1), Padding = new Thickness(K.S3, K.S4, K.S3, K.S3), MinWidth = 128, VerticalAlignment = VerticalAlignment.Top };
            stage.SetResourceReference(Border.BackgroundProperty, "Control");
            stage.SetResourceReference(Border.BorderBrushProperty, "Stroke");
            var sp = new StackPanel();
            sp.Children.Add(art);
            prevCap = K.T("", K.FsCaption, "TextFaint", FontWeights.SemiBold);
            prevCap.HorizontalAlignment = HorizontalAlignment.Center; prevCap.TextAlignment = TextAlignment.Center; prevCap.Margin = new Thickness(0, K.S3, 0, 0);
            sp.Children.Add(prevCap);
            stage.Child = sp;
            // colours are mixed against the theme: repaint on a theme switch while the page is on screen
            Action repaint = UpdatePreview;
            stage.Loaded += (o, e) => { UiTheme.Changed -= repaint; UiTheme.Changed += repaint; UpdatePreview(); };
            stage.Unloaded += (o, e) => UiTheme.Changed -= repaint;
            return stage;
        }

        /// <summary>Registers a shape lit in a zone's colour (tooltip = zone name).</summary>
        T Lit<T>(T s, int zone) where T : Shape
        {
            s.StrokeThickness = 1;
            s.SetResourceReference(Shape.StrokeProperty, "Stroke");
            if (zone < lit.Length) { lit[zone].Add(s); s.ToolTip = zones[zone]; }
            return s;
        }

        Ellipse Halo(int zone, double w, double h)
        {
            var e = new Ellipse { Width = w, Height = h, IsHitTestVisible = false };
            if (zone < halos.Length) halos[zone].Add(e);
            return e;
        }

        static T Place<T>(T e, VerticalAlignment v, Thickness m) where T : FrameworkElement
        {
            e.VerticalAlignment = v; e.HorizontalAlignment = HorizontalAlignment.Center; e.Margin = m;
            return e;
        }

        static Shape Outline(Shape s, string fill)
        {
            s.StrokeThickness = 2;
            s.SetResourceReference(Shape.StrokeProperty, "StrokeStrong");
            if (fill != null) s.SetResourceReference(Shape.FillProperty, fill);
            return s;
        }

        /// <summary>Ear cup on a headband stub: zone 1 = round logo, zone 2 = strip under it, zone 3 = small indicator.</summary>
        FrameworkElement HeadsetArt()
        {
            var g = new Grid { Width = 100, Height = 118 };
            var band = new Border { Width = 52, Height = 20, CornerRadius = new CornerRadius(11, 11, 0, 0), BorderThickness = new Thickness(3, 3, 3, 0) };
            band.SetResourceReference(Border.BorderBrushProperty, "StrokeStrong");
            g.Children.Add(Place(band, VerticalAlignment.Top, new Thickness(0)));
            var cup = new Grid { Width = 88, Height = 104 };
            cup.Children.Add(Outline(new Ellipse(), "Card"));
            cup.Children.Add(Place(Halo(0, 78, 78), VerticalAlignment.Center, new Thickness(0, 0, 0, 10)));
            if (zones.Length > 1) cup.Children.Add(Place(Halo(1, 72, 28), VerticalAlignment.Bottom, new Thickness(0, 0, 0, 10)));
            if (zones.Length > 2) cup.Children.Add(Place(Halo(2, 24, 24), VerticalAlignment.Top, new Thickness(0, 7, 0, 0)));
            cup.Children.Add(Place(Lit(new Ellipse { Width = 30, Height = 30 }, 0), VerticalAlignment.Center, new Thickness(0, 0, 0, 10)));
            if (zones.Length > 1) cup.Children.Add(Place(Lit(new Rectangle { Width = 40, Height = 7, RadiusX = 3.5, RadiusY = 3.5 }, 1), VerticalAlignment.Bottom, new Thickness(0, 0, 0, 20)));
            if (zones.Length > 2) cup.Children.Add(Place(Lit(new Ellipse { Width = 9, Height = 9 }, 2), VerticalAlignment.Top, new Thickness(0, 14, 0, 0)));
            g.Children.Add(Place(cup, VerticalAlignment.Bottom, new Thickness(0)));
            return g;
        }

        /// <summary>Top view of a mouse: zones named "Logo" light the palm logo, "Left side"/"Right side" the side strips,
        /// anything else ("Primary") a strip under the buttons.</summary>
        FrameworkElement MouseArt()
        {
            var g = new Grid { Width = 72, Height = 116 };
            var body = new Border { CornerRadius = new CornerRadius(34, 34, 30, 30), BorderThickness = new Thickness(2) };
            body.SetResourceReference(Border.BackgroundProperty, "Card");
            body.SetResourceReference(Border.BorderBrushProperty, "StrokeStrong");
            g.Children.Add(body);
            var split = new Rectangle { Width = 2, Height = 40 }; split.SetResourceReference(Shape.FillProperty, "StrokeStrong");
            g.Children.Add(Place(split, VerticalAlignment.Top, new Thickness(0, 2, 0, 0)));
            var across = new Rectangle { Height = 2, Width = 62 }; across.SetResourceReference(Shape.FillProperty, "StrokeStrong");
            g.Children.Add(Place(across, VerticalAlignment.Top, new Thickness(0, 42, 0, 0)));
            var wheel = new Rectangle { Width = 8, Height = 16, RadiusX = 4, RadiusY = 4 };
            g.Children.Add(Place(Outline(wheel, "Control"), VerticalAlignment.Top, new Thickness(0, 14, 0, 0)));
            int other = 0;
            for (int i = 0; i < zones.Length; i++)
            {
                string n = zones[i] ?? "";
                if (n.IndexOf("logo", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    g.Children.Add(Place(Halo(i, 46, 46), VerticalAlignment.Top, new Thickness(0, 60, 0, 0)));
                    g.Children.Add(Place(Lit(new Ellipse { Width = 16, Height = 16 }, i), VerticalAlignment.Top, new Thickness(0, 75, 0, 0)));
                }
                else if (n.IndexOf("left", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("right", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    bool left = n.IndexOf("left", StringComparison.OrdinalIgnoreCase) >= 0;
                    var strip = Lit(new Rectangle { Width = 5, Height = 40, RadiusX = 2.5, RadiusY = 2.5 }, i);
                    strip.VerticalAlignment = VerticalAlignment.Top; strip.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
                    strip.Margin = left ? new Thickness(7, 52, 0, 0) : new Thickness(0, 52, 7, 0);
                    g.Children.Add(strip);
                }
                else
                {
                    double y = 50 + 10 * other++;
                    g.Children.Add(Place(Halo(i, 66, 26), VerticalAlignment.Top, new Thickness(0, y - 10, 0, 0)));
                    g.Children.Add(Place(Lit(new Rectangle { Width = 36, Height = 6, RadiusX = 3, RadiusY = 3 }, i), VerticalAlignment.Top, new Thickness(0, y, 0, 0)));
                }
            }
            return g;
        }

        /// <summary>A small keyboard: one block of keys per zone, left to right, each with a glow behind it.</summary>
        FrameworkElement KeyboardArt()
        {
            int n = zones.Length, per = Math.Max(2, 12 / n);
            var frame = new Border { CornerRadius = new CornerRadius(K.RSmall), BorderThickness = new Thickness(2), Padding = new Thickness(5) };
            frame.SetResourceReference(Border.BackgroundProperty, "Card");
            frame.SetResourceReference(Border.BorderBrushProperty, "StrokeStrong");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            for (int z = 0; z < n; z++)
            {
                var zg = new Grid();
                var h = Halo(z, double.NaN, double.NaN); h.Margin = new Thickness(-4); zg.Children.Add(h);
                var keys = new StackPanel();
                for (int r = 0; r < 4; r++)
                {
                    var kr = new StackPanel { Orientation = Orientation.Horizontal };
                    // three rows of keys, then a row of wide keys (the space bar row)
                    int count = r == 3 ? Math.Max(1, (per + 1) / 2) : per;
                    double w = r == 3 ? per * 10.0 / count - 2 : 8;
                    for (int k = 0; k < count; k++)
                        kr.Children.Add(Lit(new Rectangle { Width = w, Height = 8, RadiusX = 2, RadiusY = 2, Margin = new Thickness(1) }, z));
                    keys.Children.Add(kr);
                }
                zg.Children.Add(keys);
                row.Children.Add(zg);
            }
            frame.Child = row;
            return frame;
        }

        /// <summary>Anything else: one rounded block per zone (side by side for many zones).</summary>
        FrameworkElement BlocksArt()
        {
            bool horiz = zones.Length > 3;
            var row = new StackPanel { Orientation = horiz ? Orientation.Horizontal : Orientation.Vertical };
            for (int i = 0; i < zones.Length; i++)
            {
                var r = Lit(new Rectangle { Width = horiz ? 22 : 96, Height = horiz ? 40 : 18, RadiusX = 5, RadiusY = 5, Margin = new Thickness(3) }, i);
                row.Children.Add(r);
            }
            return row;
        }

        void UpdatePreview()
        {
            if (prevCap == null || lit == null) return;
            prevCap.Text = !lightSet ? "Not set yet" : bright <= 0 ? "Lights off" : "Preview";
            double a = !lightSet || bright <= 0 ? 0.0 : 0.35 + 0.65 * bright / 100.0;
            Color bg = UiTheme.Get("Track");
            for (int z = 0; z < zones.Length && z < lit.Length; z++)
            {
                var fill = new SolidColorBrush(Mix(bg, cols[z], a)); fill.Freeze();
                foreach (var s in lit[z]) s.Fill = fill;
                Brush glow = null;
                if (a > 0)
                {
                    Color c = cols[z];
                    var rg = new RadialGradientBrush(Color.FromArgb((byte)(140 * a), c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B));
                    rg.Freeze(); glow = rg;
                }
                foreach (var h in halos[z]) h.Fill = glow;
            }
        }

        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }

        Color Current { get { return cols[zone < 0 ? 0 : zone]; } }

        void SyncSwatches()
        {
            bool old = Page.Rendering;
            Page.Rendering = true;
            try
            {
                foreach (var s in swatches) s.IsChecked = lightSet && ((Color)s.Tag) == Current;
                if (hexBox != null && !hexBox.IsKeyboardFocused) hexBox.Text = lightSet ? K.Hex(Current) : "";
                bool offPalette = lightSet && !swatches.Any(s => (Color)s.Tag == Current);
                if (hexHost != null) hexHost.Visibility = customOpen || offPalette ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { Page.Rendering = old; }
        }

        void SetZoneColor(Color c)
        {
            lightSet = true;
            for (int i = 0; i < cols.Length; i++) if (zone < 0 || zone == i) cols[i] = c;
            if (bright == 0) { bright = Snap(60); ShowBright(bright); }
            SyncSwatches();
            UpdatePreview();
            Queue();
        }

        void ApplyHex()
        {
            Color c;
            if (K.TryParseHex(hexBox.Text, out c))
            {
                if (c != Current || !lightSet) SetZoneColor(c);
            }
            else hexBox.Text = lightSet ? K.Hex(Current) : "";
        }

        void Queue() { timer.Stop(); timer.Start(); }

        void Push()
        {
            var c = (Color[])cols.Clone(); int br = bright;
            lightSet = true; UpdatePreview();
            for (int i = 0; i < zones.Length; i++) UiSettings.Set(prefix + "." + UiSettings.Slug(zones[i]), K.Hex(c[i]));
            UiSettings.Set(prefix + ".brightness", br.ToString(CultureInfo.InvariantCulture));
            Page.Write("Lighting", d => L.SetZones(c, br), null);
        }

        public override object Read(IDevice d, bool full) { return L.LightingReadable ? (object)L.ReadZones() : null; }

        public override void Render(object snap)
        {
            if (!(snap is Reading<Color[]>)) return;
            var r = (Reading<Color[]>)snap;
            if (!r.Known || r.Value == null) return;
            for (int i = 0; i < cols.Length && i < r.Value.Length; i++) cols[i] = r.Value[i];
            lightSet = true;
            if (L.OnOffOnly) { bool on = r.Value.Any(x => x.R + x.G + x.B > 0); foreach (var c in onOffChips) c.IsChecked = (bool)c.Tag == on; return; }
            SyncSwatches(); UpdatePreview();
        }
    }

    // ======================================================================== zone effects (IZoneEffects, write-only)
    sealed class ZoneEffectsCard : UiCard
    {
        readonly IZoneEffects fx;
        readonly LightingCard lighting;
        readonly List<RadioButton> effChips = new List<RadioButton>(), speedChips = new List<RadioButton>(), levelChips = new List<RadioButton>(), dirChips = new List<RadioButton>();
        readonly FrameworkElement speedRow, dirRow;
        readonly TextBlock last;
        readonly Button apply;
        string effect, dir; int speed, level;

        public ZoneEffectsCard(UiDevicePage p, IDevice d, IZoneEffects fx, LightingCard lighting) : base(p, d, "Effects")
        {
            this.fx = fx; this.lighting = lighting;
            var names = fx.EffectNames ?? new string[0];
            // the keyboard can't say which effect runs: nothing is shown as chosen until the user picks one
            effect = null;
            speed = fx.MinSpeed; level = fx.MaxLevel;
            dir = fx.Directions != null && fx.Directions.Length > 0 ? fx.Directions[0] : null;

            apply = K.Primary("Apply effect", (o, e) => Apply());
            apply.ToolTip = "Pick an effect first";
            var hb = new StackPanel { Orientation = Orientation.Horizontal };
            if (lighting == null)   // otherwise the lighting card above has "Lights off"
            {
                var off = K.IconBtn(G.LightsOff, "Lights off", null, (o, e) => Page.Write("Lights off", dv => fx.LightsOff(), () => Page.Refresh(false)));
                off.Margin = new Thickness(0, 0, 8, 0);
                hb.Children.Add(off);
            }
            hb.Children.Add(apply);
            Panel.Children.Add(K.CardHeader("Effects", "Runs on the " + KindWord + " itself" + (lighting != null ? ", in the zone colors and brightness above" : "") + ".", hb));

            var ew = K.Wrap();
            foreach (var n in names)
            {
                var c = K.Chip(K.Words(n), "zfx" + GetHashCode(), n);
                c.Checked += (o, e) => { if (!Rendering) { effect = (string)((RadioButton)o).Tag; Sync(); } };
                effChips.Add(c); ew.Children.Add(c);
            }
            Panel.Children.Add(K.Row("Effect", null, ew));

            var sw = K.Wrap();
            for (int s = fx.MinSpeed; s <= fx.MaxSpeed; s++)
            {
                var c = K.Chip(s.ToString(CultureInfo.InvariantCulture), "zfs" + GetHashCode(), s);
                c.Checked += (o, e) => { if (!Rendering) speed = (int)((RadioButton)o).Tag; };
                speedChips.Add(c); sw.Children.Add(c);
            }
            speedRow = K.Row("Speed", null, sw);
            Panel.Children.Add(speedRow);

            var lw = K.Wrap();
            int nLevels = fx.MaxLevel - fx.MinLevel + 1;
            for (int l = fx.MinLevel; l <= fx.MaxLevel; l++)
            {
                string label = nLevels == 2 ? (l == fx.MinLevel ? "Low" : "High") : l.ToString(CultureInfo.InvariantCulture);
                var c = K.Chip(label, "zfl" + GetHashCode(), l);
                c.MinWidth = 52;
                c.Checked += (o, e) => { if (!Rendering) level = (int)((RadioButton)o).Tag; };
                levelChips.Add(c); lw.Children.Add(c);
            }
            // with a Lighting card above, its Brightness is the one control (no second Low/High row here)
            if (lighting == null) Panel.Children.Add(K.Row("Brightness", null, lw));

            var dw = K.Wrap();
            foreach (var dn in fx.Directions ?? new string[0])
            {
                var c = K.Chip(K.Words(dn), "zfd" + GetHashCode(), dn);
                c.Checked += (o, e) => { if (!Rendering) dir = (string)((RadioButton)o).Tag; };
                dirChips.Add(c); dw.Children.Add(c);
            }
            dirRow = K.Row("Direction", null, dw);
            Panel.Children.Add(dirRow);

            last = K.Note("", true);
            Panel.Children.Add(last);
            Sync();
        }

        void Sync()
        {
            bool old = Page.Rendering; Page.Rendering = true;
            try
            {
                foreach (var c in effChips) c.IsChecked = (string)c.Tag == effect;
                foreach (var c in speedChips) c.IsChecked = (int)c.Tag == speed;
                foreach (var c in levelChips) c.IsChecked = (int)c.Tag == level;
                foreach (var c in dirChips) c.IsChecked = (string)c.Tag == dir;
                bool st = effect != null && effect.Equals("Static", StringComparison.OrdinalIgnoreCase);
                speedRow.Visibility = effect == null || st ? Visibility.Collapsed : Visibility.Visible;
                apply.IsEnabled = effect != null;
                apply.ToolTip = effect != null ? null : "Pick an effect first";
                dirRow.Visibility = effect != null && effect.IndexOf("Wave", StringComparison.OrdinalIgnoreCase) >= 0 && dirChips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            finally { Page.Rendering = old; }
        }

        void Apply()
        {
            if (effect == null) return;
            string e = effect, dn = effect.IndexOf("Wave", StringComparison.OrdinalIgnoreCase) >= 0 ? dir : null;
            int s = speed, l = level;
            var zc = lighting != null ? lighting.ZoneColors : null;
            if (lighting != null)
            {
                // the lighting card's brightness (0-100, snapped to the hardware levels) -> this card's level range
                int n = fx.MaxLevel - fx.MinLevel + 1, b = lighting.Brightness;
                l = b <= 0 ? fx.MinLevel : fx.MinLevel + Math.Max(0, Math.Min(n - 1, (int)Math.Ceiling(b * n / 100.0) - 1));
            }
            Page.Write("Effect", dv => fx.SetEffect(e, s, l, zc, dn), () => Page.Refresh(false));
        }

        public override object Read(IDevice d, bool full) { return fx.LastSet; }

        public override void Render(object snap)
        {
            var r = (Reading<string>)snap;
            last.Text = r.Known ? Capital(r.Value) + "." : "Pick an effect, then press Apply effect. The " + KindWord + " can't report which one is running.";
            last.ToolTip = r.Known ? null : r.Why;
        }

        static string Capital(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }
    }

    // ======================================================================== DPI
    sealed class DpiCard : UiCard
    {
        readonly IDpi dpi;
        readonly TextBlock big, mn, mx;
        readonly Slider slider; readonly SliderCommit commit;
        readonly WrapPanel presets;
        readonly List<RadioButton> presetChips = new List<RadioButton>();
        volatile int[] choices;
        bool built, presetSilent;

        sealed class S { public int[] Choices; public Reading<int> Dpi; }

        public DpiCard(UiDevicePage p, IDevice d, IDpi dpi) : base(p, d, "Sensitivity")
        {
            this.dpi = dpi;
            Panel.Children.Add(K.CardHeader("Sensitivity", "Not saved to the " + KindWord + ": the DPI button, sleep or a power cycle can bring back the stored value.", null));
            // same label/control columns as every other card: [DPI | big value, presets, slider with its range]
            var col = new StackPanel();
            // the page's one gradient hero number
            var bigRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -6, 0, K.S2) };
            big = K.GradientText("\u2013", K.FsHero, FontWeights.Bold, "WordmarkGradient");
            var unit = K.T("DPI", K.FsBody, "TextDim", FontWeights.SemiBold); unit.VerticalAlignment = VerticalAlignment.Bottom; unit.Margin = new Thickness(K.S2, 0, 0, 7);
            bigRow.Children.Add(big); bigRow.Children.Add(unit);
            col.Children.Add(bigRow);
            presets = K.Wrap(); presets.Margin = new Thickness(0, 0, 0, K.S1);
            col.Children.Add(presets);
            slider = new Slider { Minimum = 200, Maximum = 12000, SmallChange = 50, LargeChange = 400, VerticalAlignment = VerticalAlignment.Center };
            slider.ValueChanged += (o, e) => { big.Text = ((int)Math.Round(slider.Value)).ToString(CultureInfo.InvariantCulture); big.ToolTip = null; };
            commit = new SliderCommit(slider, v => SetDpi((int)Math.Round(v)));
            // the slider ends where every other slider ends: at the value column
            var sg = new Grid { Margin = new Thickness(0, 0, K.ValueCol, 0) };
            var ss = new StackPanel();
            ss.Children.Add(slider);
            var rng = new Grid { Margin = new Thickness(0, 2, 0, 0) };
            mn = K.T("", K.FsCaption, "TextFaint"); mx = K.T("", K.FsCaption, "TextFaint"); mx.HorizontalAlignment = HorizontalAlignment.Right;
            rng.Children.Add(mn); rng.Children.Add(mx);
            ss.Children.Add(rng);
            sg.Children.Add(ss);
            col.Children.Add(sg);
            Panel.Children.Add(K.Row("Speed", "Higher moves faster", col));
        }

        void Build(int[] c)
        {
            built = true;
            if (c == null || c.Length == 0) return;
            slider.Minimum = c[0]; slider.Maximum = c[c.Length - 1];
            if (c.Length > 1)
            {
                int step = c[1] - c[0];
                bool even = step > 0;
                for (int i = 2; i < c.Length && even; i++) if (c[i] - c[i - 1] != step) even = false;
                if (even) { slider.TickFrequency = step; slider.IsSnapToTickEnabled = true; slider.SmallChange = step; }
            }
            mn.Text = c[0].ToString(CultureInfo.InvariantCulture); mx.Text = c[c.Length - 1].ToString(CultureInfo.InvariantCulture);
            foreach (int v in new[] { 400, 800, 1200, 1600, 2400, 3200, 6400 })
            {
                if (!c.Contains(v)) continue;
                var ch = K.Chip(v.ToString(CultureInfo.InvariantCulture), "dpip" + GetHashCode(), v);
                ch.MinWidth = 56;
                int vv = v;
                ch.Checked += (s, e) => { if (!Rendering && !presetSilent) { commit.Set(vv); big.Text = vv.ToString(CultureInfo.InvariantCulture); SetDpi(vv); } };
                presetChips.Add(ch); presets.Children.Add(ch);
            }
        }

        void SyncPresets(int v)
        {
            presetSilent = true;
            try { foreach (var c in presetChips) c.IsChecked = (int)c.Tag == v; }
            finally { presetSilent = false; }
        }

        void SetDpi(int v)
        {
            Page.Write("DPI", d => dpi.SetDpi(v), got => { commit.Set(got); big.Text = got.ToString(CultureInfo.InvariantCulture); SyncPresets(got); });
        }

        public override object Read(IDevice d, bool full)
        {
            var s = new S();
            if (choices == null) { var c = dpi.ReadDpiChoices(); if (c != null && c.Length > 0) { Array.Sort(c); choices = c; } }
            s.Choices = choices;
            s.Dpi = dpi.ReadDpi();
            return s;
        }

        public override void Render(object snap)
        {
            var s = (S)snap;
            if (!built && s.Choices != null) Build(s.Choices);
            if (!s.Dpi.Known)
            {
                big.Text = "\u2013"; big.ToolTip = Why(s.Dpi.Why, "the DPI");
                SyncPresets(-1);
                return;
            }
            commit.Set(s.Dpi.Value);
            big.Text = s.Dpi.Value.ToString(CultureInfo.InvariantCulture); big.ToolTip = null;
            SyncPresets(s.Dpi.Value);
        }
    }

    // ======================================================================== onboard profiles
    sealed class OnboardCard : UiCard
    {
        readonly IOnboardProfiles ob;
        readonly CheckBox sw; readonly TextBlock label, desc;
        /// <summary>Last known mode (null = unknown). The polling-rate card reads this.</summary>
        public bool? On;
        public event Action ModeChanged;

        sealed class S { public Reading<bool> Mode; public Reading<int> Active; }

        public OnboardCard(UiDevicePage p, IDevice d, IOnboardProfiles ob) : base(p, d, "Onboard profile")
        {
            this.ob = ob;
            sw = K.Switch();
            sw.Click += (o, e) =>
            {
                bool want = sw.IsChecked == true;
                Page.Write("Onboard profile", dv => { ob.SetOnboardMode(want); return ob.ReadOnboardMode(); }, r => { Show(r.Known ? r : Reading<bool>.Of(want), Reading<int>.Unknown("not read")); Page.Refresh(false); });
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            label = K.T("", 13, "TextDim"); label.VerticalAlignment = VerticalAlignment.Center; label.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(label); row.Children.Add(sw);
            // the description changes with the mode: it is the header's own description line (no extra row)
            var head = (Grid)K.CardHeader("Onboard profile", " ", row);
            head.Margin = new Thickness(0);
            desc = (TextBlock)((StackPanel)head.Children[0]).Children[1];
            Panel.Children.Add(head);
        }

        void Show(Reading<bool> mode, Reading<int> active)
        {
            if (!mode.Known)
            {
                On = null;
                sw.IsEnabled = false; sw.IsChecked = false;
                label.Text = "?"; label.ToolTip = "Couldn't read the mode (" + mode.Why + ")";
                desc.Text = "Couldn't read whether the onboard profile is on.";
            }
            else
            {
                On = mode.Value;
                sw.IsEnabled = true; sw.IsChecked = mode.Value;
                label.Text = mode.Value ? "On" : "Off"; label.ToolTip = null;
                desc.Text = mode.Value
                    ? "Uses the settings stored on the " + KindWord + (active.Known ? " (profile " + active.Value + ")" : "") + "."
                    : "Perifericious sets the polling rate. Stays off after you close Perifericious.";
            }
            var h = ModeChanged; if (h != null) h();
        }

        public override object Read(IDevice d, bool full)
        {
            var s = new S { Mode = ob.ReadOnboardMode(), Active = Reading<int>.Unknown("not read") };
            if (s.Mode.Known && s.Mode.Value) s.Active = ob.ReadActiveProfile();
            return s;
        }

        public override void Render(object snap) { var s = (S)snap; Show(s.Mode, s.Active); }
    }

    // ======================================================================== polling rate
    sealed class RateCard : UiCard
    {
        readonly IReportRate rr;
        readonly OnboardCard onboard;
        readonly WrapPanel panel;
        readonly TextBlock hint, unknown, lockGlyph;
        readonly List<RadioButton> chips = new List<RadioButton>();
        volatile int[] choices;
        bool built;
        int? current;

        sealed class S { public int[] Choices; public Reading<int> Rate; }

        public RateCard(UiDevicePage p, IDevice d, IReportRate rr, OnboardCard onboard) : base(p, d, "Polling rate")
        {
            this.rr = rr; this.onboard = onboard;
            Panel.Children.Add(K.CardHeader("Polling rate", "How often the " + KindWord + " reports its position.", null));
            panel = K.Wrap();
            unknown = K.Status("");
            hint = K.T("", K.FsSmall, "TextFaint");
            lockGlyph = K.Glyph("\uE72E", 12, "TextDim"); lockGlyph.Margin = new Thickness(0, 1, K.S2, 0); lockGlyph.VerticalAlignment = VerticalAlignment.Top;
            var hl = new Grid { Margin = new Thickness(0, 0, 0, K.S1) };
            hl.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hl.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(hint, 1);
            hl.Children.Add(lockGlyph); hl.Children.Add(hint);
            var col = new StackPanel();
            col.Children.Add(panel); col.Children.Add(unknown); col.Children.Add(hl);
            Panel.Children.Add(K.Row("Rate", null, col));
            if (onboard != null) onboard.ModeChanged += SyncMode;
        }

        static string Hz(int us) { return us > 0 ? (1000000 / us).ToString(CultureInfo.InvariantCulture) + " Hz" : "?"; }

        void Build(int[] c)
        {
            built = true;
            // slowest first (125 Hz ... 8000 Hz), like the vendor apps
            foreach (int us in c.OrderByDescending(x => x))
            {
                var ch = K.Chip(Hz(us), "rate" + GetHashCode(), us);
                int u = us;
                ch.Checked += (s, e) =>
                {
                    if (Rendering) return;
                    // never switches onboard mode silently: allowHostMode = false
                    Page.Write("Polling rate", dv => rr.SetRateUs(u, false), got => { current = got; Sync(); Page.Refresh(false); });
                };
                chips.Add(ch); panel.Children.Add(ch);
            }
        }

        void Sync()
        {
            foreach (var x in chips) x.IsChecked = current.HasValue && (int)x.Tag == current.Value;
            SyncMode();
        }

        void SyncMode()
        {
            bool locked = onboard != null && onboard.On == true;
            // locked: the chosen rate stays fully readable (it is the one in use); the others are dimmed and the lock says why
            foreach (var c in chips)
            {
                bool keep = locked && c.IsChecked == true;
                c.IsEnabled = !locked || keep;
                c.IsHitTestVisible = !keep;
                c.Focusable = !keep;
            }
            lockGlyph.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = locked ? "Locked while Onboard profile is on. Turn it off to change the rate." : "Applies instantly.";
        }

        public override object Read(IDevice d, bool full)
        {
            var s = new S();
            if (choices == null) { var c = rr.ReadRateChoicesUs(); if (c != null && c.Length > 0) choices = c; }
            s.Choices = choices;
            s.Rate = rr.ReadRateUs();
            return s;
        }

        public override void Render(object snap)
        {
            var s = (S)snap;
            if (!built && s.Choices != null) Build(s.Choices);
            if (s.Rate.Known) { current = s.Rate.Value; K.SetStatus(unknown, null, null); }
            else { current = null; K.SetStatus(unknown, "Not reported - pick one", Why(s.Rate.Why, "the polling rate")); }
            Sync();
        }
    }

    // ======================================================================== on this PC (Windows audio for this headset)
    /// <summary>Host-side settings for any headset that is also a Windows audio device: "Sidetone boost" (Perifericious plays
    /// the mic into the headset with extra gain, SidetoneBoost.cs), "Hear mic through Windows" (Windows "Listen to this
    /// device", MicMonitor.cs) with the microphone level / boost, and a link to the Equalizer page for the headset's output.
    /// The Windows endpoints are found by name (IHostEq's pack name first, then the model name); rows without a matching
    /// endpoint are hidden. Reads go through Windows Core Audio off the UI thread, at most every 5 s; nothing is read or
    /// written for demo devices, and their microphone is never opened.</summary>
    sealed class PcAudioCard : UiCard
    {
        readonly string[] hints;   // names the headset's Windows endpoints may contain, best first
        string audio;              // the hint that matched (Equalizer link); the first hint until one matches
        readonly CheckBox listen;
        readonly TextBlock listenState, micVal, micBoostVal, note, eqText;
        readonly Slider mic, micBoost;
        readonly SliderCommit micCommit, micBoostCommit;
        readonly Grid micRow, micBoostRow;
        MicMonitor mon;
        MicMonitorState state;
        DateTime lastRead = DateTime.MinValue;
        bool reading, silent;

        // Sidetone boost. On/off and level are kept per headset model in settings.txt (boost.<slug>.on / .gain); "on" means
        // wanted: it starts whenever the headset's endpoints are there and waits for them otherwise.
        readonly CheckBox boostSw;
        readonly TextBlock boostState, boostNote, boostLevel;
        readonly Slider boostGain;
        readonly Grid boostOnRow, boostGainRow;
        readonly Border boostBox;
        readonly string boostKey;
        bool boostWanted, boostStarting, readOnce;
        bool closed;                   // Close() ran: a read still in flight must not start a boost no card owns
        SidetoneBoost engine;          // the running (or starting) boost; null while off or waiting
        string boostWhy;               // why the last run stopped or failed (shown while it waits to start again)
        DateTime boostStoppedAt = DateTime.MinValue;
        DispatcherTimer boostRetry;    // one-shot: re-reads Windows while the boost is wanted but not running

        sealed class Snap { public MicMonitor Mon; public MicMonitorState State; public string Error; public ApoStatus Eq; public string Name; }

        public PcAudioCard(UiDevicePage p, IDevice d) : base(p, d, "On this PC")
        {
            var eq = d.Cap<IHostEq>();
            var h = new List<string>();
            if (eq != null && !string.IsNullOrEmpty(eq.AudioDeviceName)) h.Add(eq.AudioDeviceName);
            if (d.Model != null && !string.IsNullOrEmpty(d.Model.Name))
            {
                if (!string.IsNullOrEmpty(d.Model.Vendor)) h.Add(d.Model.Vendor + " " + d.Model.Name);
                h.Add(d.Model.Name);
            }
            hints = h.Where(x => x.Trim().Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            audio = hints.Length > 0 ? hints[0] : EqualizerApo.DeviceName;
            Panel.Children.Add(K.CardHeader("On this PC", "This headset's microphone and output in Windows.", null));

            // ---- Sidetone boost: first, it is the better way to hear yourself louder (extra gain, short delay, calls unchanged)
            boostKey = "boost." + UiSettings.Slug(d.Model != null ? d.Model.Vendor + " " + d.Model.Name : "headset");
            boostSw = K.Switch();
            System.Windows.Automation.AutomationProperties.SetName(boostSw, BoostName);
            boostSw.ToolTip = BoostName + ": Perifericious plays your microphone into this headset with extra gain. Calls are unchanged: "
                + "others hear you as before. Works while Perifericious is open (minimised is fine) and stops when you close it. "
                + "While it runs, Windows shows the microphone-in-use icon.";
            boostState = K.T("", K.FsBody, "TextDim"); boostState.VerticalAlignment = VerticalAlignment.Center; boostState.Margin = new Thickness(K.S3, 0, 0, 0);
            var bs = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 32 };
            bs.Children.Add(boostSw); bs.Children.Add(boostState);
            boostNote = K.Status("");   // both features on (you hear yourself twice), or why the boost is not running
            var bcol = new StackPanel(); bcol.Children.Add(bs); bcol.Children.Add(boostNote);
            boostSw.Checked += (o, e) => { if (!silent) SetBoost(true); };
            boostSw.Unchecked += (o, e) => { if (!silent) SetBoost(false); };
            boostOnRow = K.Row(BoostName, "Louder, only you hear it", bcol);
            // outlined by Reveal() like listenBox below (same frame, same alignment)
            boostBox = new Border { Child = boostOnRow, CornerRadius = new CornerRadius(K.RInput), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
                Margin = new Thickness(-K.S3, -3, -K.S3, -3), Padding = new Thickness(K.S3 - 2, 1, K.S3 - 2, 1) };
            Panel.Children.Add(boostBox);

            boostGain = new Slider { Minimum = SidetoneDsp.MinGainDb, Maximum = SidetoneDsp.MaxGainDb, SmallChange = 1, LargeChange = 3, IsSnapToTickEnabled = true, TickFrequency = 1, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(boostGain, "Sidetone boost level in decibels");
            boostLevel = K.ValueText(K.ValueCol);
            // live: the audio thread picks the new gain up at once (smoothed there); the setting is saved on release
            boostGain.ValueChanged += (o, e) =>
            {
                boostLevel.Text = "+" + Math.Round(boostGain.Value).ToString(CultureInfo.InvariantCulture) + " dB";
                var b = engine;
                if (b != null) b.GainDb = boostGain.Value;
            };
            var gainCommit = new SliderCommit(boostGain, v => { if (!Dev.IsDemo) UiSettings.Set(boostKey + ".gain", Math.Round(v).ToString(CultureInfo.InvariantCulture)); });
            boostGainRow = K.Row("Boost level", "Sidetone boost gain", K.SliderRow(boostGain, boostLevel));
            Panel.Children.Add(boostGainRow);
            boostWanted = !d.IsDemo ? UiSettings.Get(boostKey + ".on", "0") == "1" : AppOptions.DemoBoost;
            gainCommit.Set(SidetoneDsp.ClampGainDb(d.IsDemo ? DefaultBoostDb : UiSettings.GetInt(boostKey + ".gain", DefaultBoostDb)));
            boostLevel.Text = "+" + Math.Round(boostGain.Value).ToString(CultureInfo.InvariantCulture) + " dB";

            listen = K.Switch();
            System.Windows.Automation.AutomationProperties.SetName(listen, ListenName);
            listenState = K.T("", K.FsBody, "TextDim"); listenState.VerticalAlignment = VerticalAlignment.Center; listenState.Margin = new Thickness(K.S3, 0, 0, 0);
            var ls = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 32 };
            ls.Children.Add(listen); ls.Children.Add(listenState);
            listen.ToolTip = ListenName + ": Windows plays your microphone into the headset (\"Listen to this device\"). Louder than the headset sidetone, with a slight delay. Keeps running after Perifericious closes.";
            listen.Checked += (o, e) => { if (!silent) SetListen(true); };
            listen.Unchecked += (o, e) => { if (!silent) SetListen(false); };
            listenRow = K.Row(ListenName, "Louder, slight delay", ls);
            // an invisible frame around the row, outlined for a moment by Reveal(); padding + border cancel the negative margin,
            // so the row lines up with the others
            listenBox = new Border { Child = listenRow, CornerRadius = new CornerRadius(K.RInput), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
                Margin = new Thickness(-K.S3, -3, -K.S3, -3), Padding = new Thickness(K.S3 - 2, 1, K.S3 - 2, 1) };
            Panel.Children.Add(listenBox);

            mic = new Slider { Minimum = 0, Maximum = 100, SmallChange = 1, LargeChange = 10, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(mic, "Microphone level");
            micVal = K.ValueText(K.ValueCol);
            mic.ValueChanged += (o, e) => micVal.Text = Math.Round(mic.Value) + "%";
            micCommit = new SliderCommit(mic, v => Act("set the microphone level", m => m.SetMicLevelPercent(v)));
            micRow = K.Row("Mic level", "Also used for calls", K.SliderRow(mic, micVal));
            Panel.Children.Add(micRow);

            micBoost = new Slider { Minimum = 0, Maximum = 30, SmallChange = 10, LargeChange = 10, IsSnapToTickEnabled = true, TickFrequency = 10, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(micBoost, "Microphone boost in decibels");
            micBoostVal = K.ValueText(K.ValueCol);
            micBoost.ValueChanged += (o, e) => micBoostVal.Text = "+" + micBoost.Value.ToString("0.#", CultureInfo.InvariantCulture) + " dB";
            micBoostCommit = new SliderCommit(micBoost, v => Act("set the microphone boost", m => m.SetBoostDb(v)));
            micBoostRow = K.Row("Mic boost", "Driver gain, calls too", K.SliderRow(micBoost, micBoostVal));
            micBoostRow.Visibility = Visibility.Collapsed;
            Panel.Children.Add(micBoostRow);

            // the note says why the rows above are unavailable (demo, no Windows endpoint): Reveal() outlines it then, like listenBox
            note = K.T("", K.FsSmall, "TextFaint");
            noteBox = new Border { Child = note, CornerRadius = new CornerRadius(K.RInput), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
                Padding = new Thickness(K.S2 - 2, 3, K.S2 - 2, 3), HorizontalAlignment = HorizontalAlignment.Left };
            K.Indent(noteBox, new Thickness(-K.S2, K.S2 - 5, -K.S2, -5));
            Panel.Children.Add(noteBox);

            Panel.Children.Add(K.Divider());
            var eqBtn = K.IconBtn(G.Eq, "Open Equalizer", null, (o, e) => UiMainWindow.OpenFeature("equalizer", audio));
            eqBtn.ToolTip = "EQ and volume boost for this headset's output, on the Equalizer page";
            eqText = K.T("", K.FsSmall, "TextDim"); eqText.Margin = new Thickness(0, K.S2, 0, 0);
            var er = new StackPanel();
            eqBtn.HorizontalAlignment = HorizontalAlignment.Left;
            er.Children.Add(eqBtn); er.Children.Add(eqText);
            Panel.Children.Add(K.Row("Equalizer", null, er));

            Enable(false);
            if (d.IsDemo)
            {
                listenState.Text = "Off";
                micRow.Visibility = Visibility.Collapsed;
                note.Text = "Demo device: the microphone is not opened, and Windows audio settings are not read or changed.";
                eqText.Text = "Equalizer APO applies the EQ to the headset's Windows output.";
            }
            else note.Text = "Reading Windows audio settings...";
            ShowBoost();
        }

        /// <summary>One name for the in-app boost everywhere (card, sidetone hint, docs).</summary>
        public const string BoostName = "Sidetone boost";
        const int DefaultBoostDb = 6;

        /// <summary>One name for the Windows "Listen to this device" feature everywhere (card, tooltip, About page).</summary>
        public const string ListenName = "Hear mic through Windows";
        readonly Grid listenRow;
        readonly Border listenBox, noteBox;
        DispatcherTimer flash;

        /// <summary>Raised on the UI thread after each Windows read (ListenOn may have changed).</summary>
        public event Action Changed;

        /// <summary>Hear mic through Windows is on and plays into this headset (false while unknown or for demo devices).</summary>
        public bool ListenOn { get { return state != null && state.Listening && state.TargetIsHeadset; } }

        /// <summary>Sidetone boost is switched on (running, starting, or waiting for the headset to come back).</summary>
        public bool BoostOn { get { return boostWanted; } }

        /// <summary>Sidetone boost is switched on and its engine is running or starting (demo: switched on). False while it
        /// is paused or waiting for the headset: it adds no loudness then.</summary>
        public bool BoostRunning { get { return boostWanted && (Dev.IsDemo || engine != null); } }

        /// <summary>UI thread ("Want it louder?" link): scrolls this card into view and outlines the Sidetone boost row for
        /// 1.5 s (2 px Accent border, no fill, so it never looks switched on; one timer, no animation), then moves keyboard
        /// focus to its switch. When the switch can't be used (demo device, no Windows endpoint) it outlines the note that says
        /// why instead and leaves focus where it is. Changes nothing.</summary>
        public void Reveal()
        {
            Page.ScrollIntoView(Root);
            bool usable = boostSw.IsEnabled && boostOnRow.IsVisible;
            boostBox.BorderBrush = listenBox.BorderBrush = noteBox.BorderBrush = Brushes.Transparent;
            (usable ? boostBox : noteBox).SetResourceReference(Border.BorderBrushProperty, "Accent");
            if (flash == null)
            {
                flash = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                flash.Tick += (o, e) => { flash.Stop(); boostBox.BorderBrush = listenBox.BorderBrush = noteBox.BorderBrush = Brushes.Transparent; };
            }
            flash.Stop(); flash.Start();
            if (usable) boostSw.Focus();
        }

        void Enable(bool on)
        {
            listen.IsEnabled = on;
            micRow.IsEnabled = micBoostRow.IsEnabled = on && state != null && state.MicLevel != null;
            micRow.Opacity = micBoostRow.Opacity = micRow.IsEnabled ? 1 : 0.6;
        }

        // the device worker does not need to read anything for this card: Render() is the cue to refresh (throttled)
        public override void Render(object snap)
        {
            if (Dev.IsDemo || reading || (DateTime.UtcNow - lastRead).TotalSeconds < 5) return;
            Refresh();
        }

        void Refresh()
        {
            reading = true;
            string name = audio;
            var names = hints;
            var known = mon;
            Task.Run(() =>
            {
                var s = new Snap { Name = name };
                try
                {
                    s.Mon = known != null && known.IsAvailable ? known : null;
                    if (s.Mon == null)
                        foreach (var n in names)
                        {
                            s.Mon = MicMonitor.Find(n);
                            if (s.Mon != null) { s.Name = n; break; }
                        }
                    if (s.Mon != null) s.State = s.Mon.ReadState();
                }
                catch (Exception ex) { s.Error = K.Friendly(ex); }
                try { s.Eq = EqualizerApo.StatusFor(s.Name); } catch { s.Eq = ApoStatus.NotInstalled; }
                return s;
            }).ContinueWith(t =>
            {
                reading = false; lastRead = DateTime.UtcNow;
                if (closed) return;   // the page was dropped while Windows was read
                if (t.IsFaulted) { ArmBoostRetry(); return; }
                if (t.Result.Name != null) audio = t.Result.Name;
                Show(t.Result);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Show(Snap s)
        {
            mon = s.Mon; state = s.State; readOnce = true;
            silent = true;
            try
            {
                if (state == null)
                {
                    // no matching Windows endpoint right now: hide the rows that need one, say why once
                    listen.IsChecked = false;
                    listenState.Text = "Not available";
                    micRow.Visibility = micBoostRow.Visibility = Visibility.Collapsed;
                    note.Text = s.Error ?? "Windows has no microphone and output for this headset right now. Turn the headset on to change these.";
                    Enable(false);
                }
                else
                {
                    listen.IsChecked = state.Listening && state.TargetIsHeadset;
                    listenState.Text = state.Listening && state.TargetIsHeadset ? "On" : "Off";
                    micRow.Visibility = state.MicLevel != null ? Visibility.Visible : Visibility.Collapsed;
                    if (state.MicLevel != null && !double.IsNaN(state.MicLevel.Percent)) { micCommit.Set(state.MicLevel.Percent); micVal.Text = Math.Round(state.MicLevel.Percent) + "%"; }
                    if (state.Boost != null)
                    {
                        micBoost.Minimum = state.Boost.MinDb; micBoost.Maximum = Math.Max(state.Boost.MinDb + 1, state.Boost.MaxDb);
                        micBoost.TickFrequency = micBoost.SmallChange = micBoost.LargeChange = state.Boost.StepDb > 0 ? state.Boost.StepDb : 1;
                        micBoostCommit.Set(state.Boost.Db);
                        micBoostVal.Text = "+" + state.Boost.Db.ToString("0.#", CultureInfo.InvariantCulture) + " dB";
                        micBoostRow.Visibility = Visibility.Visible;
                    }
                    else micBoostRow.Visibility = Visibility.Collapsed;
                    string n = state.ListeningElsewhere
                        ? "Windows is playing this microphone to another device (\"Listen to this device\"). Switching " + ListenName + " on moves it to the headset."
                        : ListenName + " keeps running after Perifericious closes, until you switch it off here. With it and the headset sidetone both on, you hear your voice twice.";
                    if (state.MicMuted) n = "The microphone is muted in Windows. " + n;
                    note.Text = n;
                    Enable(true);
                }
                eqText.Text = s.Eq == ApoStatus.Ready ? "Equalizer APO is ready for this headset." : EqualizerApo.Describe(s.Eq, audio);
            }
            finally { silent = false; }
            SyncBoost();
            RaiseChanged();
        }

        void RaiseChanged()
        {
            var h = Changed;
            if (h != null) h();
        }

        void SetListen(bool on)
        {
            Act(on ? "turn " + ListenName + " on" : "turn " + ListenName + " off", m => { if (on) m.Enable(); else m.Disable(); });
        }

        /// <summary>Runs a MicMonitor change off the UI thread, then reads the state back.</summary>
        void Act(string what, Action<MicMonitor> a)
        {
            var m = mon;
            if (m == null || Dev.IsDemo || silent) return;
            Task.Run(() => a(m)).ContinueWith(t =>
            {
                if (t.IsFaulted) Page.ShowError("Couldn't " + what + ": " + K.Friendly(t.Exception));
                lastRead = DateTime.MinValue;
                Refresh();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        // ---------------------------------------------------------------- Sidetone boost
        // The engine (SidetoneBoost.cs) runs its own audio thread; this card only starts, stops and shows it. A restart after
        // the headset comes back rides on the card's refresh (Render -> Refresh -> Show -> SyncBoost). The page stops calling
        // Render while the window is minimised, so a boost that is wanted but not running also gets a one-shot 5 s timer
        // (boostRetry) that re-reads Windows; it is armed only in that state, so a running boost costs no timer.

        /// <summary>The switch was flipped by the user.</summary>
        void SetBoost(bool on)
        {
            boostWanted = on;
            if (Dev.IsDemo) { ShowBoost(); RaiseChanged(); return; }   // --demo-boost: in memory only, nothing opens
            UiSettings.Set(boostKey + ".on", on ? "1" : "0");
            boostWhy = null;
            if (on) StartBoost(true);
            else StopBoost(false);
            ShowBoost();
            RaiseChanged();
        }

        /// <summary>After each Windows read: start the boost when it is wanted and the headset is there, restart it when the
        /// headset's endpoints changed. A run that just failed gets 5 s before the next try, so a dying stream can't loop.</summary>
        void SyncBoost()
        {
            if (closed) return;
            if (Dev.IsDemo) { ShowBoost(); return; }
            if (engine != null && !boostStarting && mon != null && !SamePair(engine.Endpoints, mon.Endpoints)) StopBoost(false);
            if (boostWanted && engine == null && mon != null && (DateTime.UtcNow - boostStoppedAt).TotalSeconds >= 5) StartBoost(false);
            ArmBoostRetry();
            ShowBoost();
        }

        /// <summary>Wanted but not running (paused, in its 5 s backoff, or waiting for the headset): read Windows again in
        /// 5 s, minimised or not. Re-armed by the SyncBoost that read runs, until the boost runs or is switched off.</summary>
        void ArmBoostRetry()
        {
            if (closed || Dev.IsDemo || !boostWanted || engine != null) return;
            if (boostRetry == null)
            {
                boostRetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                boostRetry.Tick += (o, e) =>
                {
                    boostRetry.Stop();
                    if (closed || !boostWanted || engine != null) return;
                    lastRead = DateTime.MinValue;
                    if (!reading) Refresh();   // a read in flight ends in SyncBoost too, which re-arms
                };
            }
            if (!boostRetry.IsEnabled) boostRetry.Start();
        }

        static bool SamePair(HeadsetEndpoints a, HeadsetEndpoints b)
        {
            return string.Equals(a.CaptureId, b.CaptureId, StringComparison.OrdinalIgnoreCase) && string.Equals(a.RenderId, b.RenderId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Start() waits up to 2 s for the streams, so it runs off the UI thread. A failure the user caused (the
        /// switch) shows in the error bar and turns the switch back off; an automatic start fails quietly and says why under
        /// the switch, then tries again on a later refresh.</summary>
        void StartBoost(bool user)
        {
            if (closed || engine != null || Dev.IsDemo) return;
            var m = mon;
            if (m == null)
            {
                if (user) BoostFailed("The headset's microphone or output is not connected.", true);
                return;
            }
            var b = SidetoneBoost.For(m.Endpoints);
            b.GainDb = boostGain.Value;
            var ui = Root.Dispatcher;
            // raised on the audio thread when the stream dies: BeginInvoke, never Invoke (Stop() may be waiting for that thread)
            b.Stopped += why => ui.BeginInvoke(new Action(() => OnBoostStopped(b, why)));
            engine = b; boostStarting = true;
            Task.Run(() => b.Start()).ContinueWith(t =>
            {
                if (engine != b || closed)
                {
                    // switched off or closed while it was starting (Close() also clears engine): make sure this run ends too
                    if (!t.IsFaulted) Task.Run(() => b.Stop());
                    return;
                }
                boostStarting = false;
                if (t.IsFaulted) { engine = null; BoostFailed(K.Friendly(t.Exception), user); return; }
                boostWhy = null;
                ShowBoost();
                RaiseChanged();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void BoostFailed(string why, bool user)
        {
            boostStoppedAt = DateTime.UtcNow;
            if (user)
            {
                Page.ShowError("Couldn't turn " + BoostName + " on: " + why);
                boostWanted = false;
                UiSettings.Set(boostKey + ".on", "0");
                boostWhy = null;
            }
            else boostWhy = why;
            ArmBoostRetry();
            ShowBoost();
            RaiseChanged();
        }

        /// <summary>UI thread. why == null: Stop() was called (nothing to do, the card already let go of it).</summary>
        void OnBoostStopped(SidetoneBoost b, string why)
        {
            if (closed || engine != b) return;
            engine = null; boostStarting = false;
            boostWhy = why ?? "Sidetone boost stopped.";
            boostStoppedAt = DateTime.UtcNow;
            // read the endpoints again now: unplugged shows "Waiting for headset". The restart waits out the 5 s backoff
            // and comes with the retry timer (or an earlier page refresh)
            lastRead = DateTime.MinValue;
            if (!reading) Refresh();
            ArmBoostRetry();
            ShowBoost();
            RaiseChanged();
        }

        /// <summary>wait = true on close: the audio thread gets its 200 ms to release the devices before the process ends.
        /// A user switching it off doesn't wait on the UI thread.</summary>
        void StopBoost(bool wait)
        {
            var b = engine;
            engine = null; boostStarting = false;
            if (b == null) return;
            if (wait) { try { b.Stop(); } catch { } }
            else Task.Run(() => { try { b.Stop(); } catch { } });
        }

        /// <summary>The page is dropped (device gone, stale handle re-opened) or the window closes. After this nothing may
        /// start a boost again: reads, starts and Stopped callbacks still in flight check <c>closed</c>. boostWanted is
        /// cleared in memory only; the saved setting stays, so the next page for this headset starts it again.</summary>
        public override void Close()
        {
            closed = true;
            boostWanted = false;
            if (boostRetry != null) boostRetry.Stop();
            StopBoost(true);
            if (flash != null) flash.Stop();
        }

        /// <summary>Latency estimate for the state line. Before the first output pass the engine has no measured value yet:
        /// use its targets then (stream latencies + one capture period in the ring + two output periods queued).</summary>
        static double LatencyMs(SidetoneBoostStats s)
        {
            if (s.LatencyMs > 0) return s.LatencyMs;
            return s.CaptureLatencyMs + s.PeriodMs + 2 * s.RenderPeriodMs + s.RenderLatencyMs;
        }

        /// <summary>Puts the boost's state into its two rows (switch, state words, note, level).</summary>
        void ShowBoost()
        {
            bool demo = Dev.IsDemo;
            bool usable = demo ? AppOptions.DemoBoost : (mon != null || boostWanted);
            // real headsets: the rows appear once Windows has the headset (or the boost waits for it); demo: shown, and
            // disabled unless --demo-boost, with the card's note saying why
            boostOnRow.Visibility = boostGainRow.Visibility = demo || usable ? Visibility.Visible : Visibility.Collapsed;
            boostSw.IsEnabled = usable;
            boostGainRow.IsEnabled = usable;
            boostGainRow.Opacity = usable ? 1 : 0.6;
            silent = true;
            try { boostSw.IsChecked = boostWanted; }
            finally { silent = false; }

            string text, tip = null, line = null, lineTip = null;
            if (!boostWanted) text = "Off";
            else if (demo) text = "On, ~" + DemoLatencyMs + " ms";
            else if ((engine != null && boostStarting) || !readOnce) text = "Starting...";
            else if (engine != null)
            {
                var st = engine.Stats;
                double ms = LatencyMs(st);
                text = ms > 0 ? "On, ~" + Math.Round(ms).ToString(CultureInfo.InvariantCulture) + " ms" : "On";
                tip = "Delay from your mic to your ears, estimated";
            }
            else if (mon == null) { text = "Waiting for headset"; tip = "Starts again by itself when Windows has the headset's microphone and output."; }
            else { text = "Paused"; line = boostWhy; lineTip = "Perifericious tries again by itself."; }
            boostState.Text = text;
            boostState.ToolTip = tip;
            // both on: two delayed copies of your voice on top of the headset's own sidetone sound doubled
            if (line == null && boostWanted && ListenOn)
                line = "With " + ListenName + " on too, you hear yourself twice. Use one of them.";
            K.SetStatus(boostNote, line, lineTip);
        }

        const int DemoLatencyMs = 23;   // --demo-boost: a plausible figure for screenshots, nothing is measured
    }
}

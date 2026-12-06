// UiEqualizerPage.cs - AUDIO > Equalizer: a system-wide EQ + Boost for any Windows playback device, through Equalizer APO
// (backend: src\Audio\Eq.cs, presets: src\Audio\EqPresets.cs, curve: UiEqCurve.cs). C# 5, ASCII only.
//
// What it writes: only Perifericious's own text files in Equalizer APO's config folder (EqualizerApo.Apply / Remove), and only
// when the EQ is switched on for a device that APO processes (status Ready). Edits are written 400 ms after the last change.
// When Equalizer APO is missing or not enabled for the device, a setup card shows the 4 steps and a link to the official
// download page; Perifericious never downloads, installs or starts anything. --eq-demo draws the page as if APO were set up and
// writes nothing. Nothing runs when the page is not on screen; the EQ itself is applied by Windows (APO) and keeps working
// after Perifericious closes, which the page says.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Perifericious
{
    sealed class EqualizerFeature : UiFeature
    {
        public override string Id { get { return "equalizer"; } }
        public override NavGroup Group { get { return NavGroup.Audio; } }
        public override string Title { get { return "Equalizer"; } }
        public override string Glyph { get { return G.Eq; } }
        public override int Order { get { return 20; } }
        public override string[] Aliases { get { return new[] { "eq", "boost" }; } }
        public override string Tip { get { return "System-wide EQ and Boost for any output (Equalizer APO)"; } }
        public override UiPage CreatePage(FeatureContext c) { return new UiEqualizerPage(); }
    }

    sealed class UiEqualizerPage : UiPage
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        readonly TaskScheduler ui;
        readonly bool demo = AppOptions.EqDemo;

        // state
        List<ApoEndpoint> outs = new List<ApoEndpoint>();
        ApoEndpoint ep;
        ApoStatus status = ApoStatus.NotInstalled;
        EqSettings cur = new EqSettings();
        bool eqOn, bypass, loading, loaded, silent;
        string wantPattern;
        int gen;
        List<EqPreset> presets = new List<EqPreset>();
        List<EqPresetProblem> presetProblems = new List<EqPresetProblem>();
        readonly DispatcherTimer applyTimer;

        // output card
        readonly ComboBox outputs;
        readonly CheckBox eqSwitch, abSwitch;
        readonly TextBlock eqState, statusNote;
        readonly Grid deviceRow;
        readonly FrameworkElement eqRow, abRow, noOutputs;
        // setup card
        readonly Border setupCard;
        readonly TextBlock setupTitle, setupText;
        readonly StackPanel steps = new StackPanel();
        readonly Button download, again;
        readonly TextBlock setupNote;
        // editor (the curve card is the hero: presets and A/B sit on top of the curve)
        readonly StackPanel editor = new StackPanel();
        readonly UiEqCurve curve = new UiEqCurve();
        readonly RadioButton modeGraphic, modeParam;
        readonly TextBlock curveHint;
        readonly Grid graphicBoxes = new Grid();
        readonly TextBox[] gainBoxes = new TextBox[10];
        readonly StackPanel paramPanel = new StackPanel();
        readonly StackPanel paramRows = new StackPanel();
        readonly Button addBand;
        // presets
        readonly ComboBox presetBox;
        readonly Button saveBtn, moreBtn;
        readonly MenuItem renameBtn, deleteBtn;
        readonly FrameworkElement nameRow;
        readonly TextBox nameBox;
        readonly Button nameOk;
        readonly TextBlock presetNote;
        bool renaming;
        // boost
        readonly Slider boost;
        readonly TextBlock boostVal;
        readonly Border riskHost = new Border();
        readonly TextBlock riskGlyph, riskText;
        readonly StackPanel configNotes = new StackPanel();

        public UiEqualizerPage() : base("Equalizer", G.Eq)
        {
            ui = TaskScheduler.FromCurrentSynchronizationContext();
            TitleText.Text = "Equalizer";
            SubText.Text = "Shape the sound of any output on this PC, through Equalizer APO.";
            ChipRow.Visibility = Visibility.Collapsed;
            applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            applyTimer.Tick += (o, e) => { applyTimer.Stop(); ApplyNow(); };

            // ---------------------------------------------------------------- output
            // [Output ............ EQ on (switch)]: the on/off switch sits in the header, so the curve starts higher up
            eqSwitch = K.Switch();
            System.Windows.Automation.AutomationProperties.SetName(eqSwitch, "Equalizer on");
            eqState = K.T("", K.FsBody, "TextDim"); eqState.VerticalAlignment = VerticalAlignment.Center; eqState.Margin = new Thickness(0, 0, K.S3, 0);
            eqState.TextWrapping = TextWrapping.NoWrap;
            var es = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 32 };
            es.Children.Add(eqState); es.Children.Add(eqSwitch);
            eqSwitch.Checked += (o, e) => { if (!silent) SetEqOn(true); };
            eqSwitch.Unchecked += (o, e) => { if (!silent) SetEqOn(false); };
            eqRow = es;
            var oc = new StackPanel();
            oc.Children.Add(K.CardHeader("Output", "Each output keeps its own EQ.", es));
            outputs = K.Combo(420);
            System.Windows.Automation.AutomationProperties.SetName(outputs, "Output device");
            outputs.SelectionChanged += (o, e) =>
            {
                if (silent) return;
                var it = outputs.SelectedItem as ComboBoxItem;
                var x = it == null ? null : it.Tag as ApoEndpoint;
                if (x != null) { UiSettings.Set("eq.output", x.Guid); LoadEndpoint(x); }
            };
            deviceRow = K.Row("Device", null, outputs);
            oc.Children.Add(deviceRow);
            noOutputs = EmptyState(G.Speaker, "No playback device found", "Plug in headphones or speakers, then press Check again.");
            noOutputs.Visibility = Visibility.Collapsed;
            oc.Children.Add(noOutputs);
            statusNote = K.Note("Looking for playback devices...", true); K.Indent(statusNote, new Thickness(0, K.S1, 0, 0));
            oc.Children.Add(statusNote);
            Body.Children.Add(K.Card(oc));

            // ---------------------------------------------------------------- setup
            // the hero card while Equalizer APO is missing: a numbered stepper, one primary action
            var sc = new StackPanel();
            sc.Children.Add(Header("Set up Equalizer APO", true, null, out setupTitle, out setupText));
            steps.Margin = new Thickness(0, 0, 0, K.S4);
            sc.Children.Add(steps);
            var sb = new WrapPanel { Orientation = Orientation.Horizontal };
            download = K.IconBtn(G.Open, "Open download page", "AccentBtn", (o, e) => K.OpenUrl(ApoSetupGuide.DownloadUrl));
            download.ToolTip = "Opens " + ApoSetupGuide.DownloadUrl + " in your browser";
            download.Margin = new Thickness(0, 0, K.S2, K.S1);
            again = K.IconBtn(G.Refresh, "Check again", null, (o, e) => Reload());
            again.Margin = new Thickness(0, 0, 0, K.S1);
            again.ToolTip = "Look again whether Equalizer APO is installed and enabled for this device";
            sb.Children.Add(download); sb.Children.Add(again);
            sc.Children.Add(sb);
            setupNote = K.Note("Perifericious never downloads or installs anything itself.", false);
            sc.Children.Add(setupNote);
            setupCard = K.Card(sc);
            setupCard.Visibility = Visibility.Collapsed;
            Body.Children.Add(setupCard);

            // ---------------------------------------------------------------- curve (hero)
            var cc = new StackPanel();
            var modes = new StackPanel { Orientation = Orientation.Horizontal };
            modeGraphic = K.Chip("Simple", "eqmode", false); modeGraphic.Margin = new Thickness(0, 0, K.S2, 0);
            modeGraphic.ToolTip = "10 bands from 32 Hz to 16 kHz";
            modeParam = K.Chip("Advanced", "eqmode", true); modeParam.Margin = new Thickness(0);
            modeParam.ToolTip = "Up to 10 extra filters: any frequency, gain and width (Q), added on top of the 10 bands";
            modes.Children.Add(modeGraphic); modes.Children.Add(modeParam);
            modeGraphic.IsChecked = true;
            modeGraphic.Checked += (o, e) => SetMode(false);
            modeParam.Checked += (o, e) => SetMode(true);
            TextBlock curveTitle;
            cc.Children.Add(Header("Curve", true, modes, out curveTitle, out curveHint));

            // toolbar: [Preset (combo) Save as... ...]  ......  [switch] Hear without EQ  (wraps to two lines when narrow)
            presetBox = K.Combo(260);
            System.Windows.Automation.AutomationProperties.SetName(presetBox, "Preset");
            presetBox.SelectionChanged += (o, e) => OnPresetPicked();
            presetBox.VerticalAlignment = VerticalAlignment.Center;
            var pr = new StackPanel { Orientation = Orientation.Horizontal };
            var prLabel = K.T("Preset", K.FsBody, "TextDim"); prLabel.VerticalAlignment = VerticalAlignment.Center; prLabel.Margin = new Thickness(0, 0, K.S3, 0);
            pr.Children.Add(prLabel);
            pr.Children.Add(presetBox);
            // [preset v] [Save as...] [...]: one labelled action, the rest in a small menu (icons alone were guesswork)
            saveBtn = K.Btn("Save as...", null, (o, e) => StartName(false));
            saveBtn.ToolTip = "Save the current curve as a new preset";
            saveBtn.Margin = new Thickness(K.S2, 0, 0, 0);
            pr.Children.Add(saveBtn);
            var menu = new ContextMenu();
            renameBtn = MenuEntry(menu, G.Rename, "Rename...", (o, e) => StartName(true));
            deleteBtn = MenuEntry(menu, G.Delete, "Delete", (o, e) => DeletePreset());
            MenuEntry(menu, G.Import, "Import from file...", (o, e) => ImportPreset()).ToolTip = "Import a preset file (.json)";
            MenuEntry(menu, G.Export, "Export to file...", (o, e) => ExportPreset()).ToolTip = "Save the current curve to a preset file (.json)";
            moreBtn = K.GlyphBtn("\uE712", "More preset actions", null);
            moreBtn.Margin = new Thickness(K.S1, 0, 0, 0);
            moreBtn.SetResourceReference(Control.ForegroundProperty, "TextDim");
            moreBtn.ContextMenu = menu;
            menu.PlacementTarget = moreBtn;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            moreBtn.Click += (o, e) => { menu.IsOpen = true; };
            pr.Children.Add(moreBtn);

            abSwitch = K.Switch();
            abSwitch.ToolTip = "Hear the device without the EQ and Boost, to compare. Turns itself off when you leave this page.";
            System.Windows.Automation.AutomationProperties.SetName(abSwitch, "Hear without EQ, to compare");
            var abText = K.T("Hear without EQ", K.FsBody, "Text"); abText.VerticalAlignment = VerticalAlignment.Center; abText.Margin = new Thickness(K.S3, 0, 0, 0);
            abText.TextWrapping = TextWrapping.NoWrap;
            var ab = new StackPanel { Orientation = Orientation.Horizontal, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
            ab.Children.Add(abSwitch); ab.Children.Add(abText);
            abSwitch.Checked += (o, e) => { if (!silent) SetBypass(true); };
            abSwitch.Unchecked += (o, e) => { if (!silent) SetBypass(false); };
            abRow = ab;
            cc.Children.Add(Toolbar(pr, ab));

            // inline "Save as" / "Rename" editor, directly under the preset picker
            var nr = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, K.S3) };
            nameBox = new TextBox { Width = 220, MaxLength = EqPresets.MaxNameLength, Margin = new Thickness(0, 0, K.S2, K.S1) };
            System.Windows.Automation.AutomationProperties.SetName(nameBox, "Preset name");
            nameBox.KeyDown += (o, e) => { if (e.Key == Key.Enter) { FinishName(); e.Handled = true; } else if (e.Key == Key.Escape) { CancelName(); e.Handled = true; } };
            nameOk = K.Btn("Save", "AccentBtn", (o, e) => FinishName()); nameOk.Margin = new Thickness(0, 0, K.S2, K.S1);
            var nameCancel = K.Btn("Cancel", null, (o, e) => CancelName()); nameCancel.Margin = new Thickness(0, 0, 0, K.S1);
            nr.Children.Add(nameBox); nr.Children.Add(nameOk); nr.Children.Add(nameCancel);
            nameRow = nr;
            nameRow.Visibility = Visibility.Collapsed;
            cc.Children.Add(nameRow);
            presetNote = K.Note("", false); presetNote.Margin = new Thickness(0, 0, 0, K.S3); presetNote.Visibility = Visibility.Collapsed;
            cc.Children.Add(presetNote);

            cc.Children.Add(curve);
            curve.Changed += () => OnEdited(false, true);
            curve.Committed += () => OnEdited(true, true);
            curve.SelectionChanged += MarkSelectedBox;

            for (int i = 0; i < 10; i++)
            {
                graphicBoxes.ColumnDefinitions.Add(new ColumnDefinition());
                int idx = i, hz = EqualizerApo.Bands[i];
                var tb = NumberBox(hz >= 1000 ? (hz / 1000) + " kHz" : hz + " Hz", v => { cur.Gains[idx] = ClampDb(v); }, () => curve.Select(idx));
                tb.Margin = new Thickness(2, 0, 2, 0);
                gainBoxes[i] = tb;
                Grid.SetColumn(tb, i); graphicBoxes.Children.Add(tb);
            }
            // the boxes line up under the band columns of the plot; in a narrow card they get a smaller font and gap so
            // "+5.5" keeps some air inside its box
            graphicBoxes.Margin = new Thickness(UiEqCurve.PadL, K.S2, UiEqCurve.PadR, 0);
            int boxesTight = -1;
            graphicBoxes.SizeChanged += (o, e) =>
            {
                int t = e.NewSize.Width < 480 ? 1 : 0;
                if (t == boxesTight) return;
                boxesTight = t;
                foreach (var b in gainBoxes) { b.FontSize = t == 1 ? 11 : K.FsSmall; b.Margin = t == 1 ? new Thickness(1, 0, 1, 0) : new Thickness(2, 0, 2, 0); }
            };
            cc.Children.Add(graphicBoxes);
            var gl = K.Note("Values in dB. Double-click a point to set it back to 0; arrow keys work too.", false);
            gl.Margin = new Thickness(UiEqCurve.PadL, K.S3, 0, 0);
            graphicBoxes.Tag = gl;
            cc.Children.Add(gl);

            paramPanel.Margin = new Thickness(0, K.S4, 0, 0);
            paramPanel.Children.Add(ParamHeader());
            paramPanel.Children.Add(paramRows);
            addBand = K.IconBtn(G.Add, "Add filter", null, (o, e) => AddBand());
            addBand.HorizontalAlignment = HorizontalAlignment.Left; addBand.Margin = new Thickness(0, K.S3, 0, 0);
            paramPanel.Children.Add(addBand);
            paramPanel.Children.Add(K.Note("Drag a point to move it. The mouse wheel over a point changes its width (Q).", false));
            paramPanel.Visibility = Visibility.Collapsed;
            cc.Children.Add(paramPanel);
            editor.Children.Add(K.Card(cc));

            // ---------------------------------------------------------------- boost
            var bc = new StackPanel();
            // the pill says the risk at a glance (details on hover); the line under the slider says what to do
            bc.Children.Add(K.CardHeader("Boost", "Makes everything louder.", riskHost));
            boost = new Slider { Minimum = EqualizerApo.MinBoostDb, Maximum = EqualizerApo.MaxBoostDb, SmallChange = 0.5, LargeChange = 3, TickFrequency = 0.5, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(boost, "Boost in decibels");
            boostVal = K.ValueText(K.ValueCol);
            boost.ValueChanged += (o, e) =>
            {
                boostVal.Text = "+" + boost.Value.ToString("0.#", Inv) + "\u00A0dB";
                if (silent) return;
                cur.BoostDb = boost.Value;
                OnEdited(true, false);
            };
            bc.Children.Add(K.Row("Amount", null, K.SliderRow(boost, boostVal)));
            var rl = new Grid { ToolTip = EqualizerApo.NoLimiterNote };
            rl.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rl.ColumnDefinitions.Add(new ColumnDefinition());
            riskGlyph = K.Glyph(G.Info, 12, "TextFaint"); riskGlyph.VerticalAlignment = VerticalAlignment.Top; riskGlyph.Margin = new Thickness(0, 2, K.S2, 0);
            riskText = K.T("", K.FsSmall, "TextFaint");
            rl.Children.Add(riskGlyph);
            Grid.SetColumn(riskText, 1); rl.Children.Add(riskText);
            K.Indent(rl, new Thickness(0, K.S2, 0, 0));
            bc.Children.Add(rl);
            bc.Children.Add(configNotes);
            editor.Children.Add(K.Card(bc));

            editor.Visibility = Visibility.Collapsed;
            Body.Children.Add(editor);
            ShowSettings();
        }

        /// <summary>Card header like K.CardHeader / K.CardHeaderAccent, but it hands out its title and description so the
        /// page can change them (the description hides while empty).</summary>
        static FrameworkElement Header(string title, bool accent, UIElement right, out TextBlock titleText, out TextBlock desc)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, K.S4) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            titleText = K.T(title, K.FsCard, "Text", FontWeights.SemiBold);
            if (accent)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var tick = K.GradientBar(4, 16); tick.Margin = new Thickness(0, 0, K.S2, 0); tick.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(tick); row.Children.Add(titleText);
                sp.Children.Add(row);
            }
            else sp.Children.Add(titleText);
            desc = K.T("", K.FsSmall, "TextDim"); desc.Margin = new Thickness(0, K.S1, 0, 0);
            var d = desc;
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock))
                .AddValueChanged(d, (o, e) => d.Visibility = string.IsNullOrEmpty(d.Text) ? Visibility.Collapsed : Visibility.Visible);
            d.Visibility = Visibility.Collapsed;
            sp.Children.Add(desc);
            g.Children.Add(sp);
            if (right != null)
            {
                var fe = (FrameworkElement)right;
                Grid.SetColumn(fe, 1);
                fe.VerticalAlignment = VerticalAlignment.Top;
                fe.Margin = new Thickness(K.S3, 0, 0, 0);
                g.Children.Add(fe);
            }
            return g;
        }

        /// <summary>Two groups on one line (left, and right-aligned), or stacked when the card is too narrow for both.</summary>
        static FrameworkElement Toolbar(FrameworkElement left, FrameworkElement right)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, K.S2) };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.HorizontalAlignment = HorizontalAlignment.Left;
            g.Children.Add(left); g.Children.Add(right);
            Action place = () =>
            {
                bool one = g.ActualWidth >= left.DesiredSize.Width + right.DesiredSize.Width + K.S6;
                Grid.SetRow(right, one ? 0 : 1); Grid.SetColumn(right, one ? 1 : 0);
                right.HorizontalAlignment = one ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                right.Margin = new Thickness(0, one ? 0 : K.S3, 0, 0);
            };
            place();
            g.SizeChanged += (o, e) => place();
            return g;
        }

        /// <summary>Simple mode: the box of the selected band gets the accent border, so the curve and the boxes read as one.</summary>
        void MarkSelectedBox()
        {
            int sel = curve.Parametric ? -1 : curve.Selected;
            for (int i = 0; i < gainBoxes.Length; i++)
            {
                if (i == sel) { gainBoxes[i].SetResourceReference(Control.BorderBrushProperty, "Accent"); gainBoxes[i].SetResourceReference(Control.BackgroundProperty, "AccentSoft"); }
                else { gainBoxes[i].ClearValue(Control.BorderBrushProperty); gainBoxes[i].ClearValue(Control.BackgroundProperty); }
            }
        }

        public override bool ShowsDot { get { return false; } }
        public override bool Busy { get { return loading; } }

        static MenuItem MenuEntry(ContextMenu menu, string glyph, string text, RoutedEventHandler click)
        {
            var mi = new MenuItem { Header = text, Icon = K.Glyph(glyph, 13, "TextDim") };
            mi.Click += click;
            menu.Items.Add(mi);
            return mi;
        }

        /// <summary>Small numeric box: commits on Enter or when focus leaves; Up/Down step 0.5.</summary>
        TextBox NumberBox(string name, Action<double> commit, Action focused)
        {
            var tb = new TextBox { FontSize = K.FsSmall, Padding = new Thickness(3, 4, 3, 4), TextAlignment = TextAlignment.Center, MinWidth = 0 };
            System.Windows.Automation.AutomationProperties.SetName(tb, name);
            tb.ToolTip = name;
            Action go = () =>
            {
                if (tb.Text == tb.Tag as string) return;   // unchanged since it got focus
                double v;
                if (TryNumber(tb.Text, out v)) { commit(v); OnEdited(true, true); }
                else ShowSettings();   // invalid: show the real value again
                tb.Tag = tb.Text;
            };
            tb.KeyDown += (o, e) =>
            {
                double v;
                if (e.Key == Key.Enter) { go(); tb.SelectAll(); e.Handled = true; }
                else if ((e.Key == Key.Up || e.Key == Key.Down) && TryNumber(tb.Text, out v))
                {
                    tb.Text = Fmt(v + (e.Key == Key.Up ? 0.5 : -0.5)); go(); tb.SelectAll(); e.Handled = true;
                }
            };
            tb.LostKeyboardFocus += (o, e) => { if (!silent) go(); };
            tb.GotKeyboardFocus += (o, e) => { tb.Tag = tb.Text; tb.SelectAll(); if (focused != null) focused(); };
            return tb;
        }

        static bool TryNumber(string s, out double v)
        {
            s = (s ?? "").Trim().Replace("dB", "").Replace("Hz", "").Replace(",", ".").Trim();
            double mult = 1;
            if (s.EndsWith("k", StringComparison.OrdinalIgnoreCase)) { mult = 1000; s = s.Substring(0, s.Length - 1); }
            if (double.TryParse(s, NumberStyles.Float, Inv, out v) && !double.IsNaN(v) && !double.IsInfinity(v)) { v *= mult; return true; }
            return false;
        }

        static string Fmt(double v) { v = Math.Round(v, 2); if (v == 0) v = 0; return (v > 0 ? "+" : "") + v.ToString("0.##", Inv); }
        static string FmtHz(double hz) { return hz >= 1000 ? (hz / 1000).ToString("0.##", Inv) + "k" : hz.ToString("0.#", Inv); }
        static double ClampDb(double v) { return Math.Max(EqualizerApo.MinGainDb, Math.Min(EqualizerApo.MaxGainDb, Math.Round(v * 10) / 10)); }

        // ================================================================== lifetime
        public override void OnShown()
        {
            if (!loaded && !loading) Reload();
        }

        public override void OnArgument(object arg)
        {
            var s = arg as string;
            if (string.IsNullOrEmpty(s)) return;
            wantPattern = s;
            if (loaded && !loading) Reload();
        }

        public override void OnHidden()
        {
            CancelName();
            if (bypass) { silent = true; abSwitch.IsChecked = false; silent = false; bypass = false; ScheduleApply(true); }
            if (applyTimer.IsEnabled) { applyTimer.Stop(); ApplyNow(); }
        }

        public override void Close()
        {
            // The window closes right after this and the process ends without waiting for thread-pool work. OnHidden has
            // already queued the write for a pending edit or for A/B bypass; queue one here if it has not (a pending edit
            // or bypass left over), then wait for the queue so the EQ file is really back before the process exits.
            bool pending = applyTimer.IsEnabled || bypass;
            applyTimer.Stop();
            if (pending) { bypass = false; if (CanWrite) { var e = ep; var s = cur.Clone(); Write(e, () => EqualizerApo.Apply(s, e), null); } }
            try { writeChain.Wait(3000); } catch { }
        }

        bool CanWrite { get { return !demo && ep != null && status == ApoStatus.Ready && eqOn; } }

        // ================================================================== loading
        sealed class Snapshot
        {
            public List<ApoEndpoint> Outs;
            public ApoEndpoint Ep;
            public ApoStatus Status;
            public EqSettings Applied;
            public List<string> Notes;
            public List<EqPreset> Presets;
            public List<EqPresetProblem> Problems;
        }

        void Reload()
        {
            loading = true;
            int g = ++gen;
            string want = wantPattern, remembered = UiSettings.Get("eq.output", null);
            Task.Run(() =>
            {
                var s = new Snapshot();
                s.Outs = EqualizerApo.ListOutputs(false);
                if (!string.IsNullOrEmpty(want) && !s.Outs.Any(e => EqualizerApo.MatchDevice(e.DeviceString, want)))
                    s.Outs.AddRange(EqualizerApo.FindOutputs(want, true).Take(1));   // the headset's output while it is off
                s.Ep = (!string.IsNullOrEmpty(want) ? s.Outs.FirstOrDefault(e => EqualizerApo.MatchDevice(e.DeviceString, want)) : null)
                    ?? s.Outs.FirstOrDefault(e => string.Equals(e.Guid, remembered, StringComparison.OrdinalIgnoreCase))
                    ?? s.Outs.FirstOrDefault(e => e.IsDefault) ?? s.Outs.FirstOrDefault();
                ReadEndpoint(s);
                s.Problems = new List<EqPresetProblem>();
                try { s.Presets = EqPresets.LoadAll(s.Problems); } catch { s.Presets = EqPresets.BuiltIn; }
                return s;
            }).ContinueWith(t =>
            {
                if (g != gen) return;
                loading = false; loaded = true;
                wantPattern = null;
                if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); return; }
                var s = t.Result;
                outs = s.Outs;
                presets = s.Presets; presetProblems = s.Problems;
                silent = true;
                try
                {
                    outputs.Items.Clear();
                    foreach (var e in outs)
                    {
                        string text = K.DisplayName(e.DisplayName) + (e.IsActive ? "" : " - not connected");
                        var it = K.ComboItemTrimmed(text, e, e.DisplayName + (e.IsDefault ? "\nDefault playback device" : "") + (e.ApoEnabled ? "\nEqualizer APO is enabled here" : ""));
                        outputs.Items.Add(it);
                        if (s.Ep != null && e.Guid == s.Ep.Guid) outputs.SelectedItem = it;
                    }
                    outputs.IsEnabled = outs.Count > 0;
                }
                finally { silent = false; }
                FillPresets();
                ApplySnapshot(s);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        void LoadEndpoint(ApoEndpoint x)
        {
            if (applyTimer.IsEnabled) { applyTimer.Stop(); ApplyNow(); }   // finish the previous device first
            if (bypass) { var old = ep; var oldS = cur.Clone(); bypass = false; if (CanWrite) Write(old, () => EqualizerApo.Apply(oldS, old), null); }
            loading = true;
            int g = ++gen;
            Task.Run(() => { var s = new Snapshot { Ep = x }; ReadEndpoint(s); return s; }).ContinueWith(t =>
            {
                if (g != gen) return;
                loading = false;
                if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); return; }
                ApplySnapshot(t.Result);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        /// <summary>Worker thread: status, what Perifericious applied, config.txt notes (all read-only).</summary>
        void ReadEndpoint(Snapshot s)
        {
            if (demo) { s.Status = ApoStatus.Ready; s.Notes = new List<string>(); return; }
            s.Status = s.Ep == null ? (EqualizerApo.IsInstalled ? ApoStatus.DeviceNotFound : ApoStatus.NotInstalled) : ApoSetupGuide.Recheck(s.Ep);
            try { s.Applied = s.Status == ApoStatus.NotInstalled ? null : EqualizerApo.Read(s.Ep); } catch { }
            try { s.Notes = s.Status == ApoStatus.NotInstalled ? new List<string>() : EqualizerApo.CheckConfig().Notes; } catch { s.Notes = new List<string>(); }
        }

        void ApplySnapshot(Snapshot s)
        {
            ep = s.Ep;
            status = s.Status;
            bypass = false;
            if (demo)
            {
                var bb = presets.FirstOrDefault(p => p.Name == "Bass Boost") ?? EqPresets.BuiltIn[1];
                cur = EqSettings.FromPreset(bb, 3);
                cur.Bands.Add(new EqBand(EqFilterType.Peak, 3000, 2.5, 1.41));   // demo: one parametric filter on top
                cur.Label = null;
                eqOn = true;
            }
            else if (s.Applied != null) { cur = s.Applied; eqOn = true; }
            else { cur = Saved(ep) ?? new EqSettings { Label = "Flat" }; eqOn = false; }
            configNotes.Children.Clear();
            foreach (var n in s.Notes ?? new List<string>())
            {
                var t = K.Note(n, true); t.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
                configNotes.Children.Add(t);
            }
            ShowStatus();
            ShowSettings();
        }

        // ================================================================== status / setup
        void ShowStatus()
        {
            string label = ep == null ? null : ep.DisplayName;
            bool ready = status == ApoStatus.Ready;
            bool none = outs.Count == 0 && !demo;
            HeaderRight.Children.Clear();
            Border pill;
            if (demo) pill = K.Pill(null, "Demo: nothing is written", "TextDim", "NeutralSoft");
            else if (ready && eqOn) pill = K.Pill(bypass ? G.Compare : G.Check, bypass ? "Bypassed" : "On", bypass ? "Warn" : "Good", bypass ? "WarnSoft" : "GoodSoft");
            else if (ready) pill = K.Pill(null, "Off", "TextDim", "NeutralSoft");
            else pill = K.Pill(G.Warning, status == ApoStatus.NotInstalled ? "Needs Equalizer APO" : "Not set up", "Warn", "WarnSoft");
            HeaderRight.Children.Add(pill);

            // no playback device at all: a calm empty state instead of an empty, disabled picker
            deviceRow.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
            noOutputs.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            if (demo) statusNote.Text = "Demo mode: the page acts as if Equalizer APO were set up. Nothing is written.";
            else statusNote.Text = ready ? (eqOn ? "Equalizer APO is processing this device. It keeps working after you close Perifericious."
                                                 : "Equalizer APO is ready for this device. Switch the EQ on to use it.")
                                         : EqualizerApo.Describe(status, label);
            statusNote.SetResourceReference(TextBlock.ForegroundProperty, ready || demo ? "TextFaint" : "TextDim");

            bool showSetup = !demo && !ready;
            setupCard.Visibility = showSetup ? Visibility.Visible : Visibility.Collapsed;
            // the setup card below already says what is missing: no second copy of it under the device picker
            statusNote.Visibility = showSetup || none ? Visibility.Collapsed : Visibility.Visible;
            editor.Visibility = ready || demo ? Visibility.Visible : Visibility.Collapsed;
            eqRow.Visibility = ready || demo ? Visibility.Visible : Visibility.Collapsed;
            silent = true;
            try { eqSwitch.IsChecked = eqOn; abSwitch.IsChecked = bypass; }
            finally { silent = false; }
            eqState.Text = eqOn ? (bypass ? "EQ bypassed" : "EQ on") : "EQ off";
            abSwitch.IsEnabled = eqOn;
            abRow.ToolTip = eqOn ? null : "Switch the EQ on first";
            ToolTipService.SetShowOnDisabled(abRow, true);
            if (showSetup) BuildSetup(label);
        }

        void BuildSetup(string label)
        {
            steps.Children.Clear();
            bool enh = status == ApoStatus.EnhancementsDisabled;
            int at = status == ApoStatus.NotInstalled ? 0 : status == ApoStatus.NotEnabledOnDevice ? 1 : 3;
            // one primary action: the download while Equalizer APO is missing, "Check again" once it is installed
            download.Visibility = setupNote.Visibility = steps.Visibility = enh ? Visibility.Collapsed : Visibility.Visible;
            if (at == 0 && !enh) { download.SetResourceReference(FrameworkElement.StyleProperty, "AccentBtn"); again.ClearValue(FrameworkElement.StyleProperty); }
            else { download.ClearValue(FrameworkElement.StyleProperty); again.SetResourceReference(FrameworkElement.StyleProperty, "AccentBtn"); }
            if (enh)
            {
                setupTitle.Text = "Turn on audio enhancements";
                setupText.Text = EqualizerApo.Describe(status, label);
                return;
            }
            setupTitle.Text = status == ApoStatus.NotInstalled ? "Set up Equalizer APO" : "Enable Equalizer APO for this device";
            setupText.Text = status == ApoStatus.NotInstalled
                ? "Free and open source. Takes a few minutes, once."
                : status == ApoStatus.DeviceNotFound ? "Pick a playback device above, or connect your headset."
                : "Equalizer APO is installed, but this device is not ticked in its Configurator yet.";
            var lines = ApoSetupGuide.Steps(label);
            for (int i = 0; i < lines.Length; i++)
            {
                bool done = i < at, now = i == at, last = i == lines.Length - 1;
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28 + K.S3) });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                // stepper: a 28 px badge per step, joined by a thin line down to the next one
                if (!last)
                {
                    var join = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(13, 28 + K.S1, 0, K.S1), CornerRadius = new CornerRadius(1) };
                    join.SetResourceReference(Border.BackgroundProperty, done ? "Good" : "StrokeStrong");
                    if (done) join.Opacity = 0.5;
                    g.Children.Add(join);
                }
                var n = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
                n.SetResourceReference(Border.BackgroundProperty, done ? "GoodSoft" : now ? "AccentGradientD" : "NeutralSoft");
                if (!done && !now) { n.BorderThickness = new Thickness(1); n.SetResourceReference(Border.BorderBrushProperty, "StrokeStrong"); }
                var nt = done ? K.Glyph(G.Check, 12, "Good") : K.T((i + 1).ToString(Inv), K.FsSmall, now ? "OnGradient" : "TextDim", FontWeights.Bold);
                nt.HorizontalAlignment = HorizontalAlignment.Center; nt.VerticalAlignment = VerticalAlignment.Center;
                n.Child = nt;
                g.Children.Add(n);
                var t = K.T(lines[i], K.FsBody, done ? "TextFaint" : now ? "Text" : "TextDim", now ? FontWeights.SemiBold : FontWeights.Normal);
                t.Margin = new Thickness(0, 5, 0, last ? 0 : K.S6);
                Grid.SetColumn(t, 1); g.Children.Add(t);
                steps.Children.Add(g);
            }
        }

        // ================================================================== editing
        void SetMode(bool parametric)
        {
            curve.Parametric = parametric;
            graphicBoxes.Visibility = ((FrameworkElement)graphicBoxes.Tag).Visibility = parametric ? Visibility.Collapsed : Visibility.Visible;
            paramPanel.Visibility = parametric ? Visibility.Visible : Visibility.Collapsed;
            ShowSettings();
            MarkSelectedBox();
        }

        /// <summary>Something in cur changed. commit: write soon (else live preview only). fromCurve: the user shaped the
        /// curve, so it is no longer the named preset.</summary>
        void OnEdited(bool commit, bool shape)
        {
            if (shape && cur.Label != null) { cur.Label = null; SyncPresetBox(); }
            if (!commit) { ShowAnalysis(); SyncParamTexts(); SyncGainTexts(); return; }
            ShowSettings();
            Save(ep, cur);
            ScheduleApply(false);
        }

        /// <summary>Pushes cur into every control (silently).</summary>
        void ShowSettings()
        {
            silent = true;
            try
            {
                curve.Settings = cur;
                boost.Value = cur.BoostDb;
                boostVal.Text = "+" + cur.BoostDb.ToString("0.#", Inv) + "\u00A0dB";
                SyncGainTexts();
                if (paramRows.Children.Count != cur.Bands.Count) BuildParamRows(); else SyncParamTexts();
                addBand.IsEnabled = cur.Bands.Count < EqualizerApo.MaxParametric;
                addBand.ToolTip = addBand.IsEnabled ? "Add a peak filter at 1 kHz" : "Equalizer APO takes up to " + EqualizerApo.MaxParametric + " filters";
                curveHint.Text = curve.Parametric
                    ? (cur.Bands.Count == 0 ? "No filters yet. Add one below: filters work on top of the 10 bands." : cur.Bands.Count + " of " + EqualizerApo.MaxParametric + " filters, on top of the 10 bands (the small dots).")
                    : "Drag a point up or down, or type a value below." + (cur.Bands.Count > 0 ? " (" + cur.Bands.Count + " extra filter" + (cur.Bands.Count == 1 ? "" : "s") + " in Advanced)" : "");
                SyncPresetBox();
            }
            finally { silent = false; }
            ShowAnalysis();
        }

        void SyncGainTexts()
        {
            for (int i = 0; i < 10; i++) if (!gainBoxes[i].IsKeyboardFocused) gainBoxes[i].Text = Fmt(cur.Gains[i]);
        }

        void ShowAnalysis()
        {
            EqHeadroom h;
            try { h = EqMath.Analyze(cur); } catch { return; }
            riskHost.Child = h.Risk == EqClipRisk.None ? K.Pill(G.Check, "No clipping", "Good", "GoodSoft")
                           : h.Risk == EqClipRisk.Low ? K.Pill(G.Warning, "Loud peaks may distort", "Warn", "WarnSoft")
                           : K.Pill(G.Warning, "Will distort when loud", "Bad", "BadSoft");
            riskHost.ToolTip = h.Summary + "\n" + EqualizerApo.NoLimiterNote + "\n(Preamp " + h.PreampDb.ToString("0.##", Inv) + " dB, EQ peak +" + h.PeakDb.ToString("0.##", Inv) + " dB)";
            // one line under the slider says what to do. The pill already warns, so the line stays a quiet note, except
            // at the level that can hurt (then it keeps the pill's colour)
            bool high = h.Risk != EqClipRisk.None && h.Risk != EqClipRisk.Low;
            string fg = high ? "Bad" : "TextFaint";
            riskGlyph.Text = high ? G.Warning : G.Info;
            riskGlyph.SetResourceReference(TextBlock.ForegroundProperty, fg);
            riskText.SetResourceReference(TextBlock.ForegroundProperty, fg);
            riskText.Text = h.Risk == EqClipRisk.None ? "Start at 0 and raise it slowly. Loud audio can damage hearing."
                          : h.Risk == EqClipRisk.Low ? "Raise it slowly. If loud parts crackle, turn it down a little."
                          : "Loud parts will crackle, and this level can hurt your ears. Try +3 dB or less.";
        }

        // ---- parametric rows (Advanced): badge in the point's colour, type, frequency, gain, width, remove
        static FrameworkElement ParamHeader()
        {
            var g = ParamGrid();
            string[] heads = { "", "Type", "Frequency", "Gain", "Width (Q)" };
            for (int i = 1; i < heads.Length; i++) { var c = K.Caption(heads[i]); c.Margin = new Thickness(2, 0, 0, K.S1); Grid.SetColumn(c, i); g.Children.Add(c); }
            return g;
        }

        static Grid ParamGrid()
        {
            // proportional columns with caps; a near-zero filler column takes what is left in a wide card, so the rows
            // fit a compact window and do not sprawl in a wide one
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28 + K.S2) });
            double[] weight = { 1.5, 1.1, 1, 1 }, max = { 170, 124, 110, 110 };
            for (int i = 0; i < weight.Length; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight[i], GridUnitType.Star), MinWidth = 64, MaxWidth = max[i] });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.001, GridUnitType.Star) });
            return g;
        }

        void BuildParamRows()
        {
            paramRows.Children.Clear();
            for (int i = 0; i < cur.Bands.Count; i++)
            {
                int idx = i;
                var g = ParamGrid(); g.Margin = new Thickness(0, 2, 0, 2);
                var badge = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
                badge.ToolTip = "Filter " + (i + 1) + ": the point with this number on the curve";
                var num = K.T((i + 1).ToString(Inv), K.FsSmall, "OnGradient", FontWeights.Bold);
                num.HorizontalAlignment = HorizontalAlignment.Center; num.VerticalAlignment = VerticalAlignment.Center;
                badge.Child = num;
                g.Children.Add(badge);
                var type = new ComboBox { MinWidth = 0, Margin = new Thickness(0, 0, K.S2, 0) };
                System.Windows.Automation.AutomationProperties.SetName(type, "Filter " + (i + 1) + " type");
                type.Items.Add(K.ComboItem("Peak", EqFilterType.Peak, "Raises or lowers a band around the frequency"));
                type.Items.Add(K.ComboItem("Low shelf", EqFilterType.LowShelf, "Raises or lowers everything below the frequency"));
                type.Items.Add(K.ComboItem("High shelf", EqFilterType.HighShelf, "Raises or lowers everything above the frequency"));
                type.SelectedIndex = (int)cur.Bands[i].Type;
                type.SelectionChanged += (o, e) => { if (silent || idx >= cur.Bands.Count) return; cur.Bands[idx].Type = (EqFilterType)((ComboBoxItem)type.SelectedItem).Tag; OnEdited(true, true); };
                Grid.SetColumn(type, 1); g.Children.Add(type);
                var f = NumberBox("Filter " + (i + 1) + " frequency in Hz", v => { if (idx < cur.Bands.Count) cur.Bands[idx].FreqHz = Math.Max(EqualizerApo.MinFreqHz, Math.Min(EqualizerApo.MaxFreqHz, v)); }, () => curve.Select(idx));
                var gn = NumberBox("Filter " + (i + 1) + " gain in dB", v => { if (idx < cur.Bands.Count) cur.Bands[idx].GainDb = ClampDb(v); }, () => curve.Select(idx));
                var q = NumberBox("Filter " + (i + 1) + " Q (higher is narrower)", v => { if (idx < cur.Bands.Count) cur.Bands[idx].Q = Math.Max(EqualizerApo.MinQ, Math.Min(EqualizerApo.MaxQ, Math.Round(v, 3))); }, () => curve.Select(idx));
                int col = 2;
                foreach (var tb in new[] { f, gn, q }) { tb.Margin = new Thickness(0, 0, K.S2, 0); Grid.SetColumn(tb, col++); g.Children.Add(tb); }
                var del = K.GlyphBtn(G.Delete, "Remove filter " + (i + 1), (o, e) => { if (idx < cur.Bands.Count) { cur.Bands.RemoveAt(idx); OnEdited(true, true); } });
                del.SetResourceReference(Control.ForegroundProperty, "TextDim");
                Grid.SetColumn(del, 5); g.Children.Add(del);
                paramRows.Children.Add(g);
            }
            SyncParamTexts();
        }

        void SyncParamTexts()
        {
            if (paramRows.Children.Count != cur.Bands.Count) return;
            for (int i = 0; i < cur.Bands.Count; i++)
            {
                var g = (Grid)paramRows.Children[i];
                var b = cur.Bands[i];
                var boxes = g.Children.OfType<TextBox>().ToList();
                if (!boxes[0].IsKeyboardFocused) boxes[0].Text = FmtHz(b.FreqHz);
                if (!boxes[1].IsKeyboardFocused) boxes[1].Text = Fmt(b.GainDb);
                if (!boxes[2].IsKeyboardFocused) boxes[2].Text = b.Q.ToString("0.###", Inv);
                var type = g.Children.OfType<ComboBox>().First();
                if (type.SelectedIndex != (int)b.Type) { bool was = silent; silent = true; type.SelectedIndex = (int)b.Type; silent = was; }
                // the badge takes the colour of its point on the curve (it follows the frequency)
                var badge = g.Children.OfType<Border>().First();
                var fill = new System.Windows.Media.SolidColorBrush(UiEqCurve.ColorAtHz(b.FreqHz)); fill.Freeze();
                badge.Background = fill;
            }
        }

        void AddBand()
        {
            if (cur.Bands.Count >= EqualizerApo.MaxParametric) return;
            cur.Bands.Add(new EqBand(EqFilterType.Peak, 1000, 0, 1.41));
            OnEdited(true, true);
            curve.Select(cur.Bands.Count - 1);
        }

        // ================================================================== on/off, A/B, writing
        void SetEqOn(bool on)
        {
            eqOn = on;
            if (!on && bypass) bypass = false;
            ShowStatus();
            if (demo || ep == null || status != ApoStatus.Ready) return;
            var e = ep; var s = cur.Clone();
            applyTimer.Stop();
            Write(e, on ? (Action)(() => EqualizerApo.Apply(s, e)) : () => EqualizerApo.Remove(e), on ? "The EQ is on." : "The EQ is off. Your curve is kept here.");
        }

        void SetBypass(bool on)
        {
            bypass = on;
            ShowStatus();
            if (demo || ep == null || status != ApoStatus.Ready || !eqOn) return;
            var e = ep; var s = cur.Clone();
            applyTimer.Stop();
            Write(e, on ? (Action)(() => EqualizerApo.Remove(e)) : () => EqualizerApo.Apply(s, e), null);
        }

        void ScheduleApply(bool now)
        {
            if (!CanWrite || bypass) return;
            applyTimer.Stop();
            if (now) ApplyNow(); else applyTimer.Start();
        }

        void ApplyNow()
        {
            if (!CanWrite || bypass) return;
            var e = ep; var s = cur.Clone();
            Write(e, () => EqualizerApo.Apply(s, e), null);
        }

        // All writes go through one sequential queue (never two at once), and a write that a newer one for the same
        // output has replaced is skipped: the last click wins, e.g. quick A/B flips.
        Task writeChain = Task.FromResult(true);
        int writeSeq;
        readonly Dictionary<string, int> latestWrite = new Dictionary<string, int>();

        void Write(ApoEndpoint target, Action a, string done)
        {
            string key = target == null ? "" : (target.Guid ?? "");
            int seq = ++writeSeq;
            lock (latestWrite) latestWrite[key] = seq;
            var job = writeChain.ContinueWith(prev =>
            {
                lock (latestWrite) { if (latestWrite[key] != seq) return false; }
                a();
                return true;
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            writeChain = job;
            job.ContinueWith(t =>
            {
                if (t.IsFaulted) ShowError("Equalizer: " + K.Friendly(t.Exception));
                else if (done != null && t.Result) ShowMessage(done, false);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        // ---- the curve kept per device while the EQ is off (settings file, one line)
        static string CurveKey(ApoEndpoint e) { return e == null ? null : "eq.curve." + UiSettings.Slug(e.Guid); }

        void Save(ApoEndpoint e, EqSettings s)
        {
            if (demo || e == null) return;
            var parts = new List<string> { s.BoostDb.ToString("0.##", Inv), string.Join(",", s.Gains.Select(g => g.ToString("0.##", Inv))) };
            parts.Add(string.Join(";", s.Bands.Select(b => EqBand.Code(b.Type) + ":" + b.FreqHz.ToString("0.##", Inv) + ":" + b.GainDb.ToString("0.##", Inv) + ":" + b.Q.ToString("0.###", Inv))));
            parts.Add((s.Label ?? "").Replace("|", " "));
            UiSettings.Set(CurveKey(e), string.Join("|", parts));
        }

        static EqSettings Saved(ApoEndpoint e)
        {
            var v = e == null ? null : UiSettings.Get(CurveKey(e), null);
            if (string.IsNullOrEmpty(v)) return null;
            try
            {
                var p = v.Split('|');
                var s = new EqSettings { BoostDb = double.Parse(p[0], Inv) };
                var g = p[1].Split(',').Select(x => double.Parse(x, Inv)).ToArray();
                if (g.Length != 10) return null;
                s.Gains = g;
                if (p.Length > 2 && p[2].Length > 0)
                    foreach (var b in p[2].Split(';'))
                    {
                        var f = b.Split(':'); EqFilterType t;
                        if (f.Length == 4 && EqBand.TryParseCode(f[0], out t)) s.Bands.Add(new EqBand(t, double.Parse(f[1], Inv), double.Parse(f[2], Inv), double.Parse(f[3], Inv)));
                    }
                if (p.Length > 3 && p[3].Length > 0) s.Label = p[3];
                return EqualizerApo.Sanitize(s);
            }
            catch { return null; }
        }

        // ================================================================== presets
        void FillPresets()
        {
            silent = true;
            try
            {
                presetBox.Items.Clear();
                var custom = K.ComboItem("Custom", null, "Your own curve, not saved as a preset");
                presetBox.Items.Add(custom);
                foreach (var grp in new[] { EqPresets.SourceBuiltIn, EqPresets.SourceIcue, EqPresets.SourceUser })
                {
                    var list = presets.Where(p => p.Source == grp).ToList();
                    if (list.Count == 0) continue;
                    var head = new ComboBoxItem { Content = K.Caption(grp == EqPresets.SourceUser ? "Yours" : grp == EqPresets.SourceIcue ? "From iCUE" : "Built-in"), IsEnabled = false, Opacity = 1, Padding = new Thickness(12, 10, 12, 2) };
                    presetBox.Items.Add(head);
                    foreach (var p in list)
                        presetBox.Items.Add(K.ComboItem(p.Name, p, grp == EqPresets.SourceUser ? "Your preset" : grp == EqPresets.SourceIcue ? "Imported from your iCUE presets" : "Built-in preset"));
                }
            }
            finally { silent = false; }
            if (presetProblems.Count > 0)
            {
                presetNote.Text = presetProblems.Count + " preset file" + (presetProblems.Count == 1 ? " was" : "s were") + " skipped: " + string.Join("; ", presetProblems.Take(3).Select(p => p.ToString()));
                presetNote.ToolTip = EqPresets.UserDir;
                presetNote.Visibility = Visibility.Visible;
            }
            else presetNote.Visibility = Visibility.Collapsed;
            SyncPresetBox();
        }

        EqPreset SelectedPreset { get { var it = presetBox.SelectedItem as ComboBoxItem; return it == null ? null : it.Tag as EqPreset; } }

        void SyncPresetBox()
        {
            bool was = silent; silent = true;
            try
            {
                ComboBoxItem pick = null;
                foreach (var o in presetBox.Items)
                {
                    var it = o as ComboBoxItem; var p = it == null ? null : it.Tag as EqPreset;
                    if (p != null && cur.Label != null && string.Equals(p.Name, cur.Label, StringComparison.OrdinalIgnoreCase)) { pick = it; break; }
                }
                if (pick == null && presetBox.Items.Count > 0) pick = (ComboBoxItem)presetBox.Items[0];
                ((ComboBoxItem)presetBox.Items[0]).Visibility = pick == presetBox.Items[0] ? Visibility.Visible : Visibility.Collapsed;
                presetBox.SelectedItem = pick;
            }
            catch { }
            finally { silent = was; }
            var sel = SelectedPreset;
            bool user = sel != null && sel.Source == EqPresets.SourceUser;
            renameBtn.IsEnabled = deleteBtn.IsEnabled = user;
            renameBtn.ToolTip = user ? "Rename this preset" : "Only your own presets can be renamed";
            deleteBtn.ToolTip = user ? "Delete this preset" : "Only your own presets can be deleted";
            ToolTipService.SetShowOnDisabled(renameBtn, true); ToolTipService.SetShowOnDisabled(deleteBtn, true);
        }

        void OnPresetPicked()
        {
            if (silent) return;
            var p = SelectedPreset;
            if (p == null) { SyncPresetBox(); return; }   // a group heading or "Custom": nothing to load
            cur = EqSettings.FromPreset(p, cur.BoostDb);
            OnEdited(true, false);
        }

        void StartName(bool rename)
        {
            var sel = SelectedPreset;
            if (rename && (sel == null || sel.Source != EqPresets.SourceUser)) return;
            renaming = rename;
            nameBox.Text = rename ? sel.Name : (cur.Label ?? "My EQ");
            nameOk.Content = rename ? "Rename" : "Save";
            nameRow.Visibility = Visibility.Visible;
            nameBox.Focus(); nameBox.SelectAll();
        }

        void CancelName() { nameRow.Visibility = Visibility.Collapsed; }

        void FinishName()
        {
            string name = (nameBox.Text ?? "").Trim();
            if (name.Length == 0) { nameBox.Focus(); return; }
            var sel = SelectedPreset;
            string old = renaming && sel != null ? sel.Name : null;
            var p = new EqPreset(name, (double[])cur.Gains.Clone(), EqPresets.SourceUser) { Bands = cur.Bands.Select(b => b.Clone()).ToList() };
            bool rn = renaming;
            Task.Run(() => rn ? EqPresets.RenameUser(old, name) : EqPresets.SaveUser(p, false)).ContinueWith(t =>
            {
                if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); nameBox.Focus(); return; }
                CancelName();
                if (!rn || string.Equals(cur.Label, old, StringComparison.OrdinalIgnoreCase)) cur.Label = t.Result.Name;
                Save(ep, cur);
                ReloadPresets(rn ? "Renamed to \"" + t.Result.Name + "\"." : "Saved as \"" + t.Result.Name + "\".");
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        void DeletePreset()
        {
            var sel = SelectedPreset;
            if (sel == null || sel.Source != EqPresets.SourceUser) return;
            string name = sel.Name;
            UiMainWindow.Ask("Delete \"" + name + "\"?", "The preset file is deleted from your presets folder. This cannot be undone. The current curve stays as it is.", "Delete", () =>
                Task.Run(() => EqPresets.DeleteUser(name)).ContinueWith(t =>
                {
                    if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); return; }
                    if (string.Equals(cur.Label, name, StringComparison.OrdinalIgnoreCase)) { cur.Label = null; Save(ep, cur); }
                    ReloadPresets("Deleted \"" + name + "\".");
                }, CancellationToken.None, TaskContinuationOptions.None, ui));
        }

        void ImportPreset()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "EQ preset (*.json)|*.json|All files (*.*)|*.*", Title = "Import an EQ preset" };
            if (dlg.ShowDialog(Window.GetWindow(Root)) != true) return;
            string path = dlg.FileName;
            Task.Run(() => EqPresets.Import(path)).ContinueWith(t =>
            {
                if (t.IsFaulted) { ShowError(K.Friendly(t.Exception)); return; }
                cur = EqSettings.FromPreset(t.Result, cur.BoostDb);
                OnEdited(true, false);
                ReloadPresets("Imported \"" + t.Result.Name + "\".");
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        void ExportPreset()
        {
            var sel = SelectedPreset;
            var p = sel != null ? sel.Clone() : new EqPreset(cur.Label ?? "My EQ", (double[])cur.Gains.Clone(), EqPresets.SourceUser) { Bands = cur.Bands.Select(b => b.Clone()).ToList() };
            var dlg = new Microsoft.Win32.SaveFileDialog { Filter = "EQ preset (*.json)|*.json", FileName = UiSettings.Slug(p.Name) + ".json", Title = "Export the EQ preset" };
            if (dlg.ShowDialog(Window.GetWindow(Root)) != true) return;
            string path = dlg.FileName;
            Task.Run(() => EqPresets.Export(p, path)).ContinueWith(t =>
            {
                if (t.IsFaulted) ShowError(K.Friendly(t.Exception));
                else ShowMessage("Exported \"" + p.Name + "\" to " + path + ".", false);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        void ReloadPresets(string done)
        {
            Task.Run(() => { var pr = new List<EqPresetProblem>(); var l = EqPresets.LoadAll(pr); return Tuple.Create(l, pr); }).ContinueWith(t =>
            {
                if (!t.IsFaulted) { presets = t.Result.Item1; presetProblems = t.Result.Item2; FillPresets(); }
                if (done != null) ShowMessage(done, false);
            }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }
    }
}

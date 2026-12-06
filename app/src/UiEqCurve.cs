// UiEqCurve.cs - the equalizer curve editor: a log-frequency / dB plot of the combined response (EqMath.ResponseDb) with
// draggable points. Graphic mode: 10 points that move up/down (0.5 dB steps). Parametric mode: the parametric bands move
// freely (x = frequency, y = gain), the mouse wheel changes Q. Keyboard: Left/Right pick a point, Up/Down +/-0.5 dB
// (PageUp/PageDown +/-3 dB), Home = 0 dB; in parametric mode Shift+Left/Right move the frequency and +/- change Q.
// Double-click a point = 0 dB. Drawn in OnRender with theme brushes, repainted on theme change. C# 5, ASCII only.
//
// Look (docs\Design.md, "Neon arcade"): the plot is an inset "screen" (Bg on the Card) with a quiet grid. The curve is a
// WordmarkGradient stroke (3 stops: in light the 2-stop AccentLine went grey-violet in the middle) over a soft AccentArea
// fill, with a wide faint copy of the stroke under it as a cheap neon glow (no effects: software rendering). Each point
// takes the colour of the signature gradient at its frequency. The point under the mouse, being dragged, or selected with
// the keyboard gets a translucent halo and a small readout (frequency, gain, Q); the keyboard-selected point also gets the
// cyan Focus ring. Brushes come from theme keys on every paint (gradients stretched across the plot are cached).
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Perifericious
{
    sealed class UiEqCurve : FrameworkElement
    {
        // the 10 bands sit on an even grid: half an octave of margin at each end
        static readonly double FMin = EqualizerApo.Bands[0] / Math.Sqrt(2), FMax = EqualizerApo.Bands[EqualizerApo.Bands.Length - 1] * Math.Sqrt(2);
        const double DbRange = 12;
        /// <summary>Left / right padding of the plot (the page lines its per-band boxes up under the band columns).</summary>
        public const double PadL = 36, PadR = 4;
        const double PadT = 14, PadB = 26, HitRadius = 14, ScreenRadius = 12;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        EqSettings s = new EqSettings();
        bool parametric;
        int selected = -1, dragging = -1, hover = -1;

        /// <summary>Raised while a point moves (live).</summary>
        public event Action Changed;
        /// <summary>Raised when a move is finished (mouse up, key press): the moment to write.</summary>
        public event Action Committed;
        /// <summary>Raised when the selected point changes (index into Gains or Bands, -1 = none).</summary>
        public event Action SelectionChanged;

        public UiEqCurve()
        {
            Height = 248;
            Focusable = true;
            FocusVisualStyle = null;   // the selected point shows focus instead
            ClipToBounds = true;
            SnapsToDevicePixels = true;
            System.Windows.Automation.AutomationProperties.SetName(this, "Equalizer curve. Left and Right pick a band, Up and Down change its level.");
            UiTheme.Changed += InvalidateVisual;
            GotKeyboardFocus += (o, e) => { if (selected < 0) Select(0); InvalidateVisual(); };
            LostKeyboardFocus += (o, e) => InvalidateVisual();
        }

        public EqSettings Settings
        {
            get { return s; }
            set { s = value ?? new EqSettings(); if (selected >= Count) selected = Count - 1; if (hover >= Count) hover = -1; InvalidateVisual(); }
        }

        public bool Parametric
        {
            get { return parametric; }
            set { if (parametric == value) return; parametric = value; selected = Count > 0 ? 0 : -1; hover = -1; InvalidateVisual(); Raise(SelectionChanged); }
        }

        public int Selected { get { return selected; } }

        int Count { get { return parametric ? (s.Bands == null ? 0 : s.Bands.Count) : s.Gains.Length; } }

        public void Select(int i)
        {
            i = Count == 0 ? -1 : Math.Max(0, Math.Min(Count - 1, i));
            if (i == selected) return;
            selected = i; InvalidateVisual(); Raise(SelectionChanged);
        }

        static void Raise(Action a) { if (a != null) a(); }

        // ------------------------------------------------------------------ colour of a frequency
        /// <summary>The signature gradient's colour at a frequency (pink at the bass end, cyan at the treble end): the
        /// colour of that point on the curve. The page uses it for the parametric filter badges.</summary>
        public static Color ColorAtHz(double hz)
        {
            double t = Math.Log(Math.Max(1, hz) / FMin) / Math.Log(FMax / FMin);
            return ColorAt(UiTheme.Brush("AccentGradient") as GradientBrush, t);
        }

        static Color ColorAt(GradientBrush g, double t)
        {
            if (g == null || g.GradientStops.Count == 0) return UiTheme.Pink;
            t = Math.Max(0, Math.Min(1, t));
            var st = g.GradientStops;
            GradientStop a = st[0], b = st[st.Count - 1];
            for (int i = 0; i < st.Count; i++)
            {
                if (st[i].Offset <= t && st[i].Offset >= a.Offset) a = st[i];
                if (st[i].Offset >= t && st[i].Offset <= b.Offset) b = st[i];
            }
            double span = b.Offset - a.Offset, k = span <= 0 ? 0 : (t - a.Offset) / span;
            return Color.FromRgb(Mix(a.Color.R, b.Color.R, k), Mix(a.Color.G, b.Color.G, k), Mix(a.Color.B, b.Color.B, k));
        }

        static byte Mix(byte a, byte b, double k) { return (byte)Math.Round(a + (b - a) * k); }

        static Brush Solid(Color c, byte alpha) { var b = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B)); b.Freeze(); return b; }

        // ------------------------------------------------------------------ geometry
        Rect Plot { get { return new Rect(PadL, PadT, Math.Max(10, ActualWidth - PadL - PadR), Math.Max(10, ActualHeight - PadT - PadB)); } }

        double X(double hz) { var p = Plot; return p.Left + p.Width * Math.Log(hz / FMin) / Math.Log(FMax / FMin); }
        double Hz(double x) { var p = Plot; return FMin * Math.Pow(FMax / FMin, (x - p.Left) / p.Width); }
        double Y(double db) { var p = Plot; return p.Top + p.Height * (DbRange - Math.Max(-DbRange - 1, Math.Min(DbRange + 1, db))) / (2 * DbRange); }
        double Db(double y) { var p = Plot; return DbRange - (y - p.Top) / p.Height * 2 * DbRange; }

        double HzOf(int i) { return parametric ? s.Bands[i].FreqHz : EqualizerApo.Bands[i]; }

        Point PointOf(int i)
        {
            if (parametric) { var b = s.Bands[i]; return new Point(X(b.FreqHz), Y(b.GainDb)); }
            return new Point(X(EqualizerApo.Bands[i]), Y(s.Gains[i]));
        }

        int HitTest(Point p)
        {
            int best = -1; double bd = HitRadius * HitRadius;
            for (int i = 0; i < Count; i++)
            {
                var q = PointOf(i);
                // graphic: the whole column is the handle (x distance only); parametric: the point itself
                double d = (q.X - p.X) * (q.X - p.X) + (parametric ? (q.Y - p.Y) * (q.Y - p.Y) : 0);
                if (d <= bd) { bd = d; best = i; }
            }
            return best;
        }

        /// <summary>The point that shows its halo and readout: dragged, else hovered, else selected with the keyboard.</summary>
        int Active { get { return dragging >= 0 ? dragging : hover >= 0 ? hover : IsKeyboardFocused ? selected : -1; } }

        // ------------------------------------------------------------------ drawing
        Brush B(string key) { return (TryFindResource(key) as Brush) ?? Brushes.Gray; }

        // the theme's gradients are relative to each shape's bounds (a flat curve has no height, so a relative gradient
        // would not paint it): stretch a copy across the plot instead. Cached until the theme or the width changes.
        Brush lineSrc, areaSrc, lineAbs, glowAbs, areaAbs;
        double absL = double.NaN, absR = double.NaN;

        static Brush Across(Brush src, double left, double right, double opacity)
        {
            var g = src as LinearGradientBrush;
            if (g == null) return src;
            var c = g.Clone();
            c.MappingMode = BrushMappingMode.Absolute;
            c.StartPoint = new Point(left, 0); c.EndPoint = new Point(right, 0);
            c.Opacity = opacity;
            c.Freeze();
            return c;
        }

        void EnsureBrushes(Rect p)
        {
            Brush l = B("WordmarkGradient"), a = B("AccentArea");
            if (l == lineSrc && a == areaSrc && p.Left == absL && p.Right == absR) return;
            lineSrc = l; areaSrc = a; absL = p.Left; absR = p.Right;
            lineAbs = Across(l, p.Left, p.Right, 1);
            glowAbs = Across(l, p.Left, p.Right, 0.22);
            areaAbs = Across(a, p.Left, p.Right, 1);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var p = Plot;
            if (p.Width < 20 || p.Height < 20) return;
            double dpi = 1;
            try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var face = new Typeface(UiTheme.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var bold = new Typeface(UiTheme.Font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            Brush faint = B("TextFaint"), stroke = B("Stroke"), strong = B("StrokeStrong"), card = B("Card");
            EnsureBrushes(p);

            // the screen: an inset panel (page background on the card) with a 1 px frame
            var screen = new Rect(Math.Round(p.Left) + 0.5, Math.Round(p.Top) + 0.5, Math.Round(p.Width) - 1, Math.Round(p.Height) - 1);
            var frame = new Pen(stroke, 1); frame.Freeze();
            dc.DrawRoundedRectangle(B("Bg"), frame, screen, ScreenRadius, ScreenRadius);
            var clip = new RectangleGeometry(p, ScreenRadius, ScreenRadius); clip.Freeze();
            dc.PushClip(clip);

            // the column under the mouse (graphic mode: the whole column is the handle)
            int act = Active;
            if (!parametric && act >= 0 && (dragging >= 0 || hover >= 0))
            {
                double cw = p.Width / EqualizerApo.Bands.Length, cx = X(EqualizerApo.Bands[act]);
                dc.DrawRectangle(B("Hover"), null, new Rect(cx - cw / 2, p.Top, cw, p.Height));
            }

            // grid: +-6 and band columns quiet (dashed), 0 dB stronger; +-12 are the screen edges
            var grid = new Pen(stroke, 1) { DashStyle = new DashStyle(new double[] { 2, 3 }, 0) }; grid.Freeze();
            var zero = new Pen(strong, 1); zero.Freeze();
            for (int i = 0; i < EqualizerApo.Bands.Length; i++)
            {
                double x = Math.Round(X(EqualizerApo.Bands[i])) + 0.5;
                dc.DrawLine(grid, new Point(x, p.Top), new Point(x, p.Bottom));
            }
            foreach (var db in new[] { 6, -6 })
            {
                double y = Math.Round(Y(db)) + 0.5;
                dc.DrawLine(grid, new Point(p.Left, y), new Point(p.Right, y));
            }
            double yz = Math.Round(Y(0)) + 0.5;
            dc.DrawLine(zero, new Point(p.Left, yz), new Point(p.Right, yz));

            // friendly ends of the frequency axis, inside the screen
            var bass = Text("BASS", bold, faint, dpi, 10);
            dc.DrawText(bass, new Point(p.Left + 12, p.Bottom - 8 - bass.Height));
            var treble = Text("TREBLE", bold, faint, dpi, 10);
            dc.DrawText(treble, new Point(p.Right - 12 - treble.Width, p.Bottom - 8 - treble.Height));

            // response curve, filled towards 0 dB, over a wide faint copy of itself (the neon glow)
            var line = new StreamGeometry();
            var fill = new StreamGeometry();
            int n = Math.Max(60, (int)(p.Width / 3));
            using (var lc = line.Open())
            using (var fc = fill.Open())
            {
                double y0 = Y(0);
                fc.BeginFigure(new Point(p.Left, y0), true, true);
                for (int i = 0; i <= n; i++)
                {
                    double x = p.Left + p.Width * i / n;
                    double y = Y(EqMath.ResponseDb(s, Hz(x)));
                    if (i == 0) lc.BeginFigure(new Point(x, y), false, false); else lc.LineTo(new Point(x, y), true, true);
                    fc.LineTo(new Point(x, y), true, false);
                }
                fc.LineTo(new Point(p.Right, y0), true, false);
            }
            line.Freeze(); fill.Freeze();
            dc.DrawGeometry(areaAbs, null, fill);
            var glow = new Pen(glowAbs, 8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; glow.Freeze();
            dc.DrawGeometry(null, glow, line);
            var curve = new Pen(lineAbs, 2.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; curve.Freeze();
            dc.DrawGeometry(null, curve, line);
            dc.Pop();

            // axis labels: dB on the left, Hz under the screen
            foreach (var db in new[] { 12, 6, 0, -6, -12 })
            {
                double y = Y(db);
                string txt = db == 0 ? "0 dB" : (db > 0 ? "+" : "\u2212") + Math.Abs(db).ToString(Inv);
                var t = Text(txt, face, faint, dpi);
                double ty = Math.Max(p.Top - 2, Math.Min(p.Bottom - t.Height + 2, y - t.Height / 2));   // +-12 sit inside the edges
                dc.DrawText(t, new Point(p.Left - 6 - t.Width, ty));
            }
            for (int i = 0; i < EqualizerApo.Bands.Length; i++)
            {
                int hz = EqualizerApo.Bands[i];
                double x = X(hz);
                bool on = !parametric && i == act;
                var t = Text(hz >= 1000 ? (hz / 1000) + "k" : hz.ToString(Inv), on ? bold : face, on ? B("Text") : faint, dpi);
                dc.DrawText(t, new Point(x - t.Width / 2, p.Bottom + 6));
            }
            var hzUnit = Text("Hz", face, faint, dpi);
            dc.DrawText(hzUnit, new Point(p.Left - 6 - hzUnit.Width, p.Bottom + 6));

            // points: graphic points (small and quiet in parametric mode), parametric points numbered
            var ring = new Pen(card, 2); ring.Freeze();
            var dim = new Pen(strong, 1.5); dim.Freeze();
            var grad = B("AccentGradient") as GradientBrush;
            double tw = Math.Log(FMax / FMin);
            for (int i = 0; i < s.Gains.Length; i++)
            {
                var q = new Point(X(EqualizerApo.Bands[i]), Y(s.Gains[i]));
                if (parametric) { dc.DrawEllipse(card, dim, q, 3.5, 3.5); continue; }
                var c = ColorAt(grad, Math.Log(EqualizerApo.Bands[i] / FMin) / tw);
                Handle(dc, q, c, 6.5, i == selected, i == act, ring, null);
            }
            if (s.Bands != null)
                for (int i = 0; i < s.Bands.Count; i++)
                {
                    var q = new Point(X(s.Bands[i].FreqHz), Y(s.Bands[i].GainDb));
                    if (!parametric) { dc.DrawEllipse(card, dim, q, 3.5, 3.5); continue; }
                    var c = ColorAt(grad, Math.Log(s.Bands[i].FreqHz / FMin) / tw);
                    Handle(dc, q, c, 9, i == selected, i == act, ring, Text((i + 1).ToString(Inv), bold, B("OnGradient"), dpi, 11));
                }

            if (act >= 0 && act < Count) Readout(dc, act, face, dpi);
        }

        void Handle(DrawingContext dc, Point q, Color c, double r, bool sel, bool active, Pen ring, FormattedText label)
        {
            if (active)
            {
                dc.DrawEllipse(Solid(c, 0x26), null, q, r + 10, r + 10);
                dc.DrawEllipse(Solid(c, 0x40), null, q, r + 5, r + 5);
            }
            if (sel && IsKeyboardFocused)
            {
                var focus = new Pen(B("Focus"), 2); focus.Freeze();
                dc.DrawEllipse(null, focus, q, r + 5, r + 5);
            }
            double rr = sel || active ? r + 1.5 : r;
            dc.DrawEllipse(Solid(c, 0xFF), ring, q, rr, rr);
            if (label != null) dc.DrawText(label, new Point(q.X - label.Width / 2, q.Y - label.Height / 2));
            else if (sel || active) dc.DrawEllipse(B("ThumbFill"), null, q, 2.5, 2.5);
        }

        /// <summary>Small floating label over the active point: frequency, gain (and Q in parametric mode).</summary>
        void Readout(DrawingContext dc, int i, Typeface face, double dpi)
        {
            var q = PointOf(i);
            double gain = parametric ? s.Bands[i].GainDb : s.Gains[i];
            string txt = FmtHz(HzOf(i)) + "   " + FmtDb(gain) + (parametric ? "   Q " + s.Bands[i].Q.ToString("0.##", Inv) : "");
            var t = Text(txt, face, B("Text"), dpi, K.FsSmall);
            double w = t.Width + 16, h = t.Height + 8, r = parametric ? 9 : 7;
            double x = Math.Max(1, Math.Min(ActualWidth - w - 1, q.X - w / 2));
            double y = q.Y - r - 12 - h;
            if (y < 1) y = q.Y + r + 12;
            var box = new Rect(Math.Round(x) + 0.5, Math.Round(y) + 0.5, Math.Round(w), Math.Round(h));
            var pen = new Pen(B("StrokeStrong"), 1); pen.Freeze();
            dc.DrawRoundedRectangle(B("Raised"), pen, box, 8, 8);
            dc.DrawText(t, new Point(box.Left + 8, box.Top + 4));
        }

        static string FmtHz(double hz) { return hz >= 1000 ? (hz / 1000).ToString("0.##", Inv) + " kHz" : hz.ToString("0.#", Inv) + " Hz"; }
        static string FmtDb(double v) { v = Math.Round(v, 1); return (v > 0 ? "+" : v < 0 ? "\u2212" : "") + Math.Abs(v).ToString("0.#", Inv) + " dB"; }

        static FormattedText Text(string s, Typeface face, Brush b, double dpi, double size = K.FsCaption)
        {
            return new FormattedText(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, b, dpi);
        }

        // ------------------------------------------------------------------ editing
        static double Snap(double v, double step) { return Math.Round(v / step) * step; }
        static double Clamp(double v, double lo, double hi) { return Math.Max(lo, Math.Min(hi, v)); }

        static double RoundHz(double hz)
        {
            double step = hz < 100 ? 1 : hz < 1000 ? 5 : hz < 10000 ? 50 : 100;
            return Clamp(Snap(hz, step), EqualizerApo.MinFreqHz, EqualizerApo.MaxFreqHz);
        }

        void SetGain(int i, double db)
        {
            db = Clamp(Snap(db, 0.5), EqualizerApo.MinGainDb, EqualizerApo.MaxGainDb);
            if (parametric) s.Bands[i].GainDb = db; else s.Gains[i] = db;
        }

        double GainOf(int i) { return parametric ? s.Bands[i].GainDb : s.Gains[i]; }

        void Changed1() { InvalidateVisual(); Raise(Changed); }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            var p = e.GetPosition(this);
            int i = HitTest(p);
            if (i < 0) return;
            Select(i);
            if (e.ClickCount == 2)
            {
                SetGain(i, 0); Changed1(); Raise(Committed);
                e.Handled = true; return;
            }
            dragging = i;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (dragging < 0)
            {
                int h = HitTest(p);
                Cursor = h >= 0 ? (parametric ? Cursors.SizeAll : Cursors.SizeNS) : null;
                if (h != hover) { hover = h; InvalidateVisual(); }
                return;
            }
            SetGain(dragging, Db(p.Y));
            if (parametric) s.Bands[dragging].FreqHz = RoundHz(Hz(Clamp(p.X, Plot.Left, Plot.Right)));
            Changed1();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            if (hover >= 0) { hover = -1; InvalidateVisual(); }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (dragging < 0) return;
            dragging = -1;
            ReleaseMouseCapture();
            hover = HitTest(e.GetPosition(this));
            InvalidateVisual();
            Raise(Committed);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (dragging >= 0) { dragging = -1; InvalidateVisual(); Raise(Committed); }
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (!parametric) return;
            int i = HitTest(e.GetPosition(this));
            if (i < 0) i = selected;
            if (i < 0) return;
            Select(i);
            var b = s.Bands[i];
            b.Q = Math.Round(Clamp(e.Delta > 0 ? b.Q * 1.15 : b.Q / 1.15, EqualizerApo.MinQ, EqualizerApo.MaxQ), 3);
            Changed1(); Raise(Committed);
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Count == 0) return;
            int i = Math.Max(0, selected);
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            bool edit = true;
            switch (e.Key)
            {
                case Key.Left:
                case Key.Right:
                    int dir = e.Key == Key.Left ? -1 : 1;
                    if (parametric && shift) { var b = s.Bands[i]; b.FreqHz = RoundHz(b.FreqHz * Math.Pow(2, dir / 12.0)); }
                    else { Select(i + dir); edit = false; }
                    break;
                case Key.Up: SetGain(i, GainOf(i) + 0.5); break;
                case Key.Down: SetGain(i, GainOf(i) - 0.5); break;
                case Key.PageUp: SetGain(i, GainOf(i) + 3); break;
                case Key.PageDown: SetGain(i, GainOf(i) - 3); break;
                case Key.Home: SetGain(i, 0); break;
                case Key.OemPlus: case Key.Add:
                    if (!parametric) return;
                    s.Bands[i].Q = Math.Round(Clamp(s.Bands[i].Q * 1.15, EqualizerApo.MinQ, EqualizerApo.MaxQ), 3); break;
                case Key.OemMinus: case Key.Subtract:
                    if (!parametric) return;
                    s.Bands[i].Q = Math.Round(Clamp(s.Bands[i].Q / 1.15, EqualizerApo.MinQ, EqualizerApo.MaxQ), 3); break;
                default: return;
            }
            e.Handled = true;
            if (edit) { Changed1(); Raise(Committed); }
        }
    }
}

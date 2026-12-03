// UiEqCurve.cs - the equalizer curve editor: a log-frequency / dB plot of the combined response (EqMath.ResponseDb) with
// draggable points. Graphic mode: 10 points that move up/down (0.5 dB steps). Parametric mode: the parametric bands move
// freely (x = frequency, y = gain), the mouse wheel changes Q. Keyboard: Left/Right pick a point, Up/Down +/-0.5 dB
// (PageUp/PageDown +/-3 dB), Home = 0 dB; in parametric mode Shift+Left/Right move the frequency and +/- change Q.
// Double-click a point = 0 dB. Drawn in OnRender with theme brushes, repainted on theme change. C# 5, ASCII only.
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenPeriph
{
    sealed class UiEqCurve : FrameworkElement
    {
        // the 10 bands sit on an even grid: half an octave of margin at each end
        static readonly double FMin = EqualizerApo.Bands[0] / Math.Sqrt(2), FMax = EqualizerApo.Bands[EqualizerApo.Bands.Length - 1] * Math.Sqrt(2);
        const double DbRange = 12;
        const double PadL = 36, PadR = 12, PadT = 10, PadB = 22, HitRadius = 14;

        EqSettings s = new EqSettings();
        bool parametric;
        int selected = -1, dragging = -1;

        /// <summary>Raised while a point moves (live).</summary>
        public event Action Changed;
        /// <summary>Raised when a move is finished (mouse up, key press): the moment to write.</summary>
        public event Action Committed;
        /// <summary>Raised when the selected point changes (index into Gains or Bands, -1 = none).</summary>
        public event Action SelectionChanged;

        public UiEqCurve()
        {
            Height = 220;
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
            set { s = value ?? new EqSettings(); if (selected >= Count) selected = Count - 1; InvalidateVisual(); }
        }

        public bool Parametric
        {
            get { return parametric; }
            set { if (parametric == value) return; parametric = value; selected = Count > 0 ? 0 : -1; InvalidateVisual(); Raise(SelectionChanged); }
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

        // ------------------------------------------------------------------ geometry
        Rect Plot { get { return new Rect(PadL, PadT, Math.Max(10, ActualWidth - PadL - PadR), Math.Max(10, ActualHeight - PadT - PadB)); } }

        double X(double hz) { var p = Plot; return p.Left + p.Width * Math.Log(hz / FMin) / Math.Log(FMax / FMin); }
        double Hz(double x) { var p = Plot; return FMin * Math.Pow(FMax / FMin, (x - p.Left) / p.Width); }
        double Y(double db) { var p = Plot; return p.Top + p.Height * (DbRange - Math.Max(-DbRange - 1, Math.Min(DbRange + 1, db))) / (2 * DbRange); }
        double Db(double y) { var p = Plot; return DbRange - (y - p.Top) / p.Height * 2 * DbRange; }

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

        // ------------------------------------------------------------------ drawing
        Brush B(string key) { return (TryFindResource(key) as Brush) ?? Brushes.Gray; }

        protected override void OnRender(DrawingContext dc)
        {
            var p = Plot;
            if (p.Width < 20 || p.Height < 20) return;
            double dpi = 1;
            try { dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var face = new Typeface(UiTheme.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            Brush faint = B("TextFaint"), stroke = B("Stroke"), strong = B("StrokeStrong"), accent = B("Accent"), card = B("Card");
            var grid = new Pen(stroke, 1); grid.Freeze();
            var zero = new Pen(strong, 1); zero.Freeze();

            // horizontal grid + dB labels
            foreach (var db in new[] { 12, 6, 0, -6, -12 })
            {
                double y = Math.Round(Y(db)) + 0.5;
                dc.DrawLine(db == 0 ? zero : grid, new Point(p.Left, y), new Point(p.Right, y));
                var t = Text((db > 0 ? "+" : "") + db.ToString(CultureInfo.InvariantCulture), face, faint, dpi);
                dc.DrawText(t, new Point(p.Left - 8 - t.Width, y - t.Height / 2));
            }
            // band columns + frequency labels
            for (int i = 0; i < EqualizerApo.Bands.Length; i++)
            {
                int hz = EqualizerApo.Bands[i];
                double x = Math.Round(X(hz)) + 0.5;
                dc.DrawLine(grid, new Point(x, p.Top), new Point(x, p.Bottom));
                var t = Text(hz >= 1000 ? (hz / 1000) + "k" : hz.ToString(CultureInfo.InvariantCulture), face, faint, dpi);
                dc.DrawText(t, new Point(x - t.Width / 2, p.Bottom + 5));
            }

            // response curve, filled towards 0 dB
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
            var soft = B("AccentSoft");
            dc.PushClip(new RectangleGeometry(p));
            dc.DrawGeometry(soft, null, fill);
            var curve = new Pen(accent, 2) { LineJoin = PenLineJoin.Round }; curve.Freeze();
            dc.DrawGeometry(null, curve, line);
            dc.Pop();

            // handles: graphic points (faint in parametric mode), parametric points numbered
            var ring = new Pen(card, 2); ring.Freeze();
            var dim = new Pen(strong, 1.5); dim.Freeze();
            for (int i = 0; i < s.Gains.Length; i++)
            {
                var q = new Point(X(EqualizerApo.Bands[i]), Y(s.Gains[i]));
                if (parametric) dc.DrawEllipse(card, dim, q, 3.5, 3.5);
                else Handle(dc, q, i == selected, accent, ring);
            }
            if (s.Bands != null)
                for (int i = 0; i < s.Bands.Count; i++)
                {
                    var q = new Point(X(s.Bands[i].FreqHz), Y(s.Bands[i].GainDb));
                    if (!parametric) { dc.DrawEllipse(card, dim, q, 3.5, 3.5); continue; }
                    Handle(dc, q, i == selected, accent, ring);
                    var t = Text((i + 1).ToString(CultureInfo.InvariantCulture), face, B("AccentText"), dpi, 10);
                    dc.DrawText(t, new Point(q.X - t.Width / 2, q.Y - t.Height / 2));
                }
        }

        void Handle(DrawingContext dc, Point q, bool sel, Brush accent, Pen ring)
        {
            double r = parametric ? 8 : 6;
            if (sel && IsKeyboardFocused)
            {
                var focus = new Pen(accent, 2); focus.Freeze();
                dc.DrawEllipse(null, focus, q, r + 4, r + 4);
            }
            dc.DrawEllipse(accent, ring, q, sel ? r + 1 : r, sel ? r + 1 : r);
        }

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
                Cursor = HitTest(p) >= 0 ? (parametric ? Cursors.SizeAll : Cursors.SizeNS) : null;
                return;
            }
            SetGain(dragging, Db(p.Y));
            if (parametric) s.Bands[dragging].FreqHz = RoundHz(Hz(Clamp(p.X, Plot.Left, Plot.Right)));
            Changed1();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (dragging < 0) return;
            dragging = -1;
            ReleaseMouseCapture();
            Raise(Committed);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            if (dragging >= 0) { dragging = -1; Raise(Committed); }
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

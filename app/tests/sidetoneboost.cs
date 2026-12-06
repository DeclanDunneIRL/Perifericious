using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using Perifericious;

// Sidetone boost engine (src\Audio\SidetoneBoost.cs).
//   build.ps1 -Test sidetoneboost -Src Audio\MicMonitor.cs,Audio\SidetoneBoost.cs
//   test-sidetoneboost.exe --dsp            offline, no devices: unity at 0 dB, +6 dB = x2, limiter ceiling at +18 dB with
//                                           full-scale input, gain glide has no big steps, silence stays silence,
//                                           NaN/Inf input becomes silence, gain clamp, mono downmix/upmix.
//                                           Exits non-zero on failure.
//   test-sidetoneboost.exe --list           read-only: the headset pairs the boost may target.
//   test-sidetoneboost.exe --live <name>    OPENS THE HEADSET MIC AND PLAYS IT INTO THE SAME HEADSET: runs the boost and
//                                           prints stats every 500 ms, then stops.
//   options for --live: --gain <dB> (0..18, default 6)   --hold <ms> (default 3000, max 10000)
static class SidetoneBoostTest
{
    static int fails;

    static int Main(string[] args)
    {
        bool dsp = false, list = false; string live = null; double gain = 6; int hold = 3000;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dsp") dsp = true;
            else if (args[i] == "--list") list = true;
            else if (args[i] == "--live" && i + 1 < args.Length) live = args[++i];
            else if (args[i] == "--gain" && i + 1 < args.Length) gain = double.Parse(args[++i], CultureInfo.InvariantCulture);
            else if (args[i] == "--hold" && i + 1 < args.Length) hold = Math.Max(0, Math.Min(10000, int.Parse(args[++i])));
        }
        if (!dsp && !list && live == null) { Console.WriteLine("usage: --dsp | --list | --live <nameHint> [--gain dB] [--hold ms]"); return 2; }
        if (dsp) Dsp();
        if (list) List();
        if (live != null) Live(live, gain, hold);
        Console.WriteLine(fails == 0 ? "PASS" : "FAIL (" + fails + ")");
        return fails == 0 ? 0 : 1;
    }

    static void Ok(bool cond, string what) { Console.WriteLine((cond ? "  ok   " : "  FAIL ") + what); if (!cond) fails++; }

    // ---- offline DSP ---------------------------------------------------------------------------------------------

    const int Rate = 48000;

    static float[] Sine(int n, double amp, double hz)
    {
        var b = new float[n];
        for (int i = 0; i < n; i++) b[i] = (float)(amp * Math.Sin(2 * Math.PI * hz * i / Rate));
        return b;
    }

    static double MaxAbs(float[] b, int from, int to)
    {
        double m = 0;
        for (int i = from; i < to; i++) m = Math.Max(m, Math.Abs(b[i]));
        return m;
    }

    static double Rms(float[] b, int from, int to)
    {
        double s = 0;
        for (int i = from; i < to; i++) s += (double)b[i] * b[i];
        return Math.Sqrt(s / (to - from));
    }

    /// <summary>Runs the DSP in 480-sample blocks, like a 10 ms device period.</summary>
    static void Run(SidetoneDsp d, float[] buf, double gainDb)
    {
        for (int o = 0; o < buf.Length; o += 480) d.Process(buf, o, Math.Min(480, buf.Length - o), gainDb);
    }

    static void Dsp()
    {
        double ceiling = SidetoneDsp.DbToGain(SidetoneDsp.CeilingDb);
        Console.WriteLine("DSP (" + Rate + " Hz, ceiling " + ceiling.ToString("0.0000") + "):");

        // unity: 0 dB leaves a -6 dBFS sine untouched
        var input = Sine(9600, 0.5, 1000);
        var buf = (float[])input.Clone();
        Run(new SidetoneDsp(Rate, 0), buf, 0);
        double err = 0;
        for (int i = 0; i < buf.Length; i++) err = Math.Max(err, Math.Abs(buf[i] - input[i]));
        Ok(err < 1e-6, "unity at 0 dB (max error " + err.ToString("E2") + ")");

        // +6 dB doubles (6.02 dB would be exactly x2)
        input = Sine(9600, 0.25, 1000);
        buf = (float[])input.Clone();
        Run(new SidetoneDsp(Rate, 6), buf, 6);
        double ratio = MaxAbs(buf, 4800, 9600) / MaxAbs(input, 4800, 9600);
        Ok(Math.Abs(ratio - 2) < 0.01, "+6 dB = x2 (ratio " + ratio.ToString("0.0000") + ")");

        // limiter: full-scale sine and square at +18 dB stay at or below -1 dBFS, and are not crushed to nothing
        buf = Sine(Rate, 1.0, 440);
        var d = new SidetoneDsp(Rate, 18);
        Run(d, buf, 18);
        double peak = MaxAbs(buf, 0, buf.Length), rms = Rms(buf, Rate / 2, Rate);
        Ok(peak <= ceiling + 1e-4, "limiter: full-scale sine at +18 dB peaks " + SidetoneDsp.GainToDb(peak).ToString("0.000") + " dBFS");
        Ok(rms > 0.5, "limiter: sine stays loud (rms " + rms.ToString("0.000") + ", limiter " + d.LimiterDb.ToString("0.0") + " dB)");
        buf = new float[Rate];
        for (int i = 0; i < buf.Length; i++) buf[i] = (i / 50) % 2 == 0 ? 1f : -1f;
        Run(new SidetoneDsp(Rate, 18), buf, 18);
        peak = MaxAbs(buf, 0, buf.Length);
        Ok(peak <= ceiling + 1e-4, "limiter: full-scale square at +18 dB peaks " + SidetoneDsp.GainToDb(peak).ToString("0.000") + " dBFS");

        // limiter recovers: a loud burst, then a quiet signal comes back at full boost
        buf = new float[Rate];
        for (int i = 0; i < 4800; i++) buf[i] = (float)Math.Sin(2 * Math.PI * 440 * i / Rate);
        for (int i = 4800; i < buf.Length; i++) buf[i] = (float)(0.05 * Math.Sin(2 * Math.PI * 440 * i / Rate));
        d = new SidetoneDsp(Rate, 18);
        Run(d, buf, 18);
        double after = MaxAbs(buf, Rate - 4800, Rate) / 0.05;
        Ok(Math.Abs(SidetoneDsp.GainToDb(after) - 18) < 0.1, "limiter: recovers to +18 dB after a burst (" + SidetoneDsp.GainToDb(after).ToString("0.00") + " dB)");

        // gain glide: a 0 -> +18 dB jump (and back) on a constant signal moves in small steps, then settles
        const double dc = 0.05, stepBound = 0.001;
        d = new SidetoneDsp(Rate, 0);
        buf = new float[Rate];
        for (int i = 0; i < buf.Length; i++) buf[i] = (float)dc;
        for (int o = 0; o < buf.Length; o += 480) d.Process(buf, o, 480, o < 4800 ? 0 : o < 28800 ? 18 : 0);
        double maxStep = 0;
        for (int i = 1; i < buf.Length; i++) maxStep = Math.Max(maxStep, Math.Abs(buf[i] - buf[i - 1]));
        Ok(maxStep <= stepBound, "smoothing: largest step " + maxStep.ToString("0.000000") + " <= " + stepBound);
        double settled = buf[28799] / dc;
        Ok(Math.Abs(SidetoneDsp.GainToDb(settled) - 18) < 0.05, "smoothing: settles at +18 dB (" + SidetoneDsp.GainToDb(settled).ToString("0.000") + " dB)");
        Ok(Math.Abs(buf[buf.Length - 1] / dc - 1) < 0.001, "smoothing: settles back at 0 dB");
        Ok(buf[4800] < dc * 1.01, "smoothing: no jump on the first boosted sample");

        // silence stays silence at full boost
        buf = new float[Rate];
        Run(new SidetoneDsp(Rate, 18), buf, 18);
        Ok(MaxAbs(buf, 0, buf.Length) == 0, "silence stays exactly silent at +18 dB");

        // non-finite input (faulty driver or capture effect): becomes silence, never reaches the output, and the boost
        // keeps working afterwards (an Inf must not stick in the limiter envelope)
        buf = new float[] { 0.1f, float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0.1f };
        d = new SidetoneDsp(Rate, 18);
        d.Process(buf, 0, buf.Length, 18);
        bool finite = true;
        foreach (var v in buf) if (float.IsNaN(v) || float.IsInfinity(v)) finite = false;
        Ok(finite && buf[1] == 0 && buf[2] == 0 && buf[3] == 0, "NaN/Inf input becomes silence");
        var later = new float[4800];
        for (int i = 0; i < later.Length; i++) later[i] = 0.05f;
        Run(d, later, 18);
        double back = later[later.Length - 1] / 0.05;
        Ok(Math.Abs(SidetoneDsp.GainToDb(back) - 18) < 0.1, "boost works after NaN/Inf (" + SidetoneDsp.GainToDb(back).ToString("0.00") + " dB)");

        // clamp
        Ok(SidetoneDsp.ClampGainDb(30) == 18 && SidetoneDsp.ClampGainDb(-5) == 0 && SidetoneDsp.ClampGainDb(double.NaN) == 0, "gain clamps to 0..+18 dB (NaN -> 0)");
        d = new SidetoneDsp(Rate, 40);
        Ok(Math.Abs(d.Gain - SidetoneDsp.DbToGain(18)) < 1e-9, "constructor clamps the start gain too");

        // downmix / upmix
        var st = new float[] { 0.2f, 0.4f, -1f, 1f, 0.5f, 0.5f };
        var mono = new float[3];
        SidetoneDsp.ToMono(st, 3, 2, mono);
        Ok(Math.Abs(mono[0] - 0.3f) < 1e-6 && mono[1] == 0 && Math.Abs(mono[2] - 0.5f) < 1e-6, "stereo -> mono averages the channels");
        var up = new float[6];
        SidetoneDsp.FromMono(mono, 0, 3, 2, up);
        Ok(up[0] == mono[0] && up[1] == mono[0] && up[4] == mono[2] && up[5] == mono[2], "mono -> every output channel");
        var one = new float[] { 0.1f, -0.2f };
        var m1 = new float[2];
        SidetoneDsp.ToMono(one, 2, 1, m1);
        Ok(m1[0] == 0.1f && m1[1] == -0.2f, "mono input passes through");

        // cost: one second of audio should take far less than a millisecond per 10 ms block
        buf = Sine(Rate * 10, 0.5, 440);
        d = new SidetoneDsp(Rate, 12);
        var sw = Stopwatch.StartNew();
        Run(d, buf, 12);
        Console.WriteLine("  info 10 s of audio processed in " + sw.Elapsed.TotalMilliseconds.ToString("0.0") + " ms");
    }

    // ---- devices (read-only list, and the live run) --------------------------------------------------------------

    static void List()
    {
        var pairs = MicMonitor.FindHeadsets();
        Console.WriteLine("Headset pairs the boost may target ({0}):", pairs.Count);
        foreach (var p in pairs)
        {
            Console.WriteLine("  " + p.DeviceName + "  container " + p.ContainerId + "  renderFF " + p.RenderFormFactor);
            Console.WriteLine("    mic : " + p.CaptureName);
            Console.WriteLine("    out : " + p.RenderName);
        }
    }

    static void Live(string hint, double gainDb, int holdMs)
    {
        var b = SidetoneBoost.Find(hint);
        if (b == null) { Ok(false, "no headset pair matches \"" + hint + "\""); return; }
        Console.WriteLine("Live: " + b.Endpoints + " at +" + gainDb + " dB for " + holdMs + " ms");
        string stopReason = "(not raised)";
        b.Stopped += r => { stopReason = r ?? "(Stop)"; };
        b.GainDb = gainDb;
        var sw = Stopwatch.StartNew();
        try { b.Start(); }
        catch (DeviceException e) { Ok(false, "Start: " + e.Message); return; }
        Console.WriteLine("  Start returned after " + sw.ElapsedMilliseconds + " ms, running=" + b.Running);
        try
        {
            while (sw.ElapsedMilliseconds < holdMs && b.Running)
            {
                Thread.Sleep(500);
                Console.WriteLine("  " + (sw.ElapsedMilliseconds / 1000.0).ToString("0.0") + " s  " + b.Stats);
            }
        }
        finally
        {
            var ok = b.Running;
            var t = Stopwatch.StartNew();
            b.Stop();
            Console.WriteLine("  Stop took " + t.ElapsedMilliseconds + " ms, stopped: " + stopReason);
            Ok(ok, "ran for the whole hold");
            Ok(!b.Running, "not running after Stop");
        }
        b.Stop();   // repeat must be harmless
        b.Dispose();
    }
}

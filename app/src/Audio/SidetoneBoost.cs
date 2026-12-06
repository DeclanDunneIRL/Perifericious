// SidetoneBoost.cs - "Sidetone boost": Perifericious itself plays the headset microphone into the SAME headset's output,
// with extra gain and low latency. Used when the hardware sidetone is at its firmware maximum and still too quiet.
//
// Why not "Listen to this device" (MicMonitor.cs)? That runs at unity gain with a noticeable delay. Here the app opens
// its own shared-mode WASAPI streams, so it can add gain (0..+18 dB) and keep the delay to a few device periods. Shared
// mode does not change the microphone signal other apps record: call partners hear exactly what they heard before.
// It runs only while Perifericious runs (no tray: closing the window ends the process, and with it the boost).
//
// API
//   static SidetoneBoost Find(string nameHint)      headset whose name contains the hint (same hints PcAudioCard gives
//                                                    MicMonitor.Find), or null. Enumerates endpoints: call off the UI thread.
//   static SidetoneBoost For(HeadsetEndpoints e)    for a pair from MicMonitor.FindHeadsets().
//   HeadsetEndpoints Endpoints                      the target pair.
//   void Start()                                    starts the audio thread. Waits at most ~2 s for it to open both
//                                                   streams; a failure in that time throws DeviceException with a short
//                                                   user-facing message. A later failure arrives as Stopped(reason).
//                                                   Calling it while running does nothing. Throws at once when another
//                                                   SidetoneBoost in this process already runs on the same endpoint pair.
//   void Stop()                                     stops; waits at most ~200 ms for the thread (it releases everything on
//                                                   its own after that). Raises Stopped(null) when it was running.
//   void Dispose()                                  = Stop().
//   bool Running                                    true from Start() until Stop() or the stream dies.
//   double GainDb                                   0..+18 dB, settable live from any thread (smoothed, no zipper noise).
//   event Action<string> Stopped                    reason, or null when stopped by Stop(). When the stream dies
//                                                   (unplugged, invalidated, error) it is raised on the audio thread: use
//                                                   Dispatcher.BeginInvoke, never Invoke, in the handler.
//   SidetoneBoostStats Stats                        a snapshot: latency, periods, formats, underruns, drops, peak.
//
// Safety: the render endpoint is checked again on the audio thread before anything opens, like MicMonitor.Enable: same
// container as the microphone, headphone/headset/handset/unknown form factor, never a built-in PC container. There is
// no fallback to the default device, so the microphone can never be played into speakers.
//
// Signal path (one dedicated MTA thread, MMCSS "Pro Audio", both streams event-driven):
//   capture (mix format: float32, or 16/24/32-bit PCM, plain or WAVE_FORMAT_EXTENSIBLE) -> mono downmix
//   -> SidetoneDsp (smoothed gain, peak limiter at -1 dBFS) -> jitter ring (~1 capture period of headroom; drops the
//   oldest audio when it runs long, pads silence when it runs dry) -> render as float32 at the CAPTURE rate on every
//   render channel; AUTOCONVERTPCM | SRC_DEFAULT_QUALITY lets Windows resample to the render endpoint's mix rate.
//
// Sources:
//  - audioclient.h (Windows SDK): IAudioClient {1CB9AD4C-DBFA-4C32-B178-C2F568A703B2}, IAudioRenderClient
//    {F294ACFC-3146-4483-A7BF-ADDCA7C260E2}, IAudioCaptureClient {C8ADBD64-E71E-48A0-A4DE-185C395CD317}; vtable order as
//    declared there. AUDCLNT_STREAMFLAGS_EVENTCALLBACK 0x00040000, _AUTOCONVERTPCM 0x80000000, _SRC_DEFAULT_QUALITY
//    0x08000000; AUDCLNT_BUFFERFLAGS_SILENT 0x2; AUDCLNT_E_* = 0x8889xxxx (DEVICE_INVALIDATED 0x004, UNSUPPORTED_FORMAT
//    0x008, DEVICE_IN_USE 0x00A, SERVICE_NOT_RUNNING 0x010); AUDCLNT_S_BUFFER_EMPTY 0x08890001.
//  - audiopolicy.h: IAudioSessionControl {F4B1A599-7266-4319-A8CA-E70ACB11E8CD} (only the first three methods used).
//  - mmreg.h / ksmedia.h: WAVEFORMATEX(TENSIBLE) layout, KSDATAFORMAT_SUBTYPE_PCM {00000001-0000-0010-8000-00AA00389B71},
//    _IEEE_FLOAT {00000003-0000-0010-8000-00AA00389B71}.
//  - avrt.h: AvSetMmThreadCharacteristicsW / AvRevertMmThreadCharacteristics (no admin rights needed).
// Device enumeration and the IMMDevice declarations come from MicMonitor.cs.
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Perifericious
{
    /// <summary>What the sidetone boost is doing right now (a copy; safe to keep).</summary>
    public sealed class SidetoneBoostStats
    {
        public bool Running;
        public double LatencyMs;          // estimate: capture stream latency + ring + render padding + render stream latency
        public double CaptureLatencyMs, RenderLatencyMs, BufferedMs, RenderPaddingMs;
        public double PeriodMs, RenderPeriodMs;   // device periods of the two streams
        public int CaptureRate, CaptureChannels, CaptureBits;
        public bool CaptureFloat;
        public int RenderRate, RenderChannels;    // render endpoint's mix format (Windows resamples to it)
        public long Underruns, Drops, Discontinuities;
        public double PeakDb = -120;              // output peak (after gain and limiter), decays 20 dB/s
        public double LimiterDb;                  // current limiter gain reduction (0 or negative)
        public double GainDb;
        public override string ToString()
        {
            return (Running ? "running" : "stopped") + " latency=" + Math.Round(LatencyMs, 1) + " ms (cap " + Math.Round(CaptureLatencyMs, 1)
                + " + ring " + Math.Round(BufferedMs, 1) + " + pad " + Math.Round(RenderPaddingMs, 1) + " + ren " + Math.Round(RenderLatencyMs, 1) + ")"
                + " period=" + Math.Round(PeriodMs, 2) + "/" + Math.Round(RenderPeriodMs, 2) + " ms"
                + " in=" + CaptureRate + " Hz " + CaptureChannels + " ch " + CaptureBits + (CaptureFloat ? "f" : "i")
                + " out=" + RenderRate + " Hz " + RenderChannels + " ch"
                + " underruns=" + Underruns + " drops=" + Drops + " gaps=" + Discontinuities
                + " gain=" + Math.Round(GainDb, 1) + " dB peak=" + Math.Round(PeakDb, 1) + " dBFS limiter=" + Math.Round(LimiterDb, 1) + " dB";
        }
        internal SidetoneBoostStats Clone() { return (SidetoneBoostStats)MemberwiseClone(); }
    }

    /// <summary>The boost's signal processing, without devices (tests\sidetoneboost.cs --dsp): smoothed gain, then a
    /// fast peak limiter so the boost never clips harshly. One instance per stream; not thread-safe.</summary>
    public sealed class SidetoneDsp
    {
        public const double MinGainDb = 0, MaxGainDb = 18, CeilingDb = -1;
        const double SmoothSeconds = 0.020;    // gain glide: fast enough to feel live, slow enough for no zipper noise
        const double ReleaseSeconds = 0.060;   // limiter recovery after a peak

        readonly double smoothA, releaseK, ceiling;
        double gain, env;
        float lastPeak;

        public SidetoneDsp(int sampleRate, double gainDb)
        {
            if (sampleRate <= 0) throw new ArgumentOutOfRangeException("sampleRate");
            smoothA = 1 - Math.Exp(-1.0 / (SmoothSeconds * sampleRate));
            releaseK = Math.Exp(-1.0 / (ReleaseSeconds * sampleRate));
            ceiling = DbToGain(CeilingDb);
            gain = DbToGain(ClampGainDb(gainDb));   // start at the target: no ramp on the first block
        }

        /// <summary>Current (smoothed) linear gain.</summary>
        public double Gain { get { return gain; } }
        /// <summary>Limiter gain reduction in dB right now (0 when idle, negative while limiting).</summary>
        public double LimiterDb { get { return env > ceiling ? GainToDb(ceiling / env) : 0; } }
        /// <summary>Largest output magnitude of the last Process() call.</summary>
        public float LastPeak { get { return lastPeak; } }

        /// <summary>In place on mono samples. The gain glides to <paramref name="targetGainDb"/> (clamped 0..+18).
        /// Peak attack is instant, so the output never exceeds -1 dBFS; recovery is smooth. A NaN or infinite input sample
        /// (a faulty driver or capture effect) becomes silence: NaN would pass every comparison into the headset mix, and
        /// Inf would stick in the envelope and mute the boost for good.</summary>
        public void Process(float[] buf, int offset, int count, double targetGainDb)
        {
            double target = DbToGain(ClampGainDb(targetGainDb));
            double g = gain, e = env, a = smoothA, rk = releaseK, c = ceiling, peak = 0;
            for (int i = offset, end = offset + count; i < end; i++)
            {
                g += (target - g) * a;
                float v = buf[i];
                if (!(v > -1e30f && v < 1e30f)) v = 0;   // false for NaN too
                double y = v * g;
                double m = y < 0 ? -y : y;
                e = m > e ? m : e * rk;
                if (e > c) y *= c / e;
                if (y > c) y = c; else if (y < -c) y = -c;   // rounding guard only; the envelope already holds it
                buf[i] = (float)y;
                m = y < 0 ? -y : y;
                if (m > peak) peak = m;
            }
            if (e < 1e-12 || !(e < 1e30)) e = 0;   // no denormals while it is quiet; never a stuck non-finite envelope
            gain = g; env = e; lastPeak = (float)peak;
        }

        public static double ClampGainDb(double db)
        {
            if (double.IsNaN(db)) return MinGainDb;
            return Math.Max(MinGainDb, Math.Min(MaxGainDb, db));
        }

        public static double DbToGain(double db) { return Math.Pow(10, db / 20.0); }
        public static double GainToDb(double g) { return g <= 1e-6 ? -120 : 20 * Math.Log10(g); }

        /// <summary>Interleaved -> mono by averaging the channels.</summary>
        public static void ToMono(float[] interleaved, int frames, int channels, float[] mono)
        {
            if (channels == 1) { Array.Copy(interleaved, mono, frames); return; }
            float k = 1f / channels;
            for (int f = 0, s = 0; f < frames; f++)
            {
                float sum = 0;
                for (int ch = 0; ch < channels; ch++) sum += interleaved[s++];
                mono[f] = sum * k;
            }
        }

        /// <summary>Mono -> the same sample on every interleaved channel.</summary>
        public static void FromMono(float[] mono, int offset, int frames, int channels, float[] interleaved)
        {
            for (int f = 0, s = 0; f < frames; f++)
            {
                float v = mono[offset + f];
                for (int ch = 0; ch < channels; ch++) interleaved[s++] = v;
            }
        }
    }

    /// <summary>Plays the headset microphone into the same headset's output with extra gain (see the file header).</summary>
    public sealed class SidetoneBoost : IDisposable
    {
        public readonly HeadsetEndpoints Endpoints;
        public event Action<string> Stopped;

        readonly object gate = new object();
        Session current;
        volatile float gainDb;

        SidetoneBoost(HeadsetEndpoints e) { Endpoints = e; }

        /// <summary>The headset whose endpoint/adapter name contains <paramref name="nameHint"/>, or null.</summary>
        public static SidetoneBoost Find(string nameHint)
        {
            var m = MicMonitor.Find(nameHint);
            return m == null ? null : new SidetoneBoost(m.Endpoints);
        }

        public static SidetoneBoost For(HeadsetEndpoints e)
        {
            if (e == null) throw new ArgumentNullException("e");
            return new SidetoneBoost(e);
        }

        public double GainDb
        {
            get { return gainDb; }
            set { gainDb = (float)SidetoneDsp.ClampGainDb(value); }
        }

        public bool Running { get { lock (gate) return current != null; } }

        public SidetoneBoostStats Stats
        {
            get
            {
                Session s; lock (gate) s = current;
                if (s == null) { var st = new SidetoneBoostStats(); st.GainDb = GainDb; return st; }
                return s.Snapshot();
            }
        }

        public void Start()
        {
            Session s;
            lock (gate)
            {
                if (current != null) return;
                if (!Claim(Endpoints))
                    throw new DeviceException("Sidetone boost is already running for this headset.");
                s = new Session(this);
                current = s;
            }
            s.Thread.Start();
            s.Ready.Wait(StartWaitMs);
            DeviceException err = null;
            lock (s.Sync)
            {
                s.StartReturned = true;
                if (s.InitError != null) err = s.InitError;
            }
            if (err != null)
            {
                Detach(s);
                throw err;
            }
        }

        public void Stop()
        {
            Session s;
            lock (gate) { s = current; current = null; }
            if (s == null) return;
            Unclaim(Endpoints);
            s.RequestStop();
            if (s.Thread.IsAlive && s.Thread != Thread.CurrentThread) s.Thread.Join(StopWaitMs);
            Raise(null);
        }

        public void Dispose() { Stop(); }

        // Start: endpoint enumeration plus two Activate/Initialize calls can take a few hundred ms on USB and wireless
        // headsets. Waiting long enough means an open failure (privacy block, exclusive mode) reaches the caller of Start().
        const int StartWaitMs = 2000, StopWaitMs = 200;

        bool Detach(Session s)
        {
            lock (gate)
            {
                if (current != s) return false;
                current = null;
            }
            Unclaim(Endpoints);
            return true;
        }

        // One boost per headset pair in this process: two device pages of the same model resolve to the same endpoints
        // by name, and two copies would play your voice twice (louder than the limiter allows, comb-filtered).
        static readonly object claimGate = new object();
        static readonly System.Collections.Generic.HashSet<string> claimed = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string PairKey(HeadsetEndpoints e) { return e.CaptureId + "|" + e.RenderId; }
        static bool Claim(HeadsetEndpoints e) { lock (claimGate) return claimed.Add(PairKey(e)); }
        static void Unclaim(HeadsetEndpoints e) { lock (claimGate) claimed.Remove(PairKey(e)); }

        void Raise(string reason)
        {
            var h = Stopped;
            if (h == null) return;
            try { h(reason); } catch { }
        }

        // ---- the audio thread ------------------------------------------------------------------------------------

        /// <summary>One run: its own thread, events and COM objects. A new Start() makes a new Session, so a slow
        /// shutdown of the previous one can never touch the new streams.</summary>
        sealed class Session
        {
            readonly SidetoneBoost owner;
            public readonly Thread Thread;
            public readonly ManualResetEventSlim Ready = new ManualResetEventSlim(false);
            public readonly object Sync = new object();
            public DeviceException InitError;   // under Sync
            public bool StartReturned;          // under Sync: after this, failures go to Stopped instead of Start()
            readonly ManualResetEvent stopEvt = new ManualResetEvent(false);
            volatile bool stopRequested;

            readonly SidetoneBoostStats stats = new SidetoneBoostStats();   // under Sync

            public Session(SidetoneBoost o)
            {
                owner = o;
                Thread = new Thread(Run);
                Thread.Name = "Perifericious sidetone boost";
                Thread.IsBackground = true;   // never keeps the process alive
                Thread.SetApartmentState(ApartmentState.MTA);
                Thread.Priority = ThreadPriority.Highest;
            }

            public void RequestStop()
            {
                stopRequested = true;
                try { stopEvt.Set(); } catch (ObjectDisposedException) { }
            }

            public SidetoneBoostStats Snapshot()
            {
                lock (Sync) return stats.Clone();
            }

            // COM objects and handles of this run; all released in Run's finally
            MicMonitor.IMMDeviceEnumerator en;
            MicMonitor.IMMDevice capDev, renDev;
            IAudioClient capClient, renClient;
            IAudioCaptureClient capture;
            IAudioRenderClient render;
            AutoResetEvent capEvt, renEvt;
            IntPtr capMix, renMix, renFmt, mmcss;
            bool capStarted, renStarted;

            // stream state (audio thread only)
            Fmt cf;
            int renCh, rate, capPeriodFrames, renPeriodFrames, renBufFrames, renTargetPad, ringTarget;
            double capLatMs, renLatMs, latEma = -1, peak;
            bool primed;
            SidetoneDsp dsp;
            Ring ring;
            float[] capF, mono, outF; short[] capS; int[] capI; byte[] capB;

            void Run()
            {
                string reason = null;
                bool initDone = false;
                try
                {
                    try { uint task = 0; mmcss = AvSetMmThreadCharacteristics("Pro Audio", ref task); }
                    catch { mmcss = IntPtr.Zero; }   // avrt.dll missing or refused: run at normal thread priority
                    Open();
                    initDone = true;
                    lock (Sync) stats.Running = true;
                    Ready.Set();
                    Loop();
                }
                catch (Exception e)
                {
                    reason = e is DeviceException ? e.Message : "Sidetone boost stopped (" + e.Message + ").";
                }
                finally
                {
                    Close();
                    lock (Sync) stats.Running = false;
                }
                if (stopRequested) { Ready.Set(); return; }   // Stop() already detached and raised Stopped(null)
                if (!initDone)
                {
                    bool toStart;
                    lock (Sync)
                    {
                        InitError = new DeviceException(reason ?? "Sidetone boost could not start.");
                        toStart = !StartReturned;
                    }
                    Ready.Set();
                    if (toStart) return;   // Start() is still waiting: it throws this error
                }
                if (owner.Detach(this)) owner.Raise(reason ?? "Sidetone boost stopped.");
            }

            void Open()
            {
                var ep = owner.Endpoints;
                en = MicMonitor.CreateEnumerator();
                CheckSafeTarget(ep);
                if (stopRequested) throw new DeviceException("Stopped.");

                capDev = Device(ep.CaptureId);
                renDev = Device(ep.RenderId);
                capClient = Activate(capDev, true);
                renClient = Activate(renDev, false);

                // ---- capture: the microphone's own mix format, event-driven, one device period
                Hr(capClient.GetMixFormat(out capMix), true, "the microphone format");
                cf = Fmt.Read(capMix);
                if (!cf.Supported)
                    throw new DeviceException("The headset microphone uses an audio format Perifericious cannot read (" + cf + ").");
                rate = cf.Rate;
                long def, min;
                Hr(capClient.GetDevicePeriod(out def, out min), true, "the microphone period");
                long capHns = PeriodOr10ms(def);
                capEvt = new AutoResetEvent(false);
                Hr(capClient.Initialize(SHARED, STREAMFLAGS_EVENTCALLBACK, capHns, 0, capMix, IntPtr.Zero), true, "opening the microphone");
                Hr(capClient.SetEventHandle(capEvt.SafeWaitHandle.DangerousGetHandle()), true, "the microphone event");
                uint capBuf; Hr(capClient.GetBufferSize(out capBuf), true, "the microphone buffer");
                long lat; if (capClient.GetStreamLatency(out lat) == 0) capLatMs = lat / 10000.0;
                capture = (IAudioCaptureClient)Service(capClient, typeof(IAudioCaptureClient).GUID, true);
                capPeriodFrames = Math.Max(1, (int)(capHns * rate / 10000000L));

                // ---- render: float32 at the capture rate on the headset's channel count; Windows resamples
                Hr(renClient.GetMixFormat(out renMix), false, "the headset output format");
                var rf = Fmt.Read(renMix);
                renCh = Math.Max(1, rf.Channels);
                Hr(renClient.GetDevicePeriod(out def, out min), false, "the headset output period");
                long renHns = PeriodOr10ms(def);
                renFmt = Fmt.FloatExtensible(rate, renCh, rf.Channels == renCh && rf.Mask != 0 ? rf.Mask : DefaultMask(renCh));
                renEvt = new AutoResetEvent(false);
                Hr(renClient.Initialize(SHARED, STREAMFLAGS_EVENTCALLBACK | STREAMFLAGS_AUTOCONVERTPCM | STREAMFLAGS_SRC_DEFAULT_QUALITY,
                    renHns, 0, renFmt, IntPtr.Zero), false, "opening the headset output");
                Hr(renClient.SetEventHandle(renEvt.SafeWaitHandle.DangerousGetHandle()), false, "the headset output event");
                uint rb; Hr(renClient.GetBufferSize(out rb), false, "the headset output buffer");
                renBufFrames = (int)rb;
                if (renClient.GetStreamLatency(out lat) == 0) renLatMs = lat / 10000.0;
                render = (IAudioRenderClient)Service(renClient, typeof(IAudioRenderClient).GUID, false);
                renPeriodFrames = Math.Max(1, (int)(renHns * rate / 10000000L));
                // two render periods in flight: the engine takes one per pass, the other covers scheduling jitter
                renTargetPad = Math.Min(renBufFrames, 2 * renPeriodFrames);
                ringTarget = capPeriodFrames;
                NameSession();

                int scratch = Math.Max((int)capBuf, renBufFrames) + 16;
                capF = new float[scratch * cf.Channels];
                mono = new float[scratch];
                outF = new float[scratch * renCh];
                ring = new Ring(Math.Max(rate / 2, 8 * scratch));   // half a second: far more than the drop limit
                dsp = new SidetoneDsp(rate, owner.GainDb);

                lock (Sync)
                {
                    stats.CaptureRate = rate; stats.CaptureChannels = cf.Channels; stats.CaptureBits = cf.Bits; stats.CaptureFloat = cf.Float;
                    stats.RenderRate = rf.Rate; stats.RenderChannels = renCh;
                    stats.PeriodMs = capHns / 10000.0; stats.RenderPeriodMs = renHns / 10000.0;
                    stats.CaptureLatencyMs = capLatMs; stats.RenderLatencyMs = renLatMs; stats.GainDb = owner.GainDb;
                }

                if (stopRequested) throw new DeviceException("Stopped.");
                Hr(renClient.Start(), false, "starting the headset output"); renStarted = true;
                Hr(capClient.Start(), true, "starting the microphone"); capStarted = true;
            }

            // A stream Windows invalidates (format changed in Sound settings, exclusive mode, mic disabled) simply stops
            // signalling its event; no call on it fails because none is made. The other stream keeps waking the loop, so
            // the WaitAny timeout alone would never fire: each stream gets its own watchdog. Both events normally fire
            // every device period (10 ms or less), so a second of silence from one of them means it is gone.
            const int StreamStallMs = 1000;

            void Loop()
            {
                var handles = new WaitHandle[] { stopEvt, capEvt, renEvt };
                int lastCap = Environment.TickCount, lastRen = lastCap;
                while (!stopRequested)
                {
                    int w = WaitHandle.WaitAny(handles, 2000);
                    if (w == 0 || stopRequested) return;
                    if (w == WaitHandle.WaitTimeout) throw new DeviceException("The headset stopped sending audio.");
                    int now = Environment.TickCount;
                    if (w == 1) { lastCap = now; ReadCapture(); }
                    else { lastRen = now; WriteRender(); }
                    if (unchecked(now - lastCap) > StreamStallMs) throw new DeviceException("The headset's microphone stopped sending audio.");
                    if (unchecked(now - lastRen) > StreamStallMs) throw new DeviceException("The headset's output stopped taking audio.");
                }
            }

            void ReadCapture()
            {
                uint next;
                Hr(capture.GetNextPacketSize(out next), true, "reading the microphone");
                while (next > 0)
                {
                    IntPtr data; uint frames, flags; ulong pos, qpc;
                    int hr = capture.GetBuffer(out data, out frames, out flags, out pos, out qpc);
                    if (hr == S_BUFFER_EMPTY) break;
                    Hr(hr, true, "reading the microphone");
                    int n = (int)frames;
                    try
                    {
                        if (n > mono.Length) Grow(n);
                        if ((flags & BUFFERFLAGS_SILENT) != 0 || data == IntPtr.Zero) Array.Clear(mono, 0, n);
                        else Decode(data, n);
                        if ((flags & BUFFERFLAGS_DATA_DISCONTINUITY) != 0) lock (Sync) stats.Discontinuities++;
                    }
                    finally { capture.ReleaseBuffer(frames); }
                    dsp.Process(mono, 0, n, owner.gainDb);
                    ring.Write(mono, n);
                    peak = Math.Max(dsp.LastPeak, peak * Math.Pow(10, -(double)n / rate));   // 20 dB/s decay
                    Hr(capture.GetNextPacketSize(out next), true, "reading the microphone");
                }
                if (!primed && ring.Count >= ringTarget) primed = true;
                // too much waiting audio (render clock slower, or a stall): drop the oldest back to the target
                if (ring.Count > ringTarget + 2 * capPeriodFrames + renPeriodFrames)
                {
                    ring.Drop(ring.Count - ringTarget);
                    lock (Sync) stats.Drops++;
                }
            }

            void WriteRender()
            {
                uint padU;
                Hr(renClient.GetCurrentPadding(out padU), false, "playing to the headset");
                int pad = (int)padU;
                int want = Math.Min(renBufFrames - pad, renTargetPad - pad);
                if (want > 0 && primed)
                {
                    int fromRing = Math.Min(want, ring.Count);
                    int silence = 0;
                    if (fromRing < want && pad + fromRing < renPeriodFrames)
                    {
                        // the engine would run dry this pass: pad with silence and let the ring refill (an underrun)
                        silence = Math.Max(0, Math.Min(want, renPeriodFrames - pad) - fromRing);
                        lock (Sync) stats.Underruns++;
                    }
                    int total = fromRing + silence;
                    if (total > 0)
                    {
                        if (total > mono.Length) Grow(total);
                        ring.Read(mono, fromRing);
                        if (silence > 0) Array.Clear(mono, fromRing, silence);
                        SidetoneDsp.FromMono(mono, 0, total, renCh, outF);
                        IntPtr buf;
                        Hr(render.GetBuffer((uint)total, out buf), false, "playing to the headset");
                        Marshal.Copy(outF, 0, buf, total * renCh);
                        Hr(render.ReleaseBuffer((uint)total, 0), false, "playing to the headset");
                        pad += total;
                    }
                }
                double ms = capLatMs + ring.Count * 1000.0 / rate + pad * 1000.0 / rate + renLatMs;
                latEma = latEma < 0 ? ms : latEma + (ms - latEma) * 0.05;
                lock (Sync)
                {
                    stats.LatencyMs = latEma;
                    stats.BufferedMs = ring.Count * 1000.0 / rate;
                    stats.RenderPaddingMs = pad * 1000.0 / rate;
                    stats.PeakDb = SidetoneDsp.GainToDb(peak);
                    stats.LimiterDb = dsp.LimiterDb;
                    stats.GainDb = owner.gainDb;
                }
            }

            void Grow(int frames)
            {
                int n = frames + 16;
                capF = new float[n * cf.Channels]; mono = new float[n]; outF = new float[n * renCh];
                capS = null; capI = null; capB = null;
            }

            /// <summary>Capture packet -> mono floats in <c>mono</c>. 16-bit, packed 24-bit, 32-bit int and float.</summary>
            void Decode(IntPtr data, int frames)
            {
                int ch = cf.Channels, n = frames * ch;
                if (capF.Length < n) capF = new float[n];
                switch (cf.Container)
                {
                    case 4:
                        if (cf.Float) Marshal.Copy(data, capF, 0, n);
                        else
                        {
                            if (capI == null || capI.Length < n) capI = new int[n];
                            Marshal.Copy(data, capI, 0, n);
                            for (int i = 0; i < n; i++) capF[i] = capI[i] * (1f / 2147483648f);   // 24-in-32 is left-justified: same scale
                        }
                        break;
                    case 3:
                        if (capB == null || capB.Length < n * 3) capB = new byte[n * 3];
                        Marshal.Copy(data, capB, 0, n * 3);
                        for (int i = 0, b = 0; i < n; i++, b += 3)
                            capF[i] = ((capB[b] << 8) | (capB[b + 1] << 16) | (capB[b + 2] << 24)) * (1f / 2147483648f);
                        break;
                    default:   // 2
                        if (capS == null || capS.Length < n) capS = new short[n];
                        Marshal.Copy(data, capS, 0, n);
                        for (int i = 0; i < n; i++) capF[i] = capS[i] * (1f / 32768f);
                        break;
                }
                SidetoneDsp.ToMono(capF, frames, ch, mono);
            }

            /// <summary>Same rule as MicMonitor.CheckSafeTarget: the output must be this microphone's own headset.</summary>
            void CheckSafeTarget(HeadsetEndpoints ep)
            {
                MicMonitor.Ep c = null, r = null;
                foreach (var x in MicMonitor.List(en, MicMonitor.EDataFlow.Capture))
                    if (string.Equals(x.Id, ep.CaptureId, StringComparison.OrdinalIgnoreCase)) c = x;
                foreach (var x in MicMonitor.List(en, MicMonitor.EDataFlow.Render))
                    if (string.Equals(x.Id, ep.RenderId, StringComparison.OrdinalIgnoreCase)) r = x;
                if (c == null || r == null) throw new DeviceException("The headset's microphone or output is not connected.");
                if (c.Container != r.Container || r.Container == Guid.Empty || r.Container == MicMonitor.ThisPcContainer
                    || !MicMonitor.RenderFormFactorOk(r.FormFactor))
                    throw new DeviceException("Sidetone boost only plays the microphone into the same headset.");
            }

            MicMonitor.IMMDevice Device(string id)
            {
                MicMonitor.IMMDevice d;
                if (en.GetDevice(id, out d) != 0 || d == null) throw new DeviceException("The headset's microphone or output is not connected.");
                return d;
            }

            static IAudioClient Activate(MicMonitor.IMMDevice d, bool capture)
            {
                var iid = typeof(IAudioClient).GUID; object o;
                Hr(d.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o), capture, capture ? "opening the microphone" : "opening the headset output");
                return (IAudioClient)o;
            }

            static object Service(IAudioClient c, Guid iid, bool capture)
            {
                object o;
                Hr(c.GetService(ref iid, out o), capture, capture ? "opening the microphone" : "opening the headset output");
                return o;
            }

            /// <summary>Optional: names the render session in the Windows volume mixer. Failure is harmless.</summary>
            void NameSession()
            {
                object o = null;
                try
                {
                    var iid = typeof(IAudioSessionControl).GUID;
                    if (renClient.GetService(ref iid, out o) != 0 || o == null) return;
                    var g = Guid.Empty;
                    ((IAudioSessionControl)o).SetDisplayName("Perifericious sidetone boost", ref g);
                }
                catch { }
                finally { Rel(o); }
            }

            void Close()
            {
                // every step on its own: one failure must not leak the rest
                if (capStarted) try { capClient.Stop(); } catch { }
                if (renStarted) try { renClient.Stop(); } catch { }
                Rel(capture); capture = null;
                Rel(render); render = null;
                Rel(capClient); capClient = null;
                Rel(renClient); renClient = null;
                Rel(capDev); capDev = null;
                Rel(renDev); renDev = null;
                Rel(en); en = null;
                if (capMix != IntPtr.Zero) { Marshal.FreeCoTaskMem(capMix); capMix = IntPtr.Zero; }
                if (renMix != IntPtr.Zero) { Marshal.FreeCoTaskMem(renMix); renMix = IntPtr.Zero; }
                if (renFmt != IntPtr.Zero) { Marshal.FreeCoTaskMem(renFmt); renFmt = IntPtr.Zero; }
                // events after the clients: the audio engine holds them until the client is released
                if (capEvt != null) { capEvt.Dispose(); capEvt = null; }
                if (renEvt != null) { renEvt.Dispose(); renEvt = null; }
                if (mmcss != IntPtr.Zero) { try { AvRevertMmThreadCharacteristics(mmcss); } catch { } mmcss = IntPtr.Zero; }
                stopEvt.Dispose();
            }

            static void Rel(object o)
            {
                try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); } catch { }
            }
        }

        // ---- helpers ---------------------------------------------------------------------------------------------

        static long PeriodOr10ms(long hns) { return hns >= 10000 && hns <= 1000000 ? hns : 100000; }

        static uint DefaultMask(int ch) { return ch == 1 ? 0x4u : ch == 2 ? 0x3u : 0u; }   // FC; FL|FR; else unspecified

        /// <summary>Failed HRESULT -> short user-facing DeviceException.</summary>
        static void Hr(int hr, bool capture, string what)
        {
            if (hr >= 0) return;
            switch (hr)
            {
                case E_ACCESSDENIED:
                    if (capture) throw new DeviceException("Windows is blocking microphone access for desktop apps (Settings > Privacy & security > Microphone).");
                    throw new DeviceException("Windows refused access to the headset output.");
                case AUDCLNT_E_DEVICE_IN_USE:
                    throw new DeviceException("Another app is using the headset in exclusive mode.");
                case AUDCLNT_E_DEVICE_INVALIDATED: case E_NOTFOUND: case RPC_E_DISCONNECTED:
                    throw new DeviceException("The headset was disconnected.");
                case AUDCLNT_E_SERVICE_NOT_RUNNING:
                    throw new DeviceException("The Windows audio service is not running.");
                case AUDCLNT_E_UNSUPPORTED_FORMAT:
                    throw new DeviceException("Windows does not accept the audio format for " + what + ".");
            }
            throw new DeviceException("Windows audio refused " + what + " (0x" + hr.ToString("X8") + ").");
        }

        /// <summary>The fields of a WAVEFORMATEX / WAVEFORMATEXTENSIBLE this file needs.</summary>
        sealed class Fmt
        {
            public int Tag, Channels, Rate, Bits, BlockAlign, Container;
            public uint Mask;
            public bool Float, Pcm;

            static readonly Guid SubPcm = new Guid("00000001-0000-0010-8000-00AA00389B71");
            static readonly Guid SubFloat = new Guid("00000003-0000-0010-8000-00AA00389B71");

            public bool Supported
            {
                get
                {
                    if (Channels < 1 || Rate < 8000) return false;
                    if (Float) return Container == 4 && Bits == 32;
                    return Pcm && (Container == 2 || Container == 3 || Container == 4);
                }
            }

            public static Fmt Read(IntPtr p)
            {
                var f = new Fmt();
                f.Tag = (ushort)Marshal.ReadInt16(p, 0);
                f.Channels = (ushort)Marshal.ReadInt16(p, 2);
                f.Rate = Marshal.ReadInt32(p, 4);
                f.BlockAlign = (ushort)Marshal.ReadInt16(p, 12);
                f.Bits = (ushort)Marshal.ReadInt16(p, 14);
                int cb = (ushort)Marshal.ReadInt16(p, 16);
                f.Container = f.Channels > 0 ? f.BlockAlign / f.Channels : 0;
                if (f.Tag == WAVE_FORMAT_EXTENSIBLE && cb >= 22)
                {
                    f.Mask = (uint)Marshal.ReadInt32(p, 20);
                    var sub = (Guid)Marshal.PtrToStructure(IntPtr.Add(p, 24), typeof(Guid));
                    f.Float = sub == SubFloat; f.Pcm = sub == SubPcm;
                }
                else { f.Float = f.Tag == WAVE_FORMAT_IEEE_FLOAT; f.Pcm = f.Tag == WAVE_FORMAT_PCM; }
                return f;
            }

            /// <summary>WAVEFORMATEXTENSIBLE float32 in CoTaskMem (caller frees).</summary>
            public static IntPtr FloatExtensible(int rate, int channels, uint mask)
            {
                IntPtr p = Marshal.AllocCoTaskMem(40);
                Marshal.WriteInt16(p, 0, unchecked((short)WAVE_FORMAT_EXTENSIBLE));
                Marshal.WriteInt16(p, 2, (short)channels);
                Marshal.WriteInt32(p, 4, rate);
                Marshal.WriteInt32(p, 8, rate * channels * 4);
                Marshal.WriteInt16(p, 12, (short)(channels * 4));
                Marshal.WriteInt16(p, 14, 32);
                Marshal.WriteInt16(p, 16, 22);
                Marshal.WriteInt16(p, 18, 32);   // valid bits
                Marshal.WriteInt32(p, 20, unchecked((int)mask));
                Marshal.StructureToPtr(SubFloat, IntPtr.Add(p, 24), false);
                return p;
            }

            public override string ToString()
            {
                return "tag 0x" + Tag.ToString("X4") + ", " + Channels + " ch, " + Rate + " Hz, " + Bits + " bit" + (Float ? " float" : Pcm ? " PCM" : "");
            }
        }

        /// <summary>Mono FIFO for the audio thread only (no locking).</summary>
        sealed class Ring
        {
            readonly float[] buf;
            int read, count;
            public Ring(int capacity) { buf = new float[capacity]; }
            public int Count { get { return count; } }

            public void Write(float[] src, int n)
            {
                if (n > buf.Length) { Drop(count); n = buf.Length; }   // cannot happen with the sizes used; stay safe
                if (count + n > buf.Length) Drop(count + n - buf.Length);
                int w = (read + count) % buf.Length;
                int first = Math.Min(n, buf.Length - w);
                Array.Copy(src, 0, buf, w, first);
                if (n > first) Array.Copy(src, first, buf, 0, n - first);
                count += n;
            }

            public void Read(float[] dst, int n)
            {
                n = Math.Min(n, count);
                int first = Math.Min(n, buf.Length - read);
                Array.Copy(buf, read, dst, 0, first);
                if (n > first) Array.Copy(buf, 0, dst, first, n - first);
                read = (read + n) % buf.Length; count -= n;
            }

            public void Drop(int n)
            {
                n = Math.Min(n, count);
                read = (read + n) % buf.Length; count -= n;
            }
        }

        // ---- COM declarations (private; audioclient.h, audiopolicy.h, avrt.h) ------------------------------------

        const int SHARED = 0;
        const uint CLSCTX_ALL = 23;
        const uint STREAMFLAGS_EVENTCALLBACK = 0x00040000, STREAMFLAGS_AUTOCONVERTPCM = 0x80000000, STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
        const uint BUFFERFLAGS_DATA_DISCONTINUITY = 0x1, BUFFERFLAGS_SILENT = 0x2;
        const int WAVE_FORMAT_PCM = 1, WAVE_FORMAT_IEEE_FLOAT = 3, WAVE_FORMAT_EXTENSIBLE = 0xFFFE;
        const int S_BUFFER_EMPTY = 0x08890001;
        const int E_ACCESSDENIED = unchecked((int)0x80070005), E_NOTFOUND = unchecked((int)0x80070490), RPC_E_DISCONNECTED = unchecked((int)0x80010108);
        const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004), AUDCLNT_E_UNSUPPORTED_FORMAT = unchecked((int)0x88890008);
        const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A), AUDCLNT_E_SERVICE_NOT_RUNNING = unchecked((int)0x88890010);

        [DllImport("avrt.dll", CharSet = CharSet.Unicode, EntryPoint = "AvSetMmThreadCharacteristicsW", SetLastError = true)]
        static extern IntPtr AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);
        [DllImport("avrt.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint frames);
            [PreserveSig] int GetStreamLatency(out long latency);
            [PreserveSig] int GetCurrentPadding(out uint frames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr format);
            [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
        }

        [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioRenderClient
        {
            [PreserveSig] int GetBuffer(uint framesRequested, out IntPtr data);
            [PreserveSig] int ReleaseBuffer(uint framesWritten, uint flags);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr data, out uint framesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
            [PreserveSig] int ReleaseBuffer(uint framesRead);
            [PreserveSig] int GetNextPacketSize(out uint framesInNextPacket);
        }

        // Only the first three methods are called; the rest of the vtable is never reached.
        [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid eventContext);
        }
    }
}

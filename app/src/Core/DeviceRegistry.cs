// Core\DeviceRegistry.cs - finds, opens and tracks devices for the UI (C# 5).
//   Scan  : one passive DeviceSnapshot -> every driver's Detect() -> conflict resolution by driver priority (logged).
//   Open  : each candidate gets its own serial worker thread; Open() and every later call for the devices behind that
//           candidate run on it (Run()). A slow, hung or crashing driver therefore never blocks the UI or another device.
//           Devices behind one candidate (mice on one Logitech receiver) share its worker: they share one HID link anyway.
//   Re-probe: on WM_DEVICECHANGE (message-only window, debounced 400 ms), on the poll timer, or RequestRefresh().
//           Candidates that are present but did not open (headset asleep) are retried every RetryInterval.
//   Events: Added / Removed / Changed are raised on registry threads - the UI must marshal to its dispatcher.
//   Detect: each driver's Detect runs with DetectPhase set and a time budget (DetectTimeoutMs). A driver that overruns is
//           logged and skipped (its existing entries are kept) until its detection returns.
//   Local packs: a candidate whose model comes from a local (not built-in) model pack is never opened automatically - the
//           user has to allow it once per session (AllowLocal), because opening means sending that pack's frames.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Perifericious
{
    public sealed class DeviceEventArgs : EventArgs
    {
        public IDevice Device;               // null for candidate-only changes
        public CandidateStatus Candidate;
        public string Message;
    }

    /// <summary>What the registry knows about one detected candidate (open or not).</summary>
    public sealed class CandidateStatus
    {
        public string DriverId, Key, Label;
        public SupportedModel Model;
        /// <summary>"Opening...", "Open", or the reason it is not open ("VOID WIRELESS v2: headset is off or asleep").</summary>
        public string State;
        public int DeviceCount;
        public DateTime LastAttemptUtc;
        /// <summary>The model comes from a local model pack: nothing is sent until the user allows it (DeviceRegistry.AllowLocal).</summary>
        public bool NeedsConsent;
        public override string ToString() { return DriverId + " " + (Label ?? Key) + ": " + State; }
    }

    /// <summary>One thread that runs queued work in order. Exceptions go to the returned task, never kill the thread.</summary>
    public sealed class SerialWorker : IDisposable
    {
        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly Thread thread;

        public SerialWorker(string name)
        {
            thread = new Thread(Loop) { IsBackground = true, Name = "Perifericious " + name };
            thread.Start();
        }

        void Loop()
        {
            foreach (var a in queue.GetConsumingEnumerable())
            {
                try { a(); } catch { }
            }
        }

        public int Pending { get { return queue.Count; } }
        public bool IsCurrentThread { get { return Thread.CurrentThread == thread; } }

        public Task<T> Run<T>(Func<T> f)
        {
            var tcs = new TaskCompletionSource<T>();
            Action a = () => { try { tcs.SetResult(f()); } catch (Exception ex) { tcs.SetException(ex); } };
            bool added = false;
            try { added = queue.TryAdd(a); } catch (InvalidOperationException) { }
            if (!added) tcs.SetException(new DeviceException("The device was disconnected"));
            return tcs.Task;
        }

        public Task Run(Action a) { return Run<bool>(() => { a(); return true; }); }

        /// <summary>Lets queued work finish, then ends the thread.</summary>
        public void Dispose() { try { queue.CompleteAdding(); } catch { } }
    }

    public sealed class DeviceRegistry : IDisposable
    {
        sealed class Entry
        {
            public DeviceCandidate Cand;
            public SerialWorker Worker;
            public readonly List<IDevice> Devices = new List<IDevice>();
            public CandidateStatus Status;
            public bool Opening, Gone;
            public DateTime NextTryUtc;
        }

        readonly List<IDeviceDriver> drivers;
        readonly object sync = new object();
        readonly object scanSync = new object();
        readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
        readonly Dictionary<IDevice, Entry> owner = new Dictionary<IDevice, Entry>();
        readonly List<string> log = new List<string>();
        readonly HashSet<string> logged = new HashSet<string>();
        Timer pollTimer, debounceTimer;
        DeviceChangeWatcher watcher;
        bool disposed;
        readonly Dictionary<string, Task> slowDetect = new Dictionary<string, Task>();   // driver id -> Detect still running
        readonly HashSet<string> allowedLocal = new HashSet<string>();                   // "driver|key" the user allowed

        /// <summary>Time budget for one driver's Detect (it must be passive and fast).</summary>
        public int DetectTimeoutMs = 2000;

        public event EventHandler<DeviceEventArgs> Added, Removed, Changed;

        /// <summary>How long a present-but-not-open candidate waits before the next open attempt.</summary>
        public TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

        public DeviceRegistry() : this(DriverCatalog.Drivers) { }

        public DeviceRegistry(IEnumerable<IDeviceDriver> drivers)
        {
            this.drivers = drivers.OrderByDescending(d => d.Priority).ToList();
        }

        public IList<IDeviceDriver> Drivers { get { return drivers.AsReadOnly(); } }

        /// <summary>Every open device (snapshot copy).</summary>
        public IList<IDevice> Devices { get { lock (sync) return entries.Values.SelectMany(e => e.Devices).ToList(); } }

        /// <summary>Every detected candidate with its state (snapshot copy).</summary>
        public IList<CandidateStatus> Candidates { get { lock (sync) return entries.Values.Select(e => e.Status).ToList(); } }

        /// <summary>Conflicts and driver errors (each distinct message once).</summary>
        public IList<string> Log { get { lock (sync) return log.ToList(); } }

        void Note(string msg)
        {
            lock (sync)
            {
                if (!logged.Add(msg)) return;
                log.Add(DateTime.Now.ToString("HH:mm:ss") + " " + msg);
                if (log.Count > 200) log.RemoveAt(0);
            }
        }

        /// <summary>Starts polling (and WM_DEVICECHANGE watching) and runs the first scan in the background.</summary>
        public void Start(int pollMs = 5000, bool watchDeviceChanges = true)
        {
            pollTimer = new Timer(_ => SafeRefresh(), null, 0, Math.Max(1000, pollMs));
            if (watchDeviceChanges)
            {
                try { watcher = new DeviceChangeWatcher(RequestRefresh); }
                catch (Exception ex) { Note("device-change notifications unavailable: " + ex.Message); }
            }
        }

        /// <summary>Debounced re-scan (bursts of WM_DEVICECHANGE collapse into one scan 400 ms after the last).</summary>
        public void RequestRefresh()
        {
            lock (sync)
            {
                if (disposed) return;
                if (debounceTimer == null) debounceTimer = new Timer(_ => SafeRefresh(), null, 400, Timeout.Infinite);
                else debounceTimer.Change(400, Timeout.Infinite);
            }
        }

        void SafeRefresh() { try { Refresh(); } catch (Exception ex) { Note("scan failed: " + ex.Message); } }

        /// <summary>Synchronous passive scan; opens run on the candidates' workers (use WaitIdle to wait for them).</summary>
        public void Refresh() { Refresh(DeviceSnapshot.Take()); }

        public void Refresh(DeviceSnapshot snap)
        {
            lock (scanSync)
            {
                if (disposed) return;
                var found = new List<DeviceCandidate>();
                var stale = new HashSet<string>();   // drivers without a result this scan: keep their entries as they are
                foreach (var d in drivers)
                {
                    Task pending;
                    if (slowDetect.TryGetValue(d.Id, out pending))
                    {
                        if (!pending.IsCompleted) { stale.Add(d.Id); continue; }
                        slowDetect.Remove(d.Id);
                    }
                    var drv = d;
                    var task = Task.Run(() =>
                    {
                        DetectPhase.Enter();
                        try { return (drv.Detect(snap) ?? new DeviceCandidate[0]).ToList(); }
                        finally { DetectPhase.Exit(); }
                    });
                    try
                    {
                        if (!task.Wait(DetectTimeoutMs))
                        {
                            slowDetect[d.Id] = task;
                            stale.Add(d.Id);
                            Note(d.Id + ": detection took longer than " + DetectTimeoutMs + " ms and was skipped (Detect must be passive)");
                            continue;
                        }
                        foreach (var c in task.Result)
                        {
                            if (c == null || string.IsNullOrEmpty(c.Key)) continue;
                            c.Driver = d;
                            found.Add(c);
                        }
                    }
                    catch (Exception ex)
                    {
                        var inner = ex is AggregateException && ex.InnerException != null ? ex.InnerException : ex;
                        Note(d.Id + ": detection failed: " + inner.Message);
                    }
                }
                var conflicts = new List<string>();
                var kept = ResolveConflicts(found, conflicts);
                foreach (var m in conflicts) Note(m);

                var now = DateTime.UtcNow;
                var toOpen = new List<Entry>();
                var removed = new List<Entry>();
                lock (sync)
                {
                    var present = new HashSet<string>();
                    foreach (var c in kept)
                    {
                        string id = c.Driver.Id + "|" + c.Key;
                        present.Add(id);
                        Entry e;
                        bool local = c.Model != null && c.Model.FromLocalFile && c.Driver.Id != DemoDevice.DemoDriverId && !allowedLocal.Contains(id);
                        if (!entries.TryGetValue(id, out e))
                        {
                            e = new Entry { Cand = c, Worker = new SerialWorker(c.Driver.Id) };
                            e.Status = new CandidateStatus { DriverId = c.Driver.Id, Key = c.Key, Label = c.Label ?? c.Key, Model = c.Model, State = "Opening..." };
                            entries[id] = e;
                            if (local) { e.Status.NeedsConsent = true; e.Status.State = "Found - its model comes from a local device file, so Perifericious waits for your OK before talking to it"; }
                            else toOpen.Add(e);
                        }
                        else
                        {
                            bool wantsMore = e.Devices.Count == 0 || (e.Cand.Driver is IMultiDeviceDriver && Waiting(e.Cand));
                            if (!local && !e.Opening && wantsMore && now >= e.NextTryUtc) toOpen.Add(e);
                        }
                    }
                    foreach (var kv in entries.ToList())
                        if (!present.Contains(kv.Key) && !stale.Contains(kv.Value.Cand.Driver.Id)) { kv.Value.Gone = true; entries.Remove(kv.Key); removed.Add(kv.Value); }
                    foreach (var e in toOpen) { e.Opening = true; }
                }
                foreach (var e in removed) Retire(e);
                foreach (var e in toOpen) ScheduleOpen(e);
            }
        }

        static bool Waiting(DeviceCandidate c) { return !string.IsNullOrEmpty(c.Waiting); }

        /// <summary>The user allowed a candidate whose model comes from a local model pack (this session only): open it now.</summary>
        public void AllowLocal(string driverId, string key)
        {
            Entry e;
            lock (sync)
            {
                string id = driverId + "|" + key;
                allowedLocal.Add(id);
                if (!entries.TryGetValue(id, out e) || e.Opening || e.Gone) return;
                e.Status.NeedsConsent = false;
                e.Opening = true;
            }
            ScheduleOpen(e);
        }

        /// <summary>Closes and re-opens the device's candidate (stale handle after sleep / resume). Removed then Added are raised.</summary>
        public void Reopen(IDevice device)
        {
            Entry e;
            lock (sync) owner.TryGetValue(device, out e);
            if (e == null) { RequestRefresh(); return; }
            ReopenEntry(e);
        }

        /// <summary>Re-opens every open device (after the PC resumes from sleep).</summary>
        public void ReopenAll()
        {
            List<Entry> l;
            lock (sync) l = entries.Values.Where(x => x.Devices.Count > 0).ToList();
            foreach (var e in l) ReopenEntry(e);
            RequestRefresh();
        }

        void ReopenEntry(Entry e)
        {
            List<IDevice> devs;
            lock (sync)
            {
                if (e.Gone || e.Opening) return;
                devs = e.Devices.ToList();
                foreach (var d in devs) owner.Remove(d);
                e.Devices.Clear();
                e.Status.DeviceCount = 0;
                e.Opening = true;
            }
            e.Worker.Run(() => { foreach (var d in devs) { try { d.Dispose(); } catch { } } });
            foreach (var d in devs) Raise(Removed, new DeviceEventArgs { Device = d, Candidate = e.Status, Message = "reopening" });
            ScheduleOpen(e);
        }

        /// <summary>Keeps, for every HID collection, only the candidate of the highest-priority driver. Two drivers claiming
        /// the same collection is a bug in one of them: it is resolved here and reported in 'conflicts'.</summary>
        public static List<DeviceCandidate> ResolveConflicts(IList<DeviceCandidate> all, List<string> conflicts)
        {
            var claimed = new Dictionary<string, DeviceCandidate>(StringComparer.OrdinalIgnoreCase);
            var kept = new List<DeviceCandidate>();
            var ordered = all.Select((c, i) => new { c, i }).OrderByDescending(x => x.c.Driver == null ? 0 : x.c.Driver.Priority).ThenBy(x => x.i).Select(x => x.c);
            foreach (var c in ordered)
            {
                DeviceCandidate winner = null; string path = null;
                foreach (var h in c.Interfaces ?? new List<HidInfo>())
                    if (h != null && claimed.TryGetValue(h.Path, out winner)) { path = h.Path; break; }
                if (winner != null)
                {
                    if (conflicts != null)
                        conflicts.Add(string.Format("conflict: drivers '{0}' (priority {1}) and '{2}' (priority {3}) both claim {4}; '{0}' wins",
                            winner.Driver.Id, winner.Driver.Priority, c.Driver.Id, c.Driver.Priority, path));
                    continue;
                }
                foreach (var h in c.Interfaces ?? new List<HidInfo>()) if (h != null) claimed[h.Path] = c;
                kept.Add(c);
            }
            return kept;
        }

        void ScheduleOpen(Entry e)
        {
            lock (sync) e.Status.State = e.Devices.Count > 0 ? e.Status.State : "Opening...";
            e.Worker.Run(() =>
            {
                var opened = new List<IDevice>();
                string problem = null;
                try
                {
                    var multi = e.Cand.Driver as IMultiDeviceDriver;
                    if (multi != null)
                    {
                        List<string> already;
                        lock (sync) already = e.Devices.Select(x => x.Key).ToList();
                        var l = multi.OpenAll(e.Cand, already);
                        if (l != null) opened.AddRange(l.Where(x => x != null));
                        if (opened.Count == 0 && already.Count == 0) problem = e.Cand.Waiting ?? "No device answered";
                    }
                    else
                    {
                        var d = e.Cand.Driver.Open(e.Cand);
                        if (d != null) opened.Add(d); else problem = "No device answered";
                    }
                }
                catch (DeviceException ex) { problem = ex.Message; }
                catch (Exception ex) { problem = "Driver error: " + ex.Message; Note(e.Cand.Driver.Id + ": open failed: " + ex); }

                bool gone; string before;
                lock (sync)
                {
                    e.Opening = false;
                    e.Status.LastAttemptUtc = DateTime.UtcNow;
                    e.NextTryUtc = DateTime.UtcNow + RetryInterval;
                    gone = e.Gone;
                    before = e.Status.State;
                    if (!gone)
                    {
                        foreach (var d in opened) { e.Devices.Add(d); owner[d] = e; }
                        e.Status.DeviceCount = e.Devices.Count;
                        if (e.Devices.Count > 0) e.Status.State = Waiting(e.Cand) ? "Open (" + e.Cand.Waiting + ")" : "Open";
                        else e.Status.State = problem ?? "No device answered";
                        if (e.Devices.Count > 0 && e.Status.Model == null) e.Status.Model = e.Devices[0].Model;
                    }
                }
                if (gone) { foreach (var d in opened) { try { d.Dispose(); } catch { } } return; }
                foreach (var d in opened) Raise(Added, new DeviceEventArgs { Device = d, Candidate = e.Status });
                if (opened.Count == 0 && before != e.Status.State) Raise(Changed, new DeviceEventArgs { Candidate = e.Status, Message = e.Status.State });
            });
        }

        void Retire(Entry e)
        {
            List<IDevice> devs;
            lock (sync) { devs = e.Devices.ToList(); foreach (var d in devs) owner.Remove(d); e.Devices.Clear(); e.Status.State = "Removed"; }
            e.Worker.Run(() => { foreach (var d in devs) { try { d.Dispose(); } catch { } } });
            e.Worker.Dispose();
            foreach (var d in devs) Raise(Removed, new DeviceEventArgs { Device = d, Candidate = e.Status, Message = "unplugged" });
            if (devs.Count == 0) Raise(Changed, new DeviceEventArgs { Candidate = e.Status, Message = "Removed" });
        }

        void Raise(EventHandler<DeviceEventArgs> h, DeviceEventArgs a)
        {
            if (h == null) return;
            foreach (EventHandler<DeviceEventArgs> one in h.GetInvocationList())
            {
                try { one(this, a); } catch (Exception ex) { Note("event handler failed: " + ex.Message); }
            }
        }

        /// <summary>Runs f on the device's serial worker. A DeviceException (device asleep, unplugged...) also raises Changed.</summary>
        public Task<T> Run<T>(IDevice device, Func<T> f)
        {
            Entry e;
            lock (sync) owner.TryGetValue(device, out e);
            if (e == null)
            {
                var t = new TaskCompletionSource<T>();
                t.SetException(new DeviceException("The device was disconnected"));
                return t.Task;
            }
            return e.Worker.Run(() =>
            {
                try { return f(); }
                catch (DeviceException ex)
                {
                    Raise(Changed, new DeviceEventArgs { Device = device, Candidate = e.Status, Message = ex.Message });
                    throw;
                }
            });
        }

        public Task Run(IDevice device, Action a) { return Run<bool>(device, () => { a(); return true; }); }

        /// <summary>Waits until no open attempt is in flight (console tools, tests). True when idle.</summary>
        public bool WaitIdle(int timeoutMs)
        {
            var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end)
            {
                bool busy;
                lock (sync) busy = entries.Values.Any(e => e.Opening);
                if (!busy) return true;
                Thread.Sleep(20);
            }
            return false;
        }

        public void Dispose()
        {
            List<Entry> all;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                all = entries.Values.ToList();
                entries.Clear();
            }
            if (pollTimer != null) pollTimer.Dispose();
            if (debounceTimer != null) debounceTimer.Dispose();
            if (watcher != null) watcher.Dispose();
            lock (scanSync) { }
            foreach (var e in all) { e.Gone = true; Retire(e); }
        }
    }

    /// <summary>Message-only window that calls back on WM_DEVICECHANGE arrival/removal of any device interface.</summary>
    public sealed class DeviceChangeWatcher : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr RegisterDeviceNotification(IntPtr h, IntPtr filter, int flags);
        [DllImport("user32.dll")] static extern bool UnregisterDeviceNotification(IntPtr h);
        [DllImport("user32.dll")] static extern bool PostThreadMessage(int threadId, int msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] static extern int GetCurrentThreadId();

        const int WM_DEVICECHANGE = 0x0219, WM_QUIT = 0x0012;
        const int DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVNODES_CHANGED = 0x0007;
        const int DEVICE_NOTIFY_ALL_INTERFACE_CLASSES = 4;

        readonly Action onChange;
        readonly Thread thread;
        int threadId;
        readonly ManualResetEvent ready = new ManualResetEvent(false);
        Exception startError;

        sealed class Wnd : System.Windows.Forms.NativeWindow
        {
            readonly Action cb;
            public Wnd(Action cb) { this.cb = cb; }
            protected override void WndProc(ref System.Windows.Forms.Message m)
            {
                if (m.Msg == WM_DEVICECHANGE)
                {
                    int e = m.WParam.ToInt32();
                    if (e == DBT_DEVICEARRIVAL || e == DBT_DEVICEREMOVECOMPLETE || e == DBT_DEVNODES_CHANGED) { try { cb(); } catch { } }
                }
                base.WndProc(ref m);
            }
        }

        public DeviceChangeWatcher(Action onChange)
        {
            this.onChange = onChange;
            thread = new Thread(Loop) { IsBackground = true, Name = "Perifericious device-change watcher" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.WaitOne(3000);
            if (startError != null) throw startError;
        }

        void Loop()
        {
            Wnd w = null; IntPtr reg = IntPtr.Zero, filter = IntPtr.Zero;
            try
            {
                threadId = GetCurrentThreadId();
                w = new Wnd(onChange);
                w.CreateHandle(new System.Windows.Forms.CreateParams { Parent = new IntPtr(-3) });   // HWND_MESSAGE
                // DEV_BROADCAST_DEVICEINTERFACE_W: size, devicetype 5, reserved, class guid, name[1]
                int size = 4 + 4 + 4 + 16 + 2;
                filter = Marshal.AllocHGlobal(size + 2);
                for (int i = 0; i < size + 2; i++) Marshal.WriteByte(filter, i, 0);
                Marshal.WriteInt32(filter, 0, size);
                Marshal.WriteInt32(filter, 4, 5);
                reg = RegisterDeviceNotification(w.Handle, filter, DEVICE_NOTIFY_ALL_INTERFACE_CLASSES);
            }
            catch (Exception ex) { startError = ex; }
            ready.Set();
            if (startError != null) return;
            try { System.Windows.Forms.Application.Run(); }
            catch { }
            finally
            {
                if (reg != IntPtr.Zero) UnregisterDeviceNotification(reg);
                if (filter != IntPtr.Zero) Marshal.FreeHGlobal(filter);
                try { w.DestroyHandle(); } catch { }
            }
        }

        public void Dispose() { if (threadId != 0) PostThreadMessage(threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero); }
    }
}

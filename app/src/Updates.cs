// Updates.cs - vendor update CHECK (and optional download + checksum verify). Never flashes or installs anything.
// C# 5 / .NET Framework 4.x. Port of updates.ps1 (proven), extended for Lenovo matching.
//
// Sources (public metadata only; nothing about this PC is sent - plain GETs with a generic User-Agent):
//   Corsair : https://www.corsair.com/firmware-storage/firmware/public/mapping.json (+ /fw/<model>.json)
//   Lenovo  : https://download.lenovo.com/catalog/<MachineType>_Win11.xml (+ one descriptor XML per package)
//   Logitech LIGHTSPEED / Bose NC 700 / Razer BlackShark V2 HyperSpeed: no open feed -> NoFeed rows.
//
// Local inputs (no WMI, no PowerShell, no admin):
//   - Present PnP devices + hardware IDs + driver versions: SetupAPI (DIGCF_PRESENT|DIGCF_ALLCLASSES) and
//     SetupDiGetDevicePropertyW(DEVPKEY_Device_DriverVersion). Same data Win32_PnPSignedDriver exposes, ~20x faster.
//   - BIOS version / manufacturer / machine type: HKLM\HARDWARE\DESCRIPTION\System\BIOS (same source as Win32_BIOS).
//   - Windows build: HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\CurrentBuildNumber.
//   - Corsair installed versions: caller overrides (live device reads) else the newest iCUE log (read with shared access).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.Win32;

namespace Perifericious
{
    public enum UpdateStatus { UpToDate, UpdateAvailable, Unknown, NoFeed }

    public sealed class UpdateItem
    {
        public string Vendor;          // "Corsair", "Lenovo", "Logitech", "Bose", "Razer"
        public string Device;          // human name, e.g. "VOID WIRELESS V2", "BIOS Update Utility - 11"
        public string Installed;       // installed version, or null if unknown
        public string Latest;          // latest version offered by the vendor, or null
        public UpdateStatus Status;
        public string Note;            // short human note (where the installed version came from, why Unknown...), may be null
        public DateTime? ReleaseDate;  // vendor release date (UTC date), may be null
        public string DownloadUrl;     // official package URL, null if none
        public string Sha512Base64;    // Corsair feed integrity (base64 sha512), null if none
        public string Sha256Hex;       // Lenovo descriptor checksum (hex sha256), null if none
        public long DownloadSize;      // bytes, 0 if unknown
        public string VendorPageUrl;   // page the user can open in a browser, never null
        public override string ToString()
        {
            return string.Format("{0} | {1} | {2} -> {3} | {4}", Vendor, Device, Installed ?? "-", Latest ?? "-", Status);
        }
    }

    public static class UpdateChecker
    {
        public const string UserAgent = "Perifericious-update-check/0.3.0";
        const string CorsairBase = "https://www.corsair.com/firmware-storage/firmware/public";
        const string CorsairPage = "https://www.corsair.com/us/en/s/downloads";
        const string LenovoPage = "https://pcsupport.lenovo.com/";
        static readonly object initLock = new object();
        static HttpClient http;

        static HttpClient Http
        {
            get
            {
                lock (initLock)
                {
                    if (http == null)
                    {
                        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                        ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 12);
                        var h = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate });
                        h.Timeout = TimeSpan.FromSeconds(20);
                        h.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
                        http = h;
                    }
                    return http;
                }
            }
        }

        static void Report(IProgress<string> p, string msg) { if (p != null) p.Report(msg); }

        // ================================================================ public API

        /// <summary>Checks every vendor concurrently. Never throws for network/feed errors: they become Unknown rows.
        /// installedOverrides: versions read live from devices, keys "corsair:10760" (receiver) / "corsair:10761" (headset),
        /// "logitech:g305" (mouse firmware, shown on its no-feed row). May be null.</summary>
        public static async Task<List<UpdateItem>> CheckAsync(IDictionary<string, string> installedOverrides, IProgress<string> progress)
        {
            var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (installedOverrides != null) foreach (var kv in installedOverrides) if (!string.IsNullOrEmpty(kv.Value)) overrides[kv.Key] = kv.Value.Trim();

            Report(progress, "Scanning devices...");
            var pnpTask = Task.Run(() => Pnp.Enumerate());
            var corsairTask = Task.Run(() => CheckCorsairAsync(overrides, pnpTask, progress));
            var lenovoTask = Task.Run(() => CheckLenovoAsync(pnpTask, progress));
            await Task.WhenAll(corsairTask, lenovoTask).ConfigureAwait(false);

            var rows = new List<UpdateItem>();
            rows.AddRange(corsairTask.Result);
            rows.AddRange(lenovoTask.Result);
            rows.AddRange(NoFeedRows(overrides));
            Report(progress, "Done");
            // Order: what needs attention first - updates, can't tell, no feed, then up to date; vendor; device.
            return rows.OrderBy(r => StatusOrder(r.Status)).ThenBy(r => r.Vendor).ThenBy(r => r.Device).ToList();
        }

        static int StatusOrder(UpdateStatus s)
        {
            switch (s) { case UpdateStatus.UpdateAvailable: return 0; case UpdateStatus.Unknown: return 1; case UpdateStatus.NoFeed: return 2; default: return 3; }
        }

        /// <summary>Downloads item.DownloadUrl into folder and verifies the vendor checksum (sha512 or sha256).
        /// Returns the full path. On mismatch the file is deleted and DeviceException is thrown. Refuses items with no checksum.
        /// Never runs or flashes anything. progress reports 0..1 (may be null).</summary>
        public static async Task<string> DownloadAsync(UpdateItem item, string folder, IProgress<double> progress)
        {
            if (item == null || string.IsNullOrEmpty(item.DownloadUrl)) throw new DeviceException("This update has no download link");
            if (string.IsNullOrEmpty(item.Sha512Base64) && string.IsNullOrEmpty(item.Sha256Hex))
                throw new DeviceException("The vendor publishes no checksum for this file - not downloading it");
            Directory.CreateDirectory(folder);
            string name = Path.GetFileName(new Uri(item.DownloadUrl).AbsolutePath);
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            if (string.IsNullOrEmpty(name)) name = "download.bin";
            string dest = Path.Combine(folder, name), part = dest + ".part";
            try
            {
                using (var resp = await Http.GetAsync(item.DownloadUrl, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new DeviceException("Download failed: server said " + (int)resp.StatusCode);
                    long total = resp.Content.Headers.ContentLength ?? item.DownloadSize;
                    using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        var buf = new byte[81920]; long done = 0; int n;
                        while ((n = await src.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buf, 0, n).ConfigureAwait(false);
                            done += n;
                            if (progress != null && total > 0) progress.Report(Math.Min(1.0, (double)done / total));
                        }
                    }
                }
            }
            catch (DeviceException) { TryDelete(part); throw; }
            catch (Exception ex) { TryDelete(part); throw new DeviceException("Download failed: " + ex.Message); }

            VerifyOrDelete(part, item.Sha512Base64, item.Sha256Hex);   // throws + deletes on mismatch
            TryDelete(dest);
            File.Move(part, dest);
            if (progress != null) progress.Report(1.0);
            return dest;
        }

        /// <summary>True if the file matches the given checksum(s). Pass null for a hash you don't have; at least one is required.</summary>
        public static bool VerifyFile(string path, string sha512Base64, string sha256Hex)
        {
            if (string.IsNullOrEmpty(sha512Base64) && string.IsNullOrEmpty(sha256Hex)) return false;
            if (!string.IsNullOrEmpty(sha512Base64))
            {
                string want = sha512Base64.Trim();
                if (want.StartsWith("sha512-", StringComparison.OrdinalIgnoreCase)) want = want.Substring(7);
                using (var h = SHA512.Create()) using (var s = File.OpenRead(path))
                    if (Convert.ToBase64String(h.ComputeHash(s)) != want) return false;
            }
            if (!string.IsNullOrEmpty(sha256Hex))
            {
                using (var h = SHA256.Create()) using (var s = File.OpenRead(path))
                    if (!string.Equals(BitConverter.ToString(h.ComputeHash(s)).Replace("-", ""), sha256Hex.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            }
            return true;
        }

        /// <summary>Verifies; on mismatch deletes the file and throws DeviceException.</summary>
        public static void VerifyOrDelete(string path, string sha512Base64, string sha256Hex)
        {
            bool ok;
            try { ok = VerifyFile(path, sha512Base64, sha256Hex); }
            catch (Exception ex) { TryDelete(path); throw new DeviceException("Could not verify the download: " + ex.Message); }
            if (!ok) { TryDelete(path); throw new DeviceException("Checksum mismatch - the downloaded file was deleted"); }
        }

        static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }

        // ================================================================ HTTP helpers

        static async Task<string> GetText(string url)
        {
            using (var resp = await Http.GetAsync(url).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) throw new Exception("HTTP " + (int)resp.StatusCode + " for " + url);
                var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                // Decode ourselves: Lenovo XML starts with a UTF-8 BOM that some decoders mangle.
                return Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            }
        }

        static async Task<XmlDocument> GetXml(string url)
        {
            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(await GetText(url).ConfigureAwait(false));
            return doc;
        }

        // ================================================================ Version helpers

        /// <summary>Numeric dotted version compare. Returns null if either side is not purely numeric dotted.</summary>
        internal static int? CompareVersions(string a, string b)
        {
            var x = ParseVer(a); var y = ParseVer(b);
            if (x == null || y == null) return null;
            int n = Math.Max(x.Length, y.Length);
            for (int i = 0; i < n; i++)
            {
                long p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
                if (p != q) return p < q ? -1 : 1;
            }
            return 0;
        }

        static long[] ParseVer(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var parts = s.Trim().Split('.');
            var r = new long[parts.Length];
            for (int i = 0; i < parts.Length; i++) if (!long.TryParse(parts[i], out r[i])) return null;
            return r;
        }

        static bool Glob(string text, string pattern)
        {
            if (text == null || pattern == null) return false;
            string rx = "^" + Regex.Escape(pattern.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(text.Trim(), rx, RegexOptions.IgnoreCase);
        }

        // ================================================================ Corsair

        static readonly int[] CorsairKnown = { 10760, 10761 };   // VOID WIRELESS V2 receiver (0x2A08) / headset (0x2A09)

        static async Task<List<UpdateItem>> CheckCorsairAsync(Dictionary<string, string> overrides, Task<List<PnpDevice>> pnpTask, IProgress<string> progress)
        {
            var rows = new List<UpdateItem>();
            Report(progress, "Checking Corsair...");
            var mapTask = GetText(CorsairBase + "/mapping.json");
            var installed = new Dictionary<int, string>();
            var fromLog = new HashSet<int>();
            foreach (var pid in CorsairKnown)
            {
                string v;
                if (overrides.TryGetValue("corsair:" + pid, out v)) installed[pid] = v;
            }
            if (CorsairKnown.Any(p => !installed.ContainsKey(p)))
            {
                foreach (var kv in ReadIcueLog())
                    if (!installed.ContainsKey(kv.Key)) { installed[kv.Key] = kv.Value; fromLog.Add(kv.Key); }
            }
            var wanted = new HashSet<int>(installed.Keys);
            try
            {
                foreach (var d in await pnpTask.ConfigureAwait(false))
                {
                    var m = Regex.Match(d.InstanceId, @"^USB\\VID_1B1C&PID_([0-9A-F]{4})$", RegexOptions.IgnoreCase);
                    if (m.Success) wanted.Add(Convert.ToInt32(m.Groups[1].Value, 16));
                }
            }
            catch { }
            foreach (var pid in CorsairKnown) wanted.Add(pid);   // the user's headset: always show it

            try
            {
                var map = Json.Parse(await mapTask.ConfigureAwait(false)) as Dictionary<string, object>;
                var devices = map == null ? null : Json.Get(map, "devices") as List<object>;
                if (devices == null) throw new Exception("unexpected mapping.json format");
                var jobs = new List<Task<List<UpdateItem>>>();
                foreach (var o in devices)
                {
                    var e = o as Dictionary<string, object>;
                    if (e == null) continue;
                    int pid = (int)Json.Num(Json.Get(e, "usb-pid"));
                    if (!wanted.Contains(pid)) continue;
                    string inst; installed.TryGetValue(pid, out inst);
                    jobs.Add(CorsairPackages(e, inst, fromLog.Contains(pid)));
                }
                foreach (var j in jobs)
                {
                    try { rows.AddRange(await j.ConfigureAwait(false)); }
                    catch (Exception ex) { rows.Add(Unknown("Corsair", "firmware feed", "Feed check failed: " + ex.Message, CorsairPage)); }
                }
            }
            catch (Exception ex)
            {
                rows.Add(Unknown("Corsair", "firmware feed", "Feed check failed: " + ex.Message, CorsairPage));
            }
            return rows;
        }

        static async Task<List<UpdateItem>> CorsairPackages(Dictionary<string, object> e, string inst, bool instFromLog)
        {
            var rows = new List<UpdateItem>();
            string model = Json.Str(Json.Get(e, "model-name")) ?? "Corsair device";
            var fw = Json.Parse(await GetText(CorsairBase + Json.Str(Json.Get(e, "firmware-url"))).ConfigureAwait(false)) as Dictionary<string, object>;
            var pkgs = fw == null ? null : Json.Get(fw, "packages") as Dictionary<string, object>;
            if (pkgs == null) throw new Exception("unexpected firmware feed format for " + model);
            foreach (var kv in pkgs)
            {
                var p = kv.Value as Dictionary<string, object>;
                if (p == null) continue;
                var provides = Json.Get(p, "provides") as Dictionary<string, object>;
                string latest = provides == null ? null : Json.Str(Json.Get(provides, "application"));
                string source = Json.Str(Json.Get(p, "source"));
                string integrity = Json.Str(Json.Get(p, "integrity"));
                DateTime rd; DateTime? release = null;
                if (DateTime.TryParse(Json.Str(Json.Get(p, "release-date")), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out rd)) release = rd.Date;
                var item = new UpdateItem
                {
                    Vendor = "Corsair", Device = model, Installed = inst, Latest = latest, ReleaseDate = release,
                    DownloadUrl = string.IsNullOrEmpty(source) ? null : CorsairBase + "/fw/" + source,
                    Sha512Base64 = (integrity != null && integrity.StartsWith("sha512-", StringComparison.OrdinalIgnoreCase)) ? integrity.Substring(7) : null,
                    VendorPageUrl = CorsairPage
                };
                if (item.Sha512Base64 == null) item.DownloadUrl = null;   // never offer an unverifiable download
                var notes = new List<string>();
                if (inst == null || latest == null)
                {
                    item.Status = UpdateStatus.Unknown;
                    notes.Add(inst == null ? "Installed version unknown - turn the headset on (or open iCUE once) and check again" : "Feed has no version");
                }
                else
                {
                    int? c = CompareVersions(inst, latest);
                    item.Status = c == null ? (string.Equals(inst, latest, StringComparison.OrdinalIgnoreCase) ? UpdateStatus.UpToDate : UpdateStatus.Unknown)
                                : (c.Value >= 0 ? UpdateStatus.UpToDate : UpdateStatus.UpdateAvailable);
                    if (instFromLog) notes.Add("installed version from iCUE log (device not reachable now)");
                }
                item.Note = notes.Count == 0 ? null : string.Join("; ", notes);
                rows.Add(item);
            }
            return rows;
        }

        /// <summary>Newest firmware versions iCUE logged, by USB PID. iCUE writes a header line followed by
        /// 'Application: "x"' / 'Application-Dongle: "y"' lines. Files are read newest-first with shared access
        /// (iCUE keeps its current log open). Within one file the last mention wins.</summary>
        internal static Dictionary<int, string> ReadIcueLog()
        {
            var found = new Dictionary<int, string>();
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Corsair\Logs\CUE5");
            FileInfo[] logs;
            try { logs = new DirectoryInfo(dir).GetFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).ToArray(); }
            catch { return found; }
            var hdrRx = new Regex(@"VOID WIRELESS V2( DONGLE)? firmware versions:");
            var verRx = new Regex(@"^Application(-Dongle)?: ""([\d.]+)""");
            foreach (var f in logs)
            {
                if (found.ContainsKey(10760) && found.ContainsKey(10761)) break;
                string text;
                try
                {
                    using (var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs)) text = sr.ReadToEnd();
                }
                catch { continue; }
                var fromFile = new Dictionary<int, string>();
                string hdr = null;
                foreach (var line in text.Split('\n'))
                {
                    var l = line.TrimEnd('\r');
                    var m = hdrRx.Match(l);
                    if (m.Success) { hdr = m.Groups[1].Success ? "dongle" : "headset"; continue; }
                    if (hdr != null)
                    {
                        var v = verRx.Match(l);
                        if (v.Success)
                        {
                            int pid = (v.Groups[1].Success || hdr == "dongle") ? 10760 : 10761;
                            fromFile[pid] = v.Groups[2].Value;
                            continue;
                        }
                    }
                    hdr = null;
                }
                foreach (var kv in fromFile) if (!found.ContainsKey(kv.Key)) found[kv.Key] = kv.Value;
            }
            return found;
        }

        // ================================================================ Lenovo

        sealed class LenovoCtx
        {
            public List<PnpDevice> Devices;
            public string Bios;
            public int Build;
            public bool Is64;
            public string Installed, Wanted;     // first concrete comparison seen (for display)
            public bool OldEvidence;             // a present device / BIOS / registry value is provably older than required
            public string NewerNote;             // set when the installed BIOS is provably newer than the package
            public List<string> UnknownWhy = new List<string>();
        }

        enum Tri { F, T, U }

        static async Task<List<UpdateItem>> CheckLenovoAsync(Task<List<PnpDevice>> pnpTask, IProgress<string> progress)
        {
            var rows = new List<UpdateItem>();
            string manu = null, product = null, bios = null;
            try
            {
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS"))
                {
                    if (k != null) { manu = k.GetValue("SystemManufacturer") as string; product = k.GetValue("SystemProductName") as string; bios = k.GetValue("BIOSVersion") as string; }
                }
            }
            catch { }
            if (manu == null || manu.IndexOf("LENOVO", StringComparison.OrdinalIgnoreCase) < 0) return rows;
            string mt = Regex.Replace((product ?? "").ToUpperInvariant(), "[^0-9A-Z]", "");
            if (mt.Length < 4) return rows;
            mt = mt.Substring(0, 4);
            int build = WindowsBuild();
            string catUrl = "https://download.lenovo.com/catalog/" + mt + (build >= 22000 ? "_Win11.xml" : "_Win10.xml");
            Report(progress, "Checking Lenovo catalog...");

            XmlDocument cat;
            try { cat = await GetXml(catUrl).ConfigureAwait(false); }
            catch (Exception ex) { rows.Add(Unknown("Lenovo", "catalog " + mt, "Catalog check failed: " + ex.Message, LenovoPage)); return rows; }

            List<PnpDevice> devices;
            try { devices = await pnpTask.ConfigureAwait(false); }
            catch { devices = new List<PnpDevice>(); }

            var locations = new List<string>();
            foreach (XmlNode n in cat.SelectNodes("/packages/package/location")) { var s = n.InnerText.Trim(); if (s.Length > 0) locations.Add(s); }
            Report(progress, "Checking " + locations.Count + " Lenovo packages...");

            var gate = new SemaphoreSlim(6);
            var jobs = locations.Select(async loc =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try { return LenovoPackage(await GetXml(loc).ConfigureAwait(false), loc, devices, bios, build); }
                catch { return null; }    // one unreachable descriptor must not hide the rest
                finally { gate.Release(); }
            }).ToList();
            var results = await Task.WhenAll(jobs).ConfigureAwait(false);
            rows.AddRange(results.Where(r => r != null));   // null = not applicable to this PC, or descriptor unreachable
            return rows;
        }

        static int WindowsBuild()
        {
            try
            {
                using (var k = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    int b; if (k != null && int.TryParse(k.GetValue("CurrentBuildNumber") as string, out b)) return b;
                }
            }
            catch { }
            return Environment.OSVersion.Version.Build;
        }

        /// <summary>Evaluates one Lenovo package descriptor. Returns null when the package does not apply to this PC.</summary>
        static UpdateItem LenovoPackage(XmlDocument x, string location, List<PnpDevice> devices, string bios, int build)
        {
            var pkg = x.SelectSingleNode("/Package") as XmlElement;
            if (pkg == null) return null;
            string title = Text(pkg.SelectSingleNode("Title/Desc[@id='EN']")) ?? Text(pkg.SelectSingleNode("Title/Desc")) ?? pkg.GetAttribute("name");
            string baseUrl = location.Substring(0, location.LastIndexOf('/') + 1);
            var item = new UpdateItem { Vendor = "Lenovo", Device = title, Latest = pkg.GetAttribute("version"), VendorPageUrl = LenovoPage };
            DateTime rd;
            if (DateTime.TryParse(Text(pkg.SelectSingleNode("ReleaseDate")), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out rd)) item.ReleaseDate = rd.Date;
            var file = pkg.SelectSingleNode("Files/Installer/File");
            if (file != null)
            {
                string name = Text(file.SelectSingleNode("Name")), crc = Text(file.SelectSingleNode("CRC"));
                long size; long.TryParse(Text(file.SelectSingleNode("Size")), out size);
                if (!string.IsNullOrEmpty(name) && crc != null && Regex.IsMatch(crc, "^[0-9A-Fa-f]{64}$"))
                { item.DownloadUrl = baseUrl + name; item.Sha256Hex = crc; item.DownloadSize = size; }
            }
            var readme = pkg.SelectSingleNode("Files/Readme/File/Name");
            if (readme != null && Text(readme) != null) item.VendorPageUrl = baseUrl + Text(readme);

            var ctx = new LenovoCtx { Devices = devices, Bios = bios, Build = build, Is64 = Environment.Is64BitOperatingSystem };
            var detectNode = pkg.SelectSingleNode("DetectInstall") as XmlElement;
            var detectRoot = detectNode == null ? null : detectNode.ChildNodes.OfType<XmlElement>().FirstOrDefault();
            Tri detect = detectRoot == null ? Tri.U : Eval(detectRoot, ctx, true);
            if (detectRoot == null) ctx.UnknownWhy.Add("Lenovo detects this one with its own tool");

            var depNode = pkg.SelectSingleNode("Dependencies") as XmlElement;
            var depRoot = depNode == null ? null : depNode.ChildNodes.OfType<XmlElement>().FirstOrDefault();
            var depCtx = new LenovoCtx { Devices = devices, Bios = bios, Build = build, Is64 = ctx.Is64 };
            Tri deps = depRoot == null ? Tri.T : Eval(depRoot, depCtx, false);

            item.Installed = ctx.Installed;
            if (ctx.Wanted != null && ctx.Installed != null && item.Latest != null && item.Latest.Contains("/")) item.Latest = ctx.Wanted;

            if (detect == Tri.T) { item.Status = UpdateStatus.UpToDate; return item; }
            if (deps == Tri.F)
            {
                if (detectRoot == null || detectRoot.Name != "_Bios") return null;   // not for this hardware/OS
                item.Status = UpdateStatus.Unknown;                                   // BIOS newer/other than Lenovo's list
                item.Note = "Installed BIOS is not one Lenovo's package upgrades from";
                return item;
            }
            if (detect == Tri.F && deps == Tri.T && ctx.OldEvidence)
            {
                item.Status = UpdateStatus.UpdateAvailable;
                return item;
            }
            item.Status = UpdateStatus.Unknown;
            if (ctx.NewerNote != null) item.Note = ctx.NewerNote;
            else if (detect == Tri.F && !ctx.OldEvidence) item.Note = "Not found on this PC, so there is nothing to compare";
            else if (deps == Tri.U && detect != Tri.U) item.Note = "Can't tell whether this package applies to this PC";
            else item.Note = ctx.UnknownWhy.Count > 0 ? ctx.UnknownWhy[0] : "Can't compare automatically";
            return item;
        }

        static string Text(XmlNode n)
        {
            if (n == null) return null;
            var s = n.InnerText; if (s == null) return null;
            s = s.Trim(); return s.Length == 0 ? null : s;
        }

        static Tri Eval(XmlElement e, LenovoCtx c, bool detect)
        {
            switch (e.Name)
            {
                case "And":
                {
                    bool unk = false;
                    foreach (var ch in e.ChildNodes.OfType<XmlElement>()) { var r = Eval(ch, c, detect); if (r == Tri.F) return Tri.F; if (r == Tri.U) unk = true; }
                    return unk ? Tri.U : Tri.T;
                }
                case "Or":
                {
                    bool unk = false;
                    // evaluate all children so display info / evidence is collected from every branch
                    bool any = false;
                    foreach (var ch in e.ChildNodes.OfType<XmlElement>()) { var r = Eval(ch, c, detect); if (r == Tri.T) any = true; if (r == Tri.U) unk = true; }
                    return any ? Tri.T : (unk ? Tri.U : Tri.F);
                }
                case "Not":
                {
                    var ch = e.ChildNodes.OfType<XmlElement>().FirstOrDefault();
                    if (ch == null) return Tri.U;
                    // evidence gathered under a Not means the opposite, so evaluate in a throw-away context
                    var tmp = new LenovoCtx { Devices = c.Devices, Bios = c.Bios, Build = c.Build, Is64 = c.Is64 };
                    var r = Eval(ch, tmp, detect);
                    return r == Tri.U ? Tri.U : (r == Tri.T ? Tri.F : Tri.T);
                }
                case "_PnPID":
                    return FindDevices(c.Devices, Text(e)).Any() ? Tri.T : Tri.F;
                case "_Driver":
                    return EvalDriver(e, c, detect);
                case "_Bios":
                {
                    if (c.Bios == null) { c.UnknownWhy.Add("BIOS version unreadable"); return Tri.U; }
                    var levels = e.SelectNodes("Level").Cast<XmlNode>().Select(Text).Where(s => s != null).ToList();
                    bool ok = levels.Any(l => Glob(c.Bios, l));
                    if (detect)
                    {
                        if (c.Installed == null) c.Installed = c.Bios;
                        if (!ok)
                        {
                            // Only an installed BIOS that is provably OLDER than the package level counts as "update available".
                            // A newer or incomparable BIOS must never be offered a (downgrade) package.
                            int cmp = CompareBiosLevels(c.Bios, levels);
                            if (cmp < 0) c.OldEvidence = true;
                            else if (cmp > 0) { c.NewerNote = "Installed BIOS is newer than Lenovo's package"; c.UnknownWhy.Insert(0, c.NewerNote); }
                            else c.UnknownWhy.Add("Installed BIOS version can't be compared with Lenovo's package");
                        }
                    }
                    return ok ? Tri.T : Tri.F;
                }
                case "_OS":
                {
                    string os = c.Build >= 22000 ? "WIN11" : (c.Build >= 10240 ? "WIN10" : "OTHER");
                    bool ok = e.SelectNodes("OS").Cast<XmlNode>().Any(o => Glob(os, Text(o)) || Glob(os + ".x", Text(o)));
                    return ok ? Tri.T : Tri.F;
                }
                case "_WindowsBuildVersion":
                {
                    var v = Text(e.SelectSingleNode("Version"));
                    return VersionInRange(c.Build.ToString(), v);
                }
                case "_CPUAddressWidth":
                {
                    var w = Text(e.SelectSingleNode("AddressWidth"));
                    return w == null ? Tri.U : ((w == "64") == c.Is64 ? Tri.T : Tri.F);
                }
                case "_RegistryKey":
                {
                    foreach (XmlNode k in e.SelectNodes("Key"))
                    {
                        using (var rk = OpenRegKey(Text(k))) { if (rk != null) return Tri.T; }
                    }
                    return Tri.F;
                }
                case "_RegistryKeyValue":
                {
                    string key = Text(e.SelectSingleNode("Key")), valName = Text(e.SelectSingleNode("KeyName")), spec = Text(e.SelectSingleNode("Version"));
                    var val = ReadRegValue(key, valName);
                    if (val == null) return Tri.F;                    // not installed at all (no evidence of an older version)
                    if (spec == null) return Tri.T;
                    var r = VersionInRange(val, spec);
                    if (detect)
                    {
                        if (c.Installed == null) { c.Installed = val; c.Wanted = SpecMin(spec); }
                        if (r == Tri.F && IsBelowMin(val, spec)) c.OldEvidence = true;
                        if (r == Tri.U) c.UnknownWhy.Add("Installed version '" + val + "' isn't comparable");
                    }
                    return r;
                }
                default:
                    c.UnknownWhy.Add("Uses a check Perifericious doesn't evaluate (" + e.Name.TrimStart('_') + ")");
                    return Tri.U;
            }
        }

        static Tri EvalDriver(XmlElement e, LenovoCtx c, bool detect)
        {
            var ids = e.SelectNodes("HardwareID").Cast<XmlNode>().Select(Text).Where(s => s != null).ToList();
            string spec = Text(e.SelectSingleNode("Version"));
            var matched = ids.SelectMany(id => FindDevices(c.Devices, id)).Distinct().ToList();
            if (matched.Count == 0) return Tri.F;                 // device absent -> nothing to compare, no evidence
            if (spec == null) { c.UnknownWhy.Add("Lenovo compares this driver by date only"); return Tri.U; }
            bool anyOk = false, anyUnknown = false, allBelow = true;
            foreach (var d in matched)
            {
                var r = VersionInRange(d.DriverVersion, spec);
                if (r == Tri.T) anyOk = true;
                if (r == Tri.U) anyUnknown = true;
                if (!IsBelowMin(d.DriverVersion, spec)) allBelow = false;
            }
            if (detect && c.Installed == null)
            {
                var show = matched.FirstOrDefault(d => d.DriverVersion != null);
                if (show != null) { c.Installed = show.DriverVersion; c.Wanted = SpecMin(spec); }
            }
            if (anyOk) return Tri.T;     // lean to "up to date" if any matching device already has the required driver
            if (anyUnknown) { if (detect) c.UnknownWhy.Add("Driver version not comparable"); return Tri.U; }
            if (detect && allBelow) c.OldEvidence = true;
            return Tri.F;
        }

        /// <summary>Lenovo BIOS level "KWCN45WW": 4-char family + 2+ digit build + "WW". Compares the installed BIOS with the
        /// package levels of the same family: -1 = older than every comparable level, +1 = newer than or equal to all of them,
        /// 0 = can't tell (different family, wildcard levels, unexpected format).</summary>
        internal static int CompareBiosLevels(string bios, IList<string> levels)
        {
            var m = Regex.Match(bios ?? "", @"^([A-Z0-9]{4})(\d+)([A-Z]*)$", RegexOptions.IgnoreCase);
            if (!m.Success) return 0;
            string fam = m.Groups[1].Value; int have = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            bool anyLower = false, anyHigher = false, any = false;
            foreach (var l in levels)
            {
                if (l == null || l.IndexOfAny(new[] { '*', '?' }) >= 0) return 0;
                var lm = Regex.Match(l.Trim(), @"^([A-Z0-9]{4})(\d+)([A-Z]*)$", RegexOptions.IgnoreCase);
                if (!lm.Success || !string.Equals(lm.Groups[1].Value, fam, StringComparison.OrdinalIgnoreCase)) return 0;
                int want = int.Parse(lm.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                any = true;
                if (have < want) anyLower = true; else anyHigher = true;
            }
            if (!any || (anyLower && anyHigher)) return 0;
            return anyLower ? -1 : 1;
        }

        static string SpecMin(string spec)
        {
            if (spec == null) return null;
            int i = spec.IndexOf('^');
            var s = i < 0 ? spec : spec.Substring(0, i);
            return s.Length == 0 ? null : s;
        }

        /// <summary>Lenovo version spec: "A" exact, "A^" A or newer, "^B" B or older, "A^B" between (inclusive).</summary>
        static Tri VersionInRange(string have, string spec)
        {
            if (spec == null) return Tri.U;
            if (have == null) return Tri.U;
            int i = spec.IndexOf('^');
            string lo = i < 0 ? spec : spec.Substring(0, i), hi = i < 0 ? spec : spec.Substring(i + 1);
            if (lo.Length > 0) { var c = CompareVersions(have, lo); if (c == null) return Tri.U; if (c.Value < 0) return Tri.F; }
            if (hi.Length > 0) { var c = CompareVersions(have, hi); if (c == null) return Tri.U; if (c.Value > 0) return Tri.F; }
            return Tri.T;
        }

        static bool IsBelowMin(string have, string spec)
        {
            var lo = SpecMin(spec);
            if (lo == null || have == null) return false;
            var c = CompareVersions(have, lo);
            return c != null && c.Value < 0;
        }

        /// <summary>Present devices whose hardware IDs contain the Lenovo ID at '&amp;' / '\' boundaries
        /// (Lenovo IDs may omit the bus prefix, e.g. "VEN_10EC&amp;DEV_0287" vs "HDAUDIO\FUNC_01&amp;VEN_10EC&amp;DEV_0287&amp;...").</summary>
        static IEnumerable<PnpDevice> FindDevices(List<PnpDevice> devices, string id)
        {
            if (string.IsNullOrEmpty(id)) yield break;
            string want = id.Trim().ToUpperInvariant();
            foreach (var d in devices)
            {
                foreach (var hw in d.HardwareIds)
                {
                    if (IdMatch(hw, want)) { yield return d; break; }
                }
            }
        }

        internal static bool IdMatch(string hw, string want)
        {
            int start = 0;
            while (true)
            {
                int i = hw.IndexOf(want, start, StringComparison.OrdinalIgnoreCase);
                if (i < 0) return false;
                bool leftOk = i == 0 || hw[i - 1] == '&' || hw[i - 1] == '\\';
                int end = i + want.Length;
                bool rightOk = end == hw.Length || hw[end] == '&' || hw[end] == '\\' || want.EndsWith("&") || want.EndsWith("\\");
                if (leftOk && rightOk) return true;
                start = i + 1;
            }
        }

        static RegistryKey OpenRegKey(string full)
        {
            if (string.IsNullOrEmpty(full)) return null;
            RegistryHive hive;
            string rest;
            if (full.StartsWith(@"HKEY_LOCAL_MACHINE\", StringComparison.OrdinalIgnoreCase)) { hive = RegistryHive.LocalMachine; rest = full.Substring(19); }
            else if (full.StartsWith(@"HKLM\", StringComparison.OrdinalIgnoreCase)) { hive = RegistryHive.LocalMachine; rest = full.Substring(5); }
            else if (full.StartsWith(@"HKEY_CURRENT_USER\", StringComparison.OrdinalIgnoreCase)) { hive = RegistryHive.CurrentUser; rest = full.Substring(18); }
            else return null;
            // Lenovo's tools are 32-bit and may see either view; accept the key in either.
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    var k = RegistryKey.OpenBaseKey(hive, view).OpenSubKey(rest);
                    if (k != null) return k;
                }
                catch { }
            }
            return null;
        }

        static string ReadRegValue(string key, string name)
        {
            var k = OpenRegKey(key);
            if (k == null) return null;
            using (k) { var v = k.GetValue(name); return v == null ? null : v.ToString().Trim(); }
        }

        // ================================================================ No-feed devices

        static IEnumerable<UpdateItem> NoFeedRows(Dictionary<string, string> overrides)
        {
            string g305;
            overrides.TryGetValue("logitech:g305", out g305);   // live mouse firmware, shown so it can be compared on the vendor page
            yield return new UpdateItem
            {
                Vendor = "Logitech", Device = "G305 LIGHTSPEED mouse + receiver", Status = UpdateStatus.NoFeed, Installed = g305,
                Note = "Only updates through Logitech G HUB",
                VendorPageUrl = "https://support.logi.com/hc/en-us/search?query=G305"
            };
            yield return new UpdateItem
            {
                Vendor = "Bose", Device = "Noise Cancelling Headphones 700", Status = UpdateStatus.NoFeed,
                Note = "Only updates through the Bose app or the Bose Updater website",
                VendorPageUrl = "https://btu.bose.com/"
            };
            yield return new UpdateItem
            {
                Vendor = "Razer", Device = "BlackShark V2 HyperSpeed", Status = UpdateStatus.NoFeed,
                Note = "Only updates through Razer Synapse or Razer's firmware updater",
                VendorPageUrl = "https://www.razer.com/gaming-headsets/razer-blackshark-v2-hyperspeed"
            };
        }

        static UpdateItem Unknown(string vendor, string device, string note, string page)
        {
            return new UpdateItem { Vendor = vendor, Device = device, Status = UpdateStatus.Unknown, Note = note, VendorPageUrl = page };
        }
    }

    // ==================================================================== PnP enumeration (SetupAPI)

    internal sealed class PnpDevice
    {
        public string InstanceId;
        public string[] HardwareIds;
        public string DriverVersion;   // null if no driver / unknown
    }

    internal static class Pnp
    {
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int req);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, int prop, out int regType, byte[] buf, int size, out int req);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out int type, byte[] buf, int size, out int req, int flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

        [StructLayout(LayoutKind.Sequential)] struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)] struct DEVPROPKEY { public Guid fmtid; public int pid; }

        const int DIGCF_PRESENT = 0x2, DIGCF_ALLCLASSES = 0x4, SPDRP_HARDWAREID = 1;

        public static List<PnpDevice> Enumerate()
        {
            var list = new List<PnpDevice>();
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return list;
            try
            {
                var key = new DEVPROPKEY { fmtid = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6"), pid = 3 };   // DEVPKEY_Device_DriverVersion
                var buf = new byte[8192];
                var data = new SP_DEVINFO_DATA(); data.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
                {
                    var d = new PnpDevice();
                    var sb = new StringBuilder(512); int req;
                    if (SetupDiGetDeviceInstanceIdW(set, ref data, sb, sb.Capacity, out req)) d.InstanceId = sb.ToString(); else d.InstanceId = "";
                    int type;
                    if (SetupDiGetDeviceRegistryPropertyW(set, ref data, SPDRP_HARDWAREID, out type, buf, buf.Length, out req))
                        d.HardwareIds = Encoding.Unicode.GetString(buf, 0, Math.Min(req, buf.Length)).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                    else d.HardwareIds = new string[0];
                    if (SetupDiGetDevicePropertyW(set, ref data, ref key, out type, buf, buf.Length, out req, 0) && type == 0x12 /* DEVPROP_TYPE_STRING */)
                        d.DriverVersion = Encoding.Unicode.GetString(buf, 0, Math.Min(req, buf.Length)).TrimEnd('\0');
                    list.Add(d);
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }
    }

    // The JSON reader lives in Json.cs (shared with the device model packs).
}

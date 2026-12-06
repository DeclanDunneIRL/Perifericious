// tests\updates.cs - live harness for Updates.cs. Read-only: checks feeds, never downloads packages.
//   build.ps1 -Test updates -Src DeviceException.cs,Updates.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Perifericious;

static class UpdatesTest
{
    static int fails;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what); if (!ok) fails++; }

    static int Main(string[] args)
    {
        Console.WriteLine("== unit: version compare / id match / iCUE log");
        Check(UpdateChecker.CompareVersions("1168.10.720.2022", "1168.010.0720.2022") == 0, "leading zeros compare equal");
        Check(UpdateChecker.CompareVersions("0.17.319", "0.17.320") == -1, "0.17.319 < 0.17.320");
        Check(UpdateChecker.CompareVersions("23.50.0.6", "23.50") == 1, "23.50.0.6 > 23.50");
        Check(UpdateChecker.CompareVersions("KWCN54WW", "1.0") == null, "non-numeric -> null");
        Check(UpdateChecker.IdMatch(@"HDAUDIO\FUNC_01&VEN_10EC&DEV_0287&SUBSYS_17AA3906&REV_1000", "VEN_10EC&DEV_0287"), "ID inside HDAUDIO id");
        Check(!UpdateChecker.IdMatch(@"PCI\VEN_8086&DEV_51F0A&SUBSYS_1", @"PCI\VEN_8086&DEV_51F0"), "no partial-token match");
        Check(UpdateChecker.IdMatch(@"PCI\VEN_8086&DEV_51F0&SUBSYS_00948086&REV_01", @"PCI\VEN_8086&DEV_51F0"), "prefix match");
        Check(UpdateChecker.CompareBiosLevels("KWCN45WW", new[] { "KWCN54WW" }) == -1, "BIOS 45 < package 54 -> older (update)");
        Check(UpdateChecker.CompareBiosLevels("KWCN56WW", new[] { "KWCN54WW" }) == 1, "BIOS 56 > package 54 -> newer (never an update)");
        Check(UpdateChecker.CompareBiosLevels("KWCN45WW", new[] { "KWCN*" }) == 0, "wildcard level -> can't tell");
        Check(UpdateChecker.CompareBiosLevels("LPCN45WW", new[] { "KWCN54WW" }) == 0, "other BIOS family -> can't tell");
        var log = UpdateChecker.ReadIcueLog();
        Console.WriteLine("  iCUE log: " + string.Join(", ", log.Select(kv => kv.Key + "=" + kv.Value)));

        Console.WriteLine("== unit: checksum verify on a local temp file");
        string tmp = Path.Combine(Path.GetTempPath(), "perifericious-verify-" + Guid.NewGuid().ToString("N") + ".bin");
        var bytes = Encoding.ASCII.GetBytes("Perifericious checksum self-test");
        File.WriteAllBytes(tmp, bytes);
        string s512, s256;
        using (var h = SHA512.Create()) s512 = Convert.ToBase64String(h.ComputeHash(bytes));
        using (var h = SHA256.Create()) s256 = BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "");
        Check(UpdateChecker.VerifyFile(tmp, s512, null), "sha512 ok");
        Check(UpdateChecker.VerifyFile(tmp, "sha512-" + s512, null), "sha512 with 'sha512-' prefix ok");
        Check(UpdateChecker.VerifyFile(tmp, null, s256.ToLowerInvariant()), "sha256 ok (case-insensitive)");
        Check(!UpdateChecker.VerifyFile(tmp, null, null), "no hash -> false");
        string bad = s512.Substring(0, 10) + (s512[10] == 'A' ? "B" : "A") + s512.Substring(11);
        bool threw = false;
        try { UpdateChecker.VerifyOrDelete(tmp, bad, null); } catch (DeviceException ex) { threw = true; Console.WriteLine("  (message: " + ex.Message + ")"); }
        Check(threw && !File.Exists(tmp), "mismatch throws DeviceException and deletes file");
        threw = false;
        try { UpdateChecker.DownloadAsync(new UpdateItem { DownloadUrl = "https://example.invalid/x.zip" }, Path.GetTempPath(), null).Wait(); }
        catch (AggregateException ex) { threw = ex.InnerException is DeviceException; }
        Check(threw, "DownloadAsync refuses an item without checksum (no network)");

        Console.WriteLine("== live: CheckAsync (no overrides)");
        var sw = Stopwatch.StartNew();
        var progress = new SyncProgress();
        var rows = UpdateChecker.CheckAsync(null, progress).Result;
        sw.Stop();
        Print(rows);
        Console.WriteLine("  time: " + sw.ElapsedMilliseconds + " ms");
        Check(sw.ElapsedMilliseconds < 5000, "under 5 s");
        Check(rows.Any(r => r.Vendor == "Corsair" && r.Device == "VOID WIRELESS V2" && r.Installed != null), "Corsair headset row has an installed version");
        Check(rows.Any(r => r.Vendor == "Corsair" && r.Device == "VOID WIRELESS V2 RECEIVER" && r.Installed != null), "Corsair receiver row has an installed version");
        Check(rows.Count(r => r.Status == UpdateStatus.NoFeed) == 3, "3 NoFeed rows");
        Check(rows.All(r => !string.IsNullOrEmpty(r.VendorPageUrl)), "every row has a vendor page");
        Check(rows.Where(r => r.DownloadUrl != null).All(r => r.Sha512Base64 != null || r.Sha256Hex != null), "every download link carries a checksum");

        Console.WriteLine("== live: CheckAsync with overrides (simulated live device read)");
        var ov = new Dictionary<string, string> { { "corsair:10761", "0.17.300" } };
        var rows2 = UpdateChecker.CheckAsync(ov, null).Result;
        var hs = rows2.FirstOrDefault(r => r.Device == "VOID WIRELESS V2");
        Check(hs != null && hs.Installed == "0.17.300" && hs.Status == UpdateStatus.UpdateAvailable && hs.Note == null, "override wins and older -> UpdateAvailable");

        Console.WriteLine(fails == 0 ? "ALL PASS" : fails + " FAILURE(S)");
        return fails == 0 ? 0 : 1;
    }

    static void Print(List<UpdateItem> rows)
    {
        Console.WriteLine(string.Format("  {0,-8} {1,-52} {2,-20} {3,-20} {4,-15} {5}", "Vendor", "Device", "Installed", "Latest", "Status", "Released"));
        foreach (var r in rows)
            Console.WriteLine(string.Format("  {0,-8} {1,-52} {2,-20} {3,-20} {4,-15} {5}", r.Vendor, Cut(r.Device, 52), Cut(r.Installed ?? "-", 20), Cut(r.Latest ?? "-", 20), r.Status,
                r.ReleaseDate.HasValue ? r.ReleaseDate.Value.ToString("yyyy-MM-dd") : ""));
        foreach (var r in rows.Where(r => r.Note != null)) Console.WriteLine("    " + r.Device + ": " + r.Note);
        foreach (var r in rows.Where(r => r.DownloadUrl != null)) Console.WriteLine("    dl " + r.Device + ": " + r.DownloadUrl + (r.Sha512Base64 != null ? " [sha512]" : " [sha256]"));
    }

    static string Cut(string s, int n) { return s.Length <= n ? s : s.Substring(0, n - 1) + "~"; }

    sealed class SyncProgress : IProgress<string>
    {
        readonly Stopwatch sw = Stopwatch.StartNew();
        public void Report(string v) { lock (this) Console.WriteLine("  [" + sw.ElapsedMilliseconds + " ms] " + v); }
    }
}

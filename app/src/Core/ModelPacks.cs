// Core\ModelPacks.cs - device models as data (C# 5). A model pack is a JSON file naming its driver family and that family's
// parameters. Sources, in load order:
//   1. built-in:  <project>\devices\<family>\*.json, embedded into the exe by build.ps1 (resource name "devices/<family>/<file>")
//   2. local:     a 'devices' folder next to the exe, then %APPDATA%\Perifericious\devices, then the 0.1/0.2 folder
//                 %APPDATA%\OpenPeriph\devices, only until AppPaths.MigrateSettings has copied it (any depth, *.json; an old
//                 file that also exists under the new folder is skipped, so a model never shows twice)
// Local packs are ALWAYS Untested ("from local device file"): verified_on_hardware is ignored for them.
// A file is either one model object, or an object with a "models" array whose entries inherit every other top-level key.
// A bad file or model is skipped and recorded in Problems ("1 device file ignored: <reason>") - never an exception.
// Packs only carry the parameters a driver already understands; drivers reject unknown keys (no new raw byte sequences).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Perifericious
{
    /// <summary>A model pack entry is invalid (message = the user-facing reason).</summary>
    public sealed class PackException : Exception { public PackException(string m) : base(m) { } }

    /// <summary>A skipped pack file or model.</summary>
    public sealed class PackProblem
    {
        public string File;      // display path
        public string Model;     // model name, or null for the whole file
        public string Reason;
        public override string ToString() { return File + (Model != null ? " (" + Model + ")" : "") + ": " + Reason; }
    }

    /// <summary>One model from a pack (file-level keys merged in).</summary>
    public sealed class PackEntry
    {
        /// <summary>Keys every family accepts.</summary>
        public static readonly string[] CommonKeys =
            { "driver", "vendor", "name", "kind", "vid", "verified_on_hardware", "source", "capabilities", "notes", "comment", "$comment", "$schema" };

        public string File;            // "devices/corsair-bragi/void-wireless-v2.json" or a full local path
        public bool BuiltIn;
        public string Driver;
        public int Index = -1;         // position in "models", -1 for a single-model file
        public Dictionary<string, object> Data;

        public string Name { get { return Json.Str(Json.Get(Data, "name")); } }
        public bool Has(string key) { return Data.ContainsKey(key) && Data[key] != null; }

        public override string ToString() { return File + (Index >= 0 ? "#" + Index : "") + " " + (Name ?? "(no name)"); }

        /// <summary>Rejects the entry when it has a key outside CommonKeys + the family's keys (typos, unsupported parameters).</summary>
        public void AllowOnly(params string[] familyKeys)
        {
            foreach (var k in Data.Keys)
                if (!CommonKeys.Contains(k) && !familyKeys.Contains(k))
                    throw new PackException("unknown key \"" + k + "\" (this driver understands: " + string.Join(", ", familyKeys) + ")");
        }

        public string Str(string key, bool required)
        {
            var v = Json.Get(Data, key);
            if (v == null) { if (required) throw new PackException("missing \"" + key + "\""); return null; }
            if (!(v is string)) throw new PackException("\"" + key + "\" must be text");
            return (string)v;
        }

        public int Int(string key, int def)
        {
            var v = Json.Get(Data, key);
            if (v == null) return def;
            try { return Json.Int(v); } catch (FormatException ex) { throw new PackException("\"" + key + "\": " + ex.Message); }
        }

        public int IntRequired(string key)
        {
            if (!Has(key)) throw new PackException("missing \"" + key + "\"");
            return Int(key, 0);
        }

        /// <summary>Array of numbers / "0x.." strings; null when absent or JSON null.</summary>
        public int[] Ints(string key) { return IntsOf(Json.Get(Data, key), key); }

        public static int[] IntsOf(object v, string key)
        {
            if (v == null) return null;
            var l = v as List<object>;
            if (l == null) throw new PackException("\"" + key + "\" must be a list");
            var r = new int[l.Count];
            for (int i = 0; i < l.Count; i++)
            {
                try { r[i] = Json.Int(l[i]); } catch (FormatException ex) { throw new PackException("\"" + key + "\"[" + i + "]: " + ex.Message); }
            }
            return r;
        }

        public bool Bool(string key, bool def)
        {
            var v = Json.Get(Data, key);
            if (v == null) return def;
            if (!(v is bool)) throw new PackException("\"" + key + "\" must be true or false");
            return (bool)v;
        }

        public Dictionary<string, object> Obj(string key)
        {
            var v = Json.Get(Data, key);
            if (v == null) return null;
            var o = v as Dictionary<string, object>;
            if (o == null) throw new PackException("\"" + key + "\" must be an object");
            return o;
        }

        public List<object> List(string key)
        {
            var v = Json.Get(Data, key);
            if (v == null) return null;
            var o = v as List<object>;
            if (o == null) throw new PackException("\"" + key + "\" must be a list");
            return o;
        }

        /// <summary>The catalog entry with the common fields filled (Pids left empty for the family to fill).</summary>
        public SupportedModel NewModel(DeviceKind defaultKind, string module)
        {
            var m = new SupportedModel();
            m.Name = Str("name", true).Trim();
            if (m.Name.Length == 0 || m.Name.Length > 120) throw new PackException("\"name\" must be 1-120 characters");
            m.Vendor = Str("vendor", true).Trim();
            string kind = Str("kind", false);
            m.Kind = defaultKind;
            if (kind != null)
            {
                switch (kind.ToLowerInvariant())
                {
                    case "headset": m.Kind = DeviceKind.Headset; break;
                    case "keyboard": m.Kind = DeviceKind.Keyboard; break;
                    case "mouse": m.Kind = DeviceKind.Mouse; break;
                    case "other": m.Kind = DeviceKind.Other; break;
                    default: throw new PackException("\"kind\" must be headset, keyboard, mouse or other");
                }
            }
            m.Vid = Int("vid", 0);
            m.Pids = new int[0];
            m.Module = module;
            m.Driver = Driver;
            m.Source = Str("source", false) ?? (BuiltIn ? "" : "local device file");
            m.Notes = Str("notes", false);
            m.Capabilities = Str("capabilities", false);
            m.PackFile = File;
            m.FromLocalFile = !BuiltIn;
            m.VerifiedOnHardware = BuiltIn && Bool("verified_on_hardware", false);   // local files can never claim Verified
            if (!BuiltIn) Bool("verified_on_hardware", false);                       // still type-checked
            return m;
        }
    }

    public static class ModelPacks
    {
        const string ResourcePrefix = "devices/";
        const int MaxFileBytes = 1 << 20;

        static readonly object sync = new object();
        static List<PackEntry> entries;
        static readonly List<PackProblem> problems = new List<PackProblem>();
        static readonly HashSet<string> rejected = new HashSet<string>();

        /// <summary>Extra folders to scan (tests). Set before the first use.</summary>
        public static readonly List<string> ExtraFolders = new List<string>();

        /// <summary>Folders scanned for local packs, in order (whether they exist or not).</summary>
        public static string[] LocalFolders
        {
            get
            {
                var l = new List<string>();
                try { l.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "devices")); } catch { }
                try { l.Add(AppPaths.DevicesDir); } catch { }
                try { if (AppPaths.ReadsOldDevices()) l.Add(AppPaths.OldDevicesDir); } catch { }   // 0.2 folder: only until it was copied
                l.AddRange(ExtraFolders);
                return l.ToArray();
            }
        }

        /// <summary>Every valid-looking entry (file parsed, driver named). Per-family validation happens in the driver.</summary>
        public static IList<PackEntry> All { get { lock (sync) { if (entries == null) entries = LoadAll(); return entries.AsReadOnly(); } } }

        /// <summary>Entries for one driver family (built-in first), excluding entries already rejected.</summary>
        public static List<PackEntry> For(string driver)
        {
            var all = All;
            lock (sync) return all.Where(e => e.Driver == driver && !rejected.Contains(Id(e))).ToList();
        }

        /// <summary>Skipped files and models with the reason, for the Supported devices view.</summary>
        public static IList<PackProblem> Problems { get { var _ = All; lock (sync) return problems.ToList(); } }

        /// <summary>"1 device file ignored: reason" / "3 device files ignored" summary, or null.</summary>
        public static string ProblemSummary
        {
            get
            {
                var p = Problems;
                if (p.Count == 0) return null;
                return p.Count == 1 ? "1 device file ignored: " + p[0] : p.Count + " device files ignored (first: " + p[0] + ")";
            }
        }

        static string Id(PackEntry e) { return e.File + "#" + e.Index; }

        /// <summary>Marks an entry invalid (it disappears from For()) and records why.</summary>
        public static void Reject(PackEntry e, string reason)
        {
            lock (sync)
            {
                if (!rejected.Add(Id(e))) return;
                problems.Add(new PackProblem { File = e.File, Model = e.Name, Reason = reason });
            }
        }

        /// <summary>Parses every entry of a family with the family's parser; invalid entries are rejected and skipped.
        /// Also rejects a local entry whose name duplicates an earlier model of the same family.</summary>
        public static List<T> Parse<T>(string driver, Func<PackEntry, T> parse) where T : class
        {
            var res = new List<T>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in For(driver))
            {
                try
                {
                    string n = e.Name;
                    if (n != null && !names.Add(n.Trim()) && !e.BuiltIn) throw new PackException("duplicates the model \"" + n + "\" that is already defined");
                    var t = parse(e);
                    if (t != null) res.Add(t);
                }
                catch (PackException ex) { Reject(e, ex.Message); }
                catch (FormatException ex) { Reject(e, ex.Message); }
                catch (ArgumentException ex) { Reject(e, ex.Message); }
                catch (InvalidCastException ex) { Reject(e, "wrong value type (" + ex.Message + ")"); }
            }
            return res;
        }

        /// <summary>Rejects every entry whose driver is not in the list (called once the drivers are known).</summary>
        public static void RejectUnknownDrivers(ICollection<string> driverIds) { RejectUnknownDrivers(driverIds, driverIds); }

        /// <summary>Optional pack key "eq_device" (headset drivers): the Windows playback device name Equalizer APO matches.
        /// It is written into an Equalizer APO config line, so only printable ASCII without ; or # is accepted. null = absent.</summary>
        public static string EqDeviceName(PackEntry e)
        {
            string s = e.Str("eq_device", false);
            if (s == null) return null;
            s = s.Trim();
            if (s.Length == 0 || s.Length > 80) throw new PackException("\"eq_device\" must be 1-80 characters (the Windows playback device name)");
            foreach (char ch in s)
                if (ch < 0x20 || ch > 0x7E || ch == ';' || ch == '#') throw new PackException("\"eq_device\" may only contain printable ASCII without ; or #");
            return s;
        }

        /// <summary>packDriverIds: drivers that read model packs (IUsesModelPacks); allDriverIds: every loaded driver. A pack for a
        /// driver that exists but takes no packs (demo, bluetooth) is rejected with that reason instead of being dropped silently.</summary>
        public static void RejectUnknownDrivers(ICollection<string> packDriverIds, ICollection<string> allDriverIds)
        {
            foreach (var e in All)
                if (!packDriverIds.Contains(e.Driver))
                    Reject(e, allDriverIds != null && allDriverIds.Contains(e.Driver)
                        ? "the \"" + e.Driver + "\" driver does not take model packs"
                        : "unknown driver \"" + e.Driver + "\" (drivers with model packs: " + string.Join(", ", packDriverIds.OrderBy(x => x)) + ")");
        }

        /// <summary>Drops the cache (tests); the next access reloads every source.</summary>
        public static void Reload()
        {
            lock (sync) { entries = null; problems.Clear(); rejected.Clear(); }
        }

        // ------------------------------------------------------------------ loading

        static List<PackEntry> LoadAll()
        {
            var list = new List<PackEntry>();
            var asm = Assembly.GetExecutingAssembly();
            foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
            {
                try
                {
                    using (var s = asm.GetManifestResourceStream(res))
                    using (var r = new StreamReader(s, Encoding.UTF8))
                        AddFile(list, res, true, r.ReadToEnd());
                }
                catch (Exception ex) { problems.Add(new PackProblem { File = res, Reason = "cannot read: " + ex.Message }); }
            }
            foreach (var dir in LocalFolders)
            {
                string[] files;
                try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories) : new string[0]; }
                catch (Exception ex) { problems.Add(new PackProblem { File = dir, Reason = "cannot list: " + ex.Message }); continue; }
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                string shadow = null;   // the 0.2 folder: skip files the new folder also has (copied there at start-up)
                try { if (string.Equals(Path.GetFullPath(dir), Path.GetFullPath(AppPaths.OldDevicesDir), StringComparison.OrdinalIgnoreCase)) shadow = AppPaths.DevicesDir; } catch { }
                foreach (var f in files)
                {
                    try
                    {
                        if (shadow != null && File.Exists(Path.Combine(shadow, f.Substring(dir.TrimEnd('\\').Length + 1)))) continue;
                        var len = new FileInfo(f).Length;
                        if (len > MaxFileBytes) { problems.Add(new PackProblem { File = f, Reason = "file is larger than 1 MB" }); continue; }
                        AddFile(list, f, false, File.ReadAllText(f, Encoding.UTF8));
                    }
                    catch (Exception ex) { problems.Add(new PackProblem { File = f, Reason = "cannot read: " + ex.Message }); }
                }
            }
            return list;
        }

        static void AddFile(List<PackEntry> list, string file, bool builtIn, string text)
        {
            object root;
            try { root = Json.Parse(text); }
            catch (FormatException ex) { problems.Add(new PackProblem { File = file, Reason = "not valid JSON (" + ex.Message + ")" }); return; }
            var top = root as Dictionary<string, object>;
            if (top == null) { problems.Add(new PackProblem { File = file, Reason = "the file must hold one JSON object" }); return; }
            var models = Json.Get(top, "models");
            if (top.ContainsKey("models") && !(models is List<object>)) { problems.Add(new PackProblem { File = file, Reason = "\"models\" must be a list" }); return; }
            var rows = models == null ? new List<object> { null } : (List<object>)models;
            if (rows.Count == 0) { problems.Add(new PackProblem { File = file, Reason = "\"models\" is empty" }); return; }
            for (int i = 0; i < rows.Count; i++)
            {
                var data = new Dictionary<string, object>();
                foreach (var kv in top) if (kv.Key != "models") data[kv.Key] = kv.Value;
                if (rows[i] != null)
                {
                    var row = rows[i] as Dictionary<string, object>;
                    if (row == null) { problems.Add(new PackProblem { File = file, Reason = "models[" + i + "] is not an object" }); continue; }
                    foreach (var kv in row) data[kv.Key] = kv.Value;
                }
                var e = new PackEntry { File = file, BuiltIn = builtIn, Index = models == null ? -1 : i, Data = data };
                var drv = Json.Get(data, "driver") as string;
                if (string.IsNullOrEmpty(drv)) { problems.Add(new PackProblem { File = file, Model = e.Name, Reason = "no \"driver\" field (which protocol family is this?)" }); continue; }
                e.Driver = drv.Trim().ToLowerInvariant();
                list.Add(e);
            }
        }
    }
}

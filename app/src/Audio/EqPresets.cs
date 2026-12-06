// EqPresets.cs - EQ presets: built-in set, iCUE import, and user presets (%APPDATA%\Perifericious\eq\*.json: create, rename,
// delete, export, import). Pure file I/O, no registry, no device access. Format and rules: docs\Eq.md.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace Perifericious
{
    public sealed class EqPreset
    {
        public string Name;
        public double[] Gains;     // 10 values in dB, bands = EqualizerApo.Bands
        public string Source;      // "Built-in", "iCUE" or "User"
        public List<EqBand> Bands = new List<EqBand>();   // optional parametric bands
        public EqPreset(string name, double[] gains, string source) { Name = name; Gains = gains; Source = source; }
        public EqPreset Clone()
        {
            var p = new EqPreset(Name, (double[])Gains.Clone(), Source);
            p.Bands = Bands == null ? new List<EqBand>() : Bands.Select(b => b.Clone()).ToList();
            return p;
        }
        public override string ToString() { return Name; }
    }

    /// <summary>A user preset file that was skipped, and why (shown in the UI / logs; never throws).</summary>
    public sealed class EqPresetProblem
    {
        public string File, Reason;
        public EqPresetProblem(string file, string reason) { File = file; Reason = reason; }
        public override string ToString() { return Path.GetFileName(File) + ": " + Reason; }
    }

    public static class EqPresets
    {
        public const string SourceBuiltIn = "Built-in", SourceIcue = "iCUE", SourceUser = "User";
        public const int MaxNameLength = 60;
        public const int FormatVersion = 1;
        public const string FormatKey = "perifericious_eq_preset";
        /// <summary>The same key as written by 0.1/0.2 (the app was called OpenPeriph). Read only.</summary>
        public const string OldFormatKey = "openperiph_eq_preset";
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        //                                                    32   64  125  250  500   1k   2k   4k   8k  16k
        static readonly EqPreset[] builtIn = {
            new EqPreset("Flat",                new double[] {  0,   0,   0,   0,   0,   0,   0,   0,   0,   0 }, SourceBuiltIn),
            new EqPreset("Bass Boost",          new double[] {  6, 5.5, 4.5, 2.5, 0.5,   0,   0,   0,   0,   0 }, SourceBuiltIn),
            new EqPreset("Bass Reduce",         new double[] { -6,  -5,  -4,  -2,-0.5,   0,   0,   0,   0,   0 }, SourceBuiltIn),
            new EqPreset("Vocal / Clear Chat",  new double[] { -4,  -3,  -2,  -1,   0,   2, 3.5,   4,   2,   0 }, SourceBuiltIn),
            new EqPreset("FPS Footsteps",       new double[] { -4,-3.5,-2.5,  -1,   0, 1.5, 3.5,   5,   3,   0 }, SourceBuiltIn),
            new EqPreset("Treble Boost",        new double[] {  0,   0,   0,   0,   0, 0.5,   2,   4, 5.5,   6 }, SourceBuiltIn),
            new EqPreset("Loudness",            new double[] {  6,   5,   3,   1,   0,-0.5,   0, 1.5,   3,   4 }, SourceBuiltIn),
            new EqPreset("Podcast",             new double[] { -6,  -4,  -1, 0.5,   1, 1.5, 2.5,   2,   0,-1.5 }, SourceBuiltIn),
        };

        /// <summary>The built-in presets (fresh copies, safe to change).</summary>
        public static List<EqPreset> BuiltIn { get { return builtIn.Select(p => p.Clone()).ToList(); } }

        /// <summary>%APPDATA%\Perifericious\eq</summary>
        public static string UserDir
        {
            get { return AppPaths.EqPresetDir; }
        }

        /// <summary>Everything for a preset picker: built-ins, then iCUE imports, then user presets (no duplicate names;
        /// the first wins). problems receives the user preset files that were skipped.</summary>
        public static List<EqPreset> LoadAll(List<EqPresetProblem> problems) { return LoadAll(UserDir, IcuePresets.Dir, problems); }

        internal static List<EqPreset> LoadAll(string userDir, string icueDir, List<EqPresetProblem> problems)
        {
            var list = new List<EqPreset>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in BuiltIn.Concat(IcuePresets.LoadIcueOnly(icueDir)).Concat(LoadUser(userDir, problems)))
                if (seen.Add(p.Name)) list.Add(p);
            return list;
        }

        // ================================================================= user presets

        public static List<EqPreset> LoadUser(List<EqPresetProblem> problems) { return LoadUser(UserDir, problems); }

        /// <summary>User presets sorted by name. Malformed files are skipped and reported in problems (may be null).</summary>
        internal static List<EqPreset> LoadUser(string dir, List<EqPresetProblem> problems)
        {
            var list = new List<EqPreset>();
            if (!Directory.Exists(dir)) return list;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] files;
            try { files = Directory.GetFiles(dir, "*.json"); } catch (Exception e) { Report(problems, dir, "cannot list the folder: " + e.Message); return list; }
            foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var p = FromJson(File.ReadAllText(f, Encoding.UTF8));
                    if (!seen.Add(p.Name)) { Report(problems, f, "another file already has the name \"" + p.Name + "\""); continue; }
                    list.Add(p);
                }
                catch (FormatException e) { Report(problems, f, e.Message); }
                catch (Exception e) { Report(problems, f, "cannot read: " + e.Message); }
            }
            return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static void Report(List<EqPresetProblem> problems, string file, string reason) { if (problems != null) problems.Add(new EqPresetProblem(file, reason)); }

        /// <summary>Saves a user preset. overwrite=false: a user preset with the same name is an error. A built-in name is
        /// always an error. Returns the saved copy (Source = "User").</summary>
        public static EqPreset SaveUser(EqPreset preset, bool overwrite) { return SaveUser(UserDir, preset, overwrite); }

        internal static EqPreset SaveUser(string dir, EqPreset preset, bool overwrite)
        {
            var p = Validate(preset);
            if (builtIn.Any(b => b.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
                throw new DeviceException("\"" + p.Name + "\" is a built-in preset name. Pick another name.");
            var existing = FindFile(dir, p.Name);
            if (existing != null && !overwrite) throw new DeviceException("A preset called \"" + p.Name + "\" already exists.");
            try
            {
                Directory.CreateDirectory(dir);
                var path = existing ?? FreePath(dir, p.Name);
                WriteAtomic(path, ToJson(p));
            }
            catch (UnauthorizedAccessException) { throw new DeviceException("No permission to write " + dir + "."); }
            catch (IOException e) { throw new DeviceException("Could not save the preset: " + e.Message); }
            return p;
        }

        public static EqPreset RenameUser(string oldName, string newName) { return RenameUser(UserDir, oldName, newName); }

        internal static EqPreset RenameUser(string dir, string oldName, string newName)
        {
            var path = FindFile(dir, oldName);
            if (path == null) throw new DeviceException("No user preset called \"" + oldName + "\".");
            var p = FromJson(File.ReadAllText(path, Encoding.UTF8));
            p.Name = (newName ?? "").Trim();
            p = Validate(p);
            if (builtIn.Any(b => b.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)))
                throw new DeviceException("\"" + p.Name + "\" is a built-in preset name. Pick another name.");
            var clash = FindFile(dir, p.Name);
            if (clash != null && !string.Equals(clash, path, StringComparison.OrdinalIgnoreCase))
                throw new DeviceException("A preset called \"" + p.Name + "\" already exists.");
            try
            {
                var dst = FreePath(dir, p.Name, path);
                WriteAtomic(dst, ToJson(p));
                if (!string.Equals(dst, path, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
            }
            catch (UnauthorizedAccessException) { throw new DeviceException("No permission to write " + dir + "."); }
            catch (IOException e) { throw new DeviceException("Could not rename the preset: " + e.Message); }
            return p;
        }

        /// <summary>Deletes a user preset file (to the folder only; there is no recycle bin for app data). False if not found.</summary>
        public static bool DeleteUser(string name) { return DeleteUser(UserDir, name); }

        internal static bool DeleteUser(string dir, string name)
        {
            var path = FindFile(dir, name);
            if (path == null) return false;
            try { File.Delete(path); }
            catch (UnauthorizedAccessException) { throw new DeviceException("No permission to change " + dir + "."); }
            catch (IOException e) { throw new DeviceException("Could not delete the preset: " + e.Message); }
            return true;
        }

        /// <summary>Writes any preset (built-in, iCUE or user) as an Perifericious preset JSON file.</summary>
        public static void Export(EqPreset preset, string path)
        {
            var p = Validate(preset);
            try { File.WriteAllText(path, ToJson(p), new UTF8Encoding(false)); }
            catch (UnauthorizedAccessException) { throw new DeviceException("No permission to write " + path + "."); }
            catch (IOException e) { throw new DeviceException("Could not export the preset: " + e.Message); }
        }

        /// <summary>Reads a preset JSON file and saves it as a user preset. A taken name gets " (2)", " (3)", ...
        /// Throws DeviceException with the reason when the file is not a valid preset.</summary>
        public static EqPreset Import(string path) { return Import(UserDir, path); }

        internal static EqPreset Import(string dir, string path)
        {
            EqPreset p;
            try { p = FromJson(File.ReadAllText(path, Encoding.UTF8)); }
            catch (FormatException e) { throw new DeviceException("Not an EQ preset (" + Path.GetFileName(path) + "): " + e.Message); }
            catch (IOException e) { throw new DeviceException("Could not read " + Path.GetFileName(path) + ": " + e.Message); }
            catch (UnauthorizedAccessException) { throw new DeviceException("No permission to read " + path + "."); }
            string baseName = p.Name, name = baseName;
            for (int n = 2; builtIn.Any(b => b.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) || FindFile(dir, name) != null; n++)
            {
                var suffix = " (" + n + ")";
                name = (baseName.Length + suffix.Length > MaxNameLength ? baseName.Substring(0, MaxNameLength - suffix.Length).TrimEnd() : baseName) + suffix;
            }
            p.Name = name;
            return SaveUser(dir, p, false);
        }

        static string FindFile(string dir, string name)
        {
            if (string.IsNullOrEmpty(name) || !Directory.Exists(dir)) return null;
            foreach (var f in Directory.GetFiles(dir, "*.json"))
            {
                try { if (FromJson(File.ReadAllText(f, Encoding.UTF8)).Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)) return f; }
                catch { }
            }
            return null;
        }

        /// <summary>File name for a preset: slug of the name + .json, made unique (-2, -3, ...). keep = a path that may be reused.</summary>
        static string FreePath(string dir, string name, string keep = null)
        {
            var sb = new StringBuilder();
            foreach (char ch in name.ToLowerInvariant()) sb.Append((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') ? ch : '-');
            var slug = string.Join("-", sb.ToString().Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries));
            if (slug.Length > 40) slug = slug.Substring(0, 40).TrimEnd('-');
            if (slug.Length == 0) slug = "preset";
            for (int n = 1; ; n++)
            {
                var p = Path.Combine(dir, slug + (n == 1 ? "" : "-" + n) + ".json");
                if (!File.Exists(p) || string.Equals(p, keep, StringComparison.OrdinalIgnoreCase)) return p;
            }
        }

        static void WriteAtomic(string dst, string text)
        {
            var tmp = dst + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(dst)) File.Replace(tmp, dst, null); else File.Move(tmp, dst);
        }

        // ================================================================= validation + JSON

        /// <summary>Checked copy: name 1..60 printable characters; 10 gains -12..+12; up to 10 bands within limits.
        /// Throws DeviceException with a short reason.</summary>
        public static EqPreset Validate(EqPreset preset)
        {
            if (preset == null) throw new DeviceException("No preset.");
            var name = (preset.Name ?? "").Trim();
            if (name.Length == 0) throw new DeviceException("The preset needs a name.");
            if (name.Length > MaxNameLength) throw new DeviceException("The preset name is longer than " + MaxNameLength + " characters.");
            if (name.Any(ch => ch < 0x20 || ch == 0x7F)) throw new DeviceException("The preset name has control characters.");
            if (preset.Gains == null || preset.Gains.Length != EqualizerApo.Bands.Length) throw new DeviceException("A preset needs exactly 10 band gains.");
            foreach (var g in preset.Gains)
                if (double.IsNaN(g) || double.IsInfinity(g) || g < EqualizerApo.MinGainDb || g > EqualizerApo.MaxGainDb) throw new DeviceException("Band gains must be between -12 and +12 dB.");
            var bands = preset.Bands ?? new List<EqBand>();
            if (bands.Count > EqualizerApo.MaxParametric) throw new DeviceException("At most " + EqualizerApo.MaxParametric + " parametric bands.");
            foreach (var b in bands)
            {
                if (b == null) throw new DeviceException("Empty parametric band.");
                if (!(b.FreqHz >= EqualizerApo.MinFreqHz && b.FreqHz <= EqualizerApo.MaxFreqHz)) throw new DeviceException("Parametric frequency must be 20..20000 Hz.");
                if (!(b.GainDb >= EqualizerApo.MinGainDb && b.GainDb <= EqualizerApo.MaxGainDb)) throw new DeviceException("Parametric gain must be between -12 and +12 dB.");
                if (!(b.Q >= EqualizerApo.MinQ && b.Q <= EqualizerApo.MaxQ)) throw new DeviceException("Parametric Q must be 0.1..10.");
            }
            var p = new EqPreset(name, (double[])preset.Gains.Clone(), preset.Source == SourceBuiltIn || preset.Source == SourceIcue ? preset.Source : SourceUser);
            p.Bands = bands.Select(b => b.Clone()).ToList();
            return p;
        }

        /// <summary>{"perifericious_eq_preset":1,"name":..,"bands_hz":[32..16000],"gains_db":[10],"parametric":[{"type":"PK","freq_hz":..,"gain_db":..,"q":..}]}</summary>
        public static string ToJson(EqPreset preset)
        {
            var p = Validate(preset);
            var t = new StringBuilder();
            t.Append("{\r\n  \"").Append(FormatKey).Append("\": ").Append(FormatVersion).Append(",\r\n");
            t.Append("  \"name\": ").Append(Q(p.Name)).Append(",\r\n");
            t.Append("  \"bands_hz\": [").Append(string.Join(", ", EqualizerApo.Bands.Select(b => b.ToString(Inv)))).Append("],\r\n");
            t.Append("  \"gains_db\": [").Append(string.Join(", ", p.Gains.Select(N))).Append("],\r\n");
            t.Append("  \"parametric\": [");
            for (int i = 0; i < p.Bands.Count; i++)
            {
                var b = p.Bands[i];
                t.Append(i == 0 ? "\r\n" : ",\r\n").Append("    { \"type\": \"").Append(EqBand.Code(b.Type)).Append("\", \"freq_hz\": ").Append(N(b.FreqHz))
                 .Append(", \"gain_db\": ").Append(N(b.GainDb)).Append(", \"q\": ").Append(N(b.Q)).Append(" }");
            }
            t.Append(p.Bands.Count > 0 ? "\r\n  ]\r\n}\r\n" : "]\r\n}\r\n");
            return t.ToString();
        }

        static string N(double v) { v = Math.Round(v, 3); if (v == 0) v = 0; return v.ToString("0.###", Inv); }

        static string Q(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                else if (ch < 0x20 || ch > 0x7E) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        /// <summary>Parses a preset file. Throws FormatException with a short reason.</summary>
        public static EqPreset FromJson(string text)
        {
            object root;
            try { root = Json.Parse(text); } catch (FormatException e) { throw new FormatException("not valid JSON (" + e.Message + ")"); }
            var o = root as Dictionary<string, object>;
            if (o == null) throw new FormatException("not a JSON object");
            // 0.1/0.2 (OpenPeriph) wrote "openperiph_eq_preset": still read; a save writes the new key.
            var ver = Json.Get(o, FormatKey) ?? Json.Get(o, OldFormatKey);
            if (!(ver is double)) throw new FormatException("missing \"" + FormatKey + "\": 1");
            if ((double)ver != FormatVersion) throw new FormatException("unsupported preset version " + Json.Str(ver));
            var name = Json.Get(o, "name") as string;
            if (name == null) throw new FormatException("missing \"name\"");
            var hz = Json.Get(o, "bands_hz") as List<object>;
            if (hz != null && (hz.Count != EqualizerApo.Bands.Length || hz.Where((x, i) => !(x is double) || (double)x != EqualizerApo.Bands[i]).Any()))
                throw new FormatException("\"bands_hz\" must be 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000");
            var gl = Json.Get(o, "gains_db") as List<object>;
            if (gl == null || gl.Count != EqualizerApo.Bands.Length || gl.Any(x => !(x is double))) throw new FormatException("\"gains_db\" must be 10 numbers");
            var p = new EqPreset(name.Trim(), gl.Select(x => (double)x).ToArray(), SourceUser);
            var par = Json.Get(o, "parametric");
            if (par != null)
            {
                var pl = par as List<object>;
                if (pl == null) throw new FormatException("\"parametric\" must be a list");
                foreach (var item in pl)
                {
                    var b = item as Dictionary<string, object>;
                    if (b == null) throw new FormatException("each parametric band must be an object");
                    EqFilterType t;
                    if (!EqBand.TryParseCode(Json.Get(b, "type") as string, out t)) throw new FormatException("parametric \"type\" must be PK, LSC or HSC");
                    object f = Json.Get(b, "freq_hz"), g = Json.Get(b, "gain_db"), q = Json.Get(b, "q");
                    if (!(f is double) || !(g is double) || !(q is double)) throw new FormatException("parametric bands need numbers \"freq_hz\", \"gain_db\" and \"q\"");
                    p.Bands.Add(new EqBand(t, (double)f, (double)g, (double)q));
                }
            }
            try { return Validate(p); }
            catch (DeviceException e) { throw new FormatException(e.Message.TrimEnd('.')); }
        }
    }

    /// <summary>iCUE's EQ preset library (%APPDATA%\Corsair\CUE5\eq_presets\*.cuelibrary), read-only.</summary>
    public static class IcuePresets
    {
        // 'limited' is the library iCUE enables for this headset; the others fill in names it lacks.
        static readonly string[] Libraries = { "limitedequalizerpresets", "unlimitedv3equalizerpresets", "unlimitedv2equalizerpresets", "unlimitedequalizerpresets" };

        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Corsair\CUE5\eq_presets"); }
        }

        /// <summary>The built-in presets (kept here for older callers; same as EqPresets.BuiltIn).</summary>
        public static EqPreset[] BuiltIn { get { return EqPresets.BuiltIn.ToArray(); } }

        /// <summary>iCUE presets (limited library first, then others, no duplicate names); the built-ins if none are found.</summary>
        public static List<EqPreset> Load() { return Load(Dir); }

        internal static List<EqPreset> Load(string dir)
        {
            var list = LoadIcueOnly(dir);
            if (list.Count == 0) list.AddRange(EqPresets.BuiltIn);
            return list;
        }

        /// <summary>Only the iCUE presets (empty when iCUE is not installed or its files are damaged).</summary>
        internal static List<EqPreset> LoadIcueOnly(string dir)
        {
            var list = new List<EqPreset>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var lib in Libraries)
            {
                var f = Path.Combine(dir, lib + ".cuelibrary");
                if (!File.Exists(f)) continue;
                try
                {
                    var x = new XmlDocument();
                    x.Load(f);
                    var presets = x.SelectSingleNode("/cereal/value0/presets");
                    if (presets == null) continue;
                    foreach (XmlNode p in presets.ChildNodes)
                    {
                        var nameNode = p.SelectSingleNode("name");
                        var stages = p.SelectSingleNode("stages");
                        if (nameNode == null || stages == null) continue;
                        var name = nameNode.InnerText.Trim();
                        if (name.Length == 0 || seen.Contains(name)) continue;
                        var gains = new List<double>();
                        foreach (XmlNode s in stages.ChildNodes)
                        {
                            if (s.NodeType != XmlNodeType.Element) continue;
                            double v;
                            if (double.TryParse(s.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) gains.Add(v);
                        }
                        if (gains.Count != 10) continue;
                        seen.Add(name);
                        list.Add(new EqPreset(name, gains.Select(g => Math.Max(EqualizerApo.MinGainDb, Math.Min(EqualizerApo.MaxGainDb, g))).ToArray(), EqPresets.SourceIcue));
                    }
                }
                catch { }   // a damaged library file must not break the app
            }
            return list;
        }
    }
}

// Core\AppPaths.cs - where Perifericious keeps its files, and the one-time copy from the 0.1/0.2 name (C# 5).
// The app was called OpenPeriph before 0.3. Its settings folder %APPDATA%\OpenPeriph (settings.txt, eq\*.json presets,
// devices\*.json local packs) is COPIED to %APPDATA%\Perifericious on the first start of 0.3 and never changed or deleted,
// so going back to 0.2 still finds everything. Until that copy has happened, local device packs are also read from the old
// folder (ModelPacks.LocalFolders); after it, only from the new one, so deleting or renaming a pack there sticks.
using System;
using System.IO;
using System.Linq;

namespace Perifericious
{
    public static class AppPaths
    {
        public const string Name = "Perifericious";
        /// <summary>The product name in 0.1/0.2. Only used to find and copy what those versions wrote.</summary>
        public const string OldName = "OpenPeriph";
        /// <summary>Written into the new settings folder once the copy is done (so it runs once, and never over newer files).</summary>
        public const string MigratedMarker = "copied-from-OpenPeriph.txt";

        static string Roaming { get { return Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData); } }

        /// <summary>%APPDATA%\Perifericious: settings.txt, eq\ (presets), devices\ (local device files).</summary>
        public static string SettingsDir { get { return Path.Combine(Roaming, Name); } }
        /// <summary>%APPDATA%\OpenPeriph (0.1/0.2). Read only.</summary>
        public static string OldSettingsDir { get { return Path.Combine(Roaming, OldName); } }
        public static string DevicesDir { get { return Path.Combine(SettingsDir, "devices"); } }
        public static string OldDevicesDir { get { return Path.Combine(OldSettingsDir, "devices"); } }
        public static string EqPresetDir { get { return Path.Combine(SettingsDir, "eq"); } }
        /// <summary>%LOCALAPPDATA%\Perifericious: start-up speed cache only (safe to delete).</summary>
        public static string CacheDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name); } }

        /// <summary>True while the 0.2 devices folder must still be read: the one-time copy into settingsDir has not happened
        /// (no marker). After the copy every pack lives in the new folder, and reading the old one would bring back files the
        /// user deleted or renamed there.</summary>
        public static bool ReadsOldDevices(string settingsDir)
        {
            try { return !File.Exists(Path.Combine(settingsDir, MigratedMarker)); } catch { return true; }
        }
        public static bool ReadsOldDevices() { return ReadsOldDevices(SettingsDir); }

        /// <summary>Copies %APPDATA%\OpenPeriph into %APPDATA%\Perifericious once. Cheap when there is nothing to do (one or
        /// two existence checks). Never throws, never deletes or overwrites anything.</summary>
        public static bool MigrateSettings() { return MigrateSettings(OldSettingsDir, SettingsDir); }

        /// <summary>Copies every file of 'from' (any depth) that 'to' does not have yet, then writes the marker. Each file is
        /// copied to a temp name and renamed, so a crash never leaves a half file that would block the next try.
        /// Returns true when it copied (or found nothing to copy) and wrote the marker.</summary>
        public static bool MigrateSettings(string from, string to)
        {
            try
            {
                if (!Directory.Exists(from)) return false;
                var marker = Path.Combine(to, MigratedMarker);
                if (File.Exists(marker)) return false;
                Directory.CreateDirectory(to);
                string root = Path.GetFullPath(from).TrimEnd('\\') + "\\";
                foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var rel = Path.GetFullPath(f).Substring(root.Length);
                    var dst = Path.Combine(to, rel);
                    if (File.Exists(dst)) continue;                                  // a newer file of ours wins
                    Directory.CreateDirectory(Path.GetDirectoryName(dst));
                    var tmp = dst + ".copying";
                    File.Copy(f, tmp, true);
                    File.Move(tmp, dst);
                }
                File.WriteAllText(marker, "Your settings from OpenPeriph (the old name of this app) were copied here. " +
                                          "The old folder was left as it was: " + from + "\r\n");
                return true;
            }
            catch { return false; }
        }
    }
}

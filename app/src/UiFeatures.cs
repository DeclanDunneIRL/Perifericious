// UiFeatures.cs - pluggable pages, the same idea as the driver plug-ins (src\Core\Drivers.cs). C# 5, ASCII only.
//
// A page that is not a device page (Mixer, Equalizer, Updates, Supported devices, About, ...) is one class deriving from
// UiFeature, usually at the top of its own Ui*Page.cs file. The window finds every such class by reflection (public or
// internal, non-abstract, parameterless constructor), groups them by NavGroup, sorts them by Order and shows the visible
// ones in the nav rail. The page itself is created the first time it is opened (CreatePage), never at start-up.
//
//   sealed class MyFeature : UiFeature
//   {
//       public override string Id { get { return "my-thing"; } }          // --page my-thing, settings key
//       public override NavGroup Group { get { return NavGroup.Audio; } }
//       public override string Title { get { return "My thing"; } }
//       public override string Glyph { get { return G.Eq; } }
//       public override int Order { get { return 30; } }
//       public override UiPage CreatePage(FeatureContext c) { return new UiMyThingPage(c); }
//   }
//
// Device pages are not features: DEVICES is built from DeviceRegistry (one entry per present device).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Perifericious
{
    /// <summary>Nav rail sections, in this order.</summary>
    enum NavGroup { Devices = 0, Audio = 1, System = 2 }

    /// <summary>What a feature page may use from the window. Members can be null/empty before the first device scan.</summary>
    sealed class FeatureContext
    {
        /// <summary>The device registry (null until the first scan finished).</summary>
        public Func<DeviceRegistry> Registry;
        /// <summary>Firmware versions read live from connected devices (update checker keys).</summary>
        public Func<IDictionary<string, string>> LiveVersions;
        /// <summary>True once the first scan and the first device reads have settled.</summary>
        public Func<bool> DevicesReady;
        /// <summary>Present devices (may be empty).</summary>
        public Func<IList<IDevice>> Devices;
    }

    abstract class UiFeature
    {
        /// <summary>Stable id: used by --page, by the remembered last page and by UiMainWindow.OpenFeature.</summary>
        public abstract string Id { get; }
        public abstract NavGroup Group { get; }
        public abstract string Title { get; }
        /// <summary>Segoe Fluent Icons glyph (see G).</summary>
        public abstract string Glyph { get; }
        /// <summary>Position inside its group (low first).</summary>
        public virtual int Order { get { return 100; } }
        /// <summary>Other names --page accepts (lower case).</summary>
        public virtual string[] Aliases { get { return null; } }
        /// <summary>Tooltip of the nav entry.</summary>
        public virtual string Tip { get { return Title; } }
        /// <summary>Re-evaluated whenever the device list changes.</summary>
        public virtual bool IsVisible(FeatureContext c) { return true; }
        /// <summary>Builds the page (UI thread, first visit only).</summary>
        public abstract UiPage CreatePage(FeatureContext c);

        public bool Matches(string what)
        {
            if (string.IsNullOrEmpty(what)) return false;
            string w = what.Trim().ToLowerInvariant();
            if (w.StartsWith("feature:", StringComparison.Ordinal)) w = w.Substring(8);
            if (w == Id || w == Title.ToLowerInvariant()) return true;
            return Aliases != null && Aliases.Contains(w);
        }
    }

    /// <summary>Finds the feature pages (reflection over this assembly, once).</summary>
    static class FeatureCatalog
    {
        static List<UiFeature> all;
        static readonly List<string> problems = new List<string>();

        public static IList<string> Problems { get { return problems; } }

        public static List<UiFeature> All
        {
            get
            {
                if (all != null) return all;
                var list = new List<UiFeature>();
                Type[] types;
                try { types = Assembly.GetExecutingAssembly().GetTypes(); }
                catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
                foreach (var t in types)
                {
                    if (t.IsAbstract || !typeof(UiFeature).IsAssignableFrom(t)) continue;
                    var ctor = t.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                    if (ctor == null) { problems.Add(t.Name + ": a feature page needs a parameterless constructor"); continue; }
                    try { list.Add((UiFeature)ctor.Invoke(null)); }
                    catch (Exception ex) { problems.Add(t.Name + ": " + (ex.InnerException ?? ex).Message); }
                }
                foreach (var g in list.GroupBy(f => f.Id).Where(g => g.Count() > 1)) problems.Add("Feature id '" + g.Key + "' is used twice");
                all = list.GroupBy(f => f.Id).Select(g => g.First()).OrderBy(f => (int)f.Group).ThenBy(f => f.Order).ThenBy(f => f.Title, StringComparer.Ordinal).ToList();
                return all;
            }
        }

        public static UiFeature Find(string id) { return All.FirstOrDefault(f => f.Matches(id)); }
    }
}

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ArmorOverhaul.ArmorControl.Core
{
    // Main thread only. Older snapshots may still be in a network sender, so
    // replace entire layouts on change and never modify published name arrays.
    internal sealed class PartModuleLayout
    {
        private static readonly ConditionalWeakTable<Part, PartModuleLayout> Cache = new ConditionalWeakTable<Part, PartModuleLayout>();
        private readonly PartModule[] slots;
        internal readonly string[] Names;
        internal readonly int[] Gimbals;
        internal readonly int UnifiedGimbal;

        private PartModuleLayout(Part part)
        {
            var modules = part.Modules;
            slots = new PartModule[modules == null ? 0 : modules.Count];
            var names = new List<string>(slots.Length);
            var gimbals = new List<int>();
            UnifiedGimbal = -1;
            for (int i = 0; i < slots.Length; i++)
            {
                var module = modules[i];
                if (module == null) continue;
                slots[i] = module;
                names.Add(module.moduleName);
                if (module is ModuleGimbal) gimbals.Add(i);
                if (UnifiedGimbal < 0 && module.GetType().FullName == PartTvcControls.UnifiedType) UnifiedGimbal = i;
            }
            Names = names.ToArray();
            Gimbals = gimbals.ToArray();
        }

        private bool Matches(Part part)
        {
            var modules = part.Modules;
            if ((modules == null ? 0 : modules.Count) != slots.Length) return false;
            int n = 0;
            for (int i = 0; i < slots.Length; i++)
            {
                var module = modules[i];
                if (module == null)
                {
                    if (!ReferenceEquals(slots[i], null)) return false;
                }
                else if (!ReferenceEquals(module, slots[i]) || Names[n++] != module.moduleName) return false;
            }
            return true;
        }

        internal static PartModuleLayout For(Part part)
        {
            PartModuleLayout layout;
            if (Cache.TryGetValue(part, out layout))
            {
                if (layout.Matches(part)) return layout;
                Cache.Remove(part);
            }
            layout = new PartModuleLayout(part);
            Cache.Add(part, layout);
            return layout;
        }
    }
}

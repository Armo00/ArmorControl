using System;
using System.Collections.Generic;
using System.Reflection;
using ArmorOverhaul.ArmorControl.Protocol;

namespace ArmorOverhaul.ArmorControl.Core
{
    // Optional KIU integration: the installed DLL owns the shared state and its PAW UI.
    // Never replace it with writes to one of the subordinate ModuleGimbals.
    internal static class PartTvcControls
    {
        internal const string UnifiedType = "KCLV_CustomPlugins.ModuleUnifiedGimbalController";
        private sealed class Access
        {
            internal FieldInfo Limit, Locked;
            internal MethodInfo Apply;
            internal bool Valid { get { return Limit != null && Limit.FieldType == typeof(float)
                && Locked != null && Locked.FieldType == typeof(bool) && Apply != null; } }
        }
        private static readonly Dictionary<Type, Access> accessCache = new Dictionary<Type, Access>();
        private static Access GetAccess(PartModule module)
        {
            Type type = module.GetType();
            Access access;
            if (accessCache.TryGetValue(type, out access)) return access;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            access = new Access { Limit = type.GetField("gimbalLimiter", flags), Locked = type.GetField("gimbalLocked", flags),
                Apply = type.GetMethod("ApplyControllerState", flags, null, Type.EmptyTypes, null) };
            accessCache[type] = access;
            return access;
        }
        private static int UnifiedIndex(Part part)
        {
            for (int i = 0; i < part.Modules.Count; i++)
                if (part.Modules[i] != null && part.Modules[i].GetType().FullName == UnifiedType) return i;
            return -1;
        }
        private static bool ValidLimit(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0 && value <= 100;
        }
        internal static TvcControlSnapshot[] Capture(Part part, PartModuleLayout layout = null)
        {
            if (part == null || part.Modules == null) return Array.Empty<TvcControlSnapshot>();
            layout = layout ?? PartModuleLayout.For(part);
            int count = layout.Gimbals.Length;
            int unified = layout.UnifiedGimbal;
            if (count == 0 && unified < 0) return Array.Empty<TvcControlSnapshot>();
            var result = new List<TvcControlSnapshot>();
            if (unified >= 0)
            {
                PartModule module = part.Modules[unified];
                Access access = GetAccess(module);
                double limit = access.Valid ? (float)access.Limit.GetValue(module) : 0;
                bool available = access.Valid && count > 0 && module.isEnabled && ValidLimit(limit);
                result.Add(new TvcControlSnapshot(unified, "kiuUnified", "KIU", limit,
                    access.Valid && !(bool)access.Locked.GetValue(module), available, count));
                // Incompatible KIU versions fail closed rather than exposing hidden stock controls.
                return result.ToArray();
            }
            foreach (int i in layout.Gimbals)
            {
                ModuleGimbal gimbal = (ModuleGimbal)part.Modules[i];
                result.Add(new TvcControlSnapshot(i, "stock", gimbal.gimbalTransformName, gimbal.gimbalLimiter,
                    !gimbal.gimbalLock, gimbal.isEnabled && ValidLimit(gimbal.gimbalLimiter), 1));
            }
            return result.ToArray();
        }

        internal static bool TrySet(Part part, int moduleIndex, double? percent, bool? enabled, out string error)
        {
            error = "The selected TVC controller is no longer available.";
            if (part == null || part.Modules == null || moduleIndex < 0 || moduleIndex >= part.Modules.Count) return false;
            if ((!percent.HasValue && !enabled.HasValue) || (percent.HasValue && !ValidLimit(percent.Value)))
            { error = "TVC limit must be between 0 and 100 percent."; return false; }
            PartModule requested = part.Modules[moduleIndex];
            int unified = UnifiedIndex(part);
            if (!(requested is ModuleGimbal) && moduleIndex != unified) return false;
            if (unified >= 0)
            {
                PartModule controller = part.Modules[unified];
                Access access = GetAccess(controller);
                if (!access.Valid || !controller.isEnabled) return false;
                int count = 0;
                foreach (PartModule module in part.Modules) if (module is ModuleGimbal) count++;
                if (count == 0) return false;
                float oldLimit = (float)access.Limit.GetValue(controller);
                bool oldLocked = (bool)access.Locked.GetValue(controller);
                try
                {
                    if (percent.HasValue) access.Limit.SetValue(controller, (float)percent.Value);
                    if (enabled.HasValue) access.Locked.SetValue(controller, !enabled.Value);
                    // Same method used by KIU's own settings/lock event. Updates all gimbals and labels.
                    access.Apply.Invoke(controller, null);
                    return true;
                }
                catch
                {
                    access.Limit.SetValue(controller, oldLimit);
                    access.Locked.SetValue(controller, oldLocked);
                    try { access.Apply.Invoke(controller, null); } catch { }
                    error = "KIU TVC controller rejected the change.";
                    return false;
                }
            }
            ModuleGimbal stock = requested as ModuleGimbal;
            if (stock == null || !stock.isEnabled) return false;
            if (percent.HasValue) stock.gimbalLimiter = (float)percent.Value;
            if (enabled.HasValue) stock.gimbalLock = !enabled.Value;
            return true;
        }
    }
}

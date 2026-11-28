using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using ArmorOverhaul.ArmorControl.Protocol;

namespace ArmorOverhaul.ArmorControl.Core
{
    // Optional integration: read the installed RF implementation, not config defaults.
    internal static class RealFuelsReadout
    {
        private sealed class Access
        {
            internal bool IsRf;
            internal FieldInfo Ignitions, Propellant, LimitedIgnitions, Residual;
            internal FieldInfo PressureFed, Ullage, UllageSet, Combusting, SimulateUllage;
            internal FieldInfo IgnitorResources, ResourceId, ResourceAmount;
            internal MethodInfo PressureOk, Probability;
            internal PropertyInfo SettingsInstance;
        }
        private static readonly Dictionary<Type, Access> cache = new Dictionary<Type, Access>();
        private static readonly Regex richText = new Regex("<[^>]*>", RegexOptions.CultureInvariant);
        internal static RealFuelsSnapshot Capture(object engine, bool infinitePropellant = false, bool readFeedPressure = false)
        {
            if (engine == null) return null;
            Access access;
            Type type = engine.GetType();
            if (!cache.TryGetValue(type, out access))
            {
                access = new Access();
                for (Type parent = type; parent != null; parent = parent.BaseType)
                {
                    if (parent.FullName != "RealFuels.ModuleEnginesRF") continue;
                    access.IsRf = true;
                    access.Ignitions = parent.GetField("ignitions");
                    access.Residual = parent.GetField("calculatedResiduals",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    access.Propellant = parent.GetField("propellantStatus");
                    access.PressureFed = parent.GetField("pressureFed");
                    access.Combusting = parent.GetField("ignited", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    access.UllageSet = parent.GetField("ullageSet");
                    access.Ullage = parent.GetField("ullage");
                    access.PressureOk = access.UllageSet?.FieldType.GetMethod("PressureOK", Type.EmptyTypes);
                    access.Probability = access.UllageSet?.FieldType.GetMethod("GetUllageProbability", Type.EmptyTypes);
                    access.IgnitorResources = parent.GetField("ignitionResources", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    var itemTypes = access.IgnitorResources?.FieldType.GetGenericArguments();
                    if (itemTypes?.Length == 1)
                    {
                        access.ResourceId = itemTypes[0].GetField("id");
                        access.ResourceAmount = itemTypes[0].GetField("amount");
                    }
                    Type settings = parent.Assembly.GetType("RealFuels.RFSettings", false);
                    if (settings != null)
                    {
                        access.SettingsInstance = settings.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public);
                        access.LimitedIgnitions = settings.GetField("limitedIgnitions");
                        access.SimulateUllage = settings.GetField("simulateUllage");
                    }
                    break;
                }
                cache[type] = access;
            }
            if (!access.IsRf) return null;
            var result = new RealFuelsSnapshot();
            try
            {
                if (access.Ignitions != null && access.Ignitions.FieldType == typeof(int))
                    result.IgnitionsRemaining = (int)access.Ignitions.GetValue(engine);
                if (access.Propellant != null && access.Propellant.FieldType == typeof(string))
                    result.PropellantStatus = richText.Replace((string)access.Propellant.GetValue(engine) ?? "", "").Trim();
                if (access.Residual?.FieldType == typeof(double))
                    result.ResidualFraction = (double)access.Residual.GetValue(engine);
                if (infinitePropellant || result.IgnitionsRemaining < 0) result.IgnitionsUnlimited = true;
                else if (access.SettingsInstance != null && access.LimitedIgnitions != null && access.LimitedIgnitions.FieldType == typeof(bool))
                {
                    object settings = access.SettingsInstance.GetValue(null, null);
                    if (settings != null) result.IgnitionsUnlimited = !(bool)access.LimitedIgnitions.GetValue(settings);
                }
                if (readFeedPressure && access.Combusting?.FieldType == typeof(bool))
                    result.Combusting = (bool)access.Combusting.GetValue(engine);
                if (readFeedPressure && access.Ullage?.FieldType == typeof(bool))
                {
                    if (!(bool)access.Ullage.GetValue(engine)) result.UllageProbability = 1;
                    else
                    {
                        var settings = access.SettingsInstance?.GetValue(null, null);
                        if (settings != null && access.SimulateUllage?.GetValue(settings) is bool simulate && !simulate)
                            result.UllageProbability = 1;
                        else if (access.UllageSet?.GetValue(engine) is object feed && access.Probability?.ReturnType == typeof(double))
                        {
                            double chance = (double)access.Probability.Invoke(feed, null);
                            if (chance >= 0 && chance <= 1) result.UllageProbability = chance;
                        }
                    }
                }
                if (readFeedPressure && access.PressureFed?.FieldType == typeof(bool))
                {
                    if (!(bool)access.PressureFed.GetValue(engine)) result.FeedPressureOk = true;
                    else if (access.PressureOk?.ReturnType == typeof(bool))
                    {
                        object feed = access.UllageSet.GetValue(engine);
                        if (feed != null) result.FeedPressureOk = (bool)access.PressureOk.Invoke(feed, null);
                    }
                }
            }
            catch { /* Unknown RF versions report unavailable fields, not invented counts. */ }
            return result;
        }

        // Called only for engines already inventoried by Capture. The KSP arm flag
        // remains true after RF stops combusting, and residual thrust can outlast it.
        internal static bool IsCombusting(object engine)
        {
            return engine != null && cache.TryGetValue(engine.GetType(), out var access)
                && access.Combusting?.FieldType == typeof(bool) && (bool)access.Combusting.GetValue(engine);
        }

        // KSP's RequestResource consumes resources even when called for a preview.
        // The supplied lookup reads the same connected resource pool without drawing from it.
        internal static bool? HasIgnitorSupply(object engine, Func<int, double> available)
        {
            if (!cache.TryGetValue(engine.GetType(), out var access) || !access.IsRf) return null;
            object settings = access.SettingsInstance?.GetValue(null, null);
            if (settings != null && access.LimitedIgnitions?.GetValue(settings) is bool limited && !limited) return true;
            if (!(access.IgnitorResources?.GetValue(engine) is System.Collections.IEnumerable items)
                || access.ResourceId?.FieldType != typeof(int) || access.ResourceAmount?.FieldType != typeof(double)) return null;
            Dictionary<int, double> totals = null;
            foreach (var item in items)
            {
                if (item == null) return null;
                int id = (int)access.ResourceId.GetValue(item);
                double amount = (double)access.ResourceAmount.GetValue(item);
                if (double.IsNaN(amount) || double.IsInfinity(amount) || amount < 0) return null;
                if (amount == 0) continue;
                if (totals == null) totals = new Dictionary<int, double>();
                totals.TryGetValue(id, out double prior);
                totals[id] = amount + prior;
            }
            if (totals != null)
                foreach (var total in totals) if (!(available(total.Key) >= total.Value)) return false;
            return true;
        }
    }
}

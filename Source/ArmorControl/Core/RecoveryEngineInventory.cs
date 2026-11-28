using System;
using System.Collections.Generic;
using ArmorOverhaul.ArmorControl.Protocol;
using KspRetroLanding;
using UnityEngine;

namespace ArmorOverhaul.ArmorControl.Core
{
    internal sealed class RecoveryEngineInventory
    {
        private Vessel sampledVessel;
        private int sampledPartCount;
        private float nextSample;
        private RecoveryEngineSnapshot[] rows;

        // Null means the active vessel has no processor. An empty array is a
        // processor-equipped vessel with no engine modules.
        internal RecoveryEngineSnapshot[] Capture(Vessel vessel)
        {
            if (vessel == null || vessel.packed)
            {
                sampledVessel = null;
                return rows = null;
            }
            float now = Time.realtimeSinceStartup;
            if (vessel == sampledVessel && vessel.parts.Count == sampledPartCount && now < nextSample) return rows;
            bool hasProcessor = vessel.parts.Exists(p => p != null && p.Modules != null && p.Modules.Contains("kOSProcessor"));
            var engines = new List<RecoveryEngineSnapshot>();
            if (hasProcessor)
            {
                foreach (Part part in vessel.parts)
                {
                    if (part == null || part.Modules == null) continue;
                    for (int i = 0; i < part.Modules.Count; i++)
                    {
                        var engine = part.Modules[i] as ModuleEngines;
                        if (engine == null || EngineBinding.UsesSolidPropellant(engine)) continue;
                        var row = new RecoveryEngineSnapshot { PartId = part.flightID, ModuleIndex = i,
                            Name = part.partInfo?.title ?? part.name };
                        try
                        {
                            if (engine.finalThrust >= 0 && MapGeometry.Finite(engine.finalThrust)) row.ThrustKn = engine.finalThrust;
                            var rf = RealFuelsReadout.Capture(engine, CheatOptions.InfinitePropellant, readFeedPressure: true);
                            row.RealFuels = rf;
                            row.State = Check(engine, rf);
                        }
                        catch (Exception) { row.State = "unavailable"; }
                        engines.Add(row);
                    }
                }
            }
            sampledVessel = vessel;
            sampledPartCount = vessel.parts.Count;
            nextSample = now + 1;
            return rows = hasProcessor ? engines.ToArray() : null;
        }

        private static string Check(ModuleEngines engine, RealFuelsSnapshot rf)
        {
            if (!engine.isEnabled) return "inactiveMode";
            bool active = engine.EngineIgnited;
            bool firing = EngineOperatingState.ProducingThrust(true, engine.finalThrust);
            if (engine.EngineIgnited && engine.flameout) return "flameout";
            bool lit = firing || (active && rf?.Combusting == true);
            if (!active && !engine.allowRestart && (engine.engineShutdown || engine.EngineIgnited)) return "noRestart";
            if (!lit && !engine.shieldedCanActivate && engine.part.ShieldedFromAirstream) return "shielded";
            // The stock "activated" flag stays set when an RF engine is merely armed.
            if (!lit && rf != null && rf.IgnitionsUnlimited != true && !(rf.IgnitionsRemaining > 0))
                return rf.IgnitionsUnlimited == false && rf.IgnitionsRemaining == 0 ? "noIgnitions" : "unavailable";
            if (rf != null && rf.FeedPressureOk != true)
                return rf.FeedPressureOk == false ? "lowFeedPressure" : "unavailable";
            if (!lit && rf != null && !CheatOptions.InfinitePropellant)
            {
                if (rf.UllageProbability == 0) return "unsettled";
                bool? supplied = RealFuelsReadout.HasIgnitorSupply(engine, id =>
                {
                    engine.part.GetConnectedResourceTotals(id, out double amount, out double capacity, true);
                    return amount;
                });
                if (supplied != true) return supplied == false ? "noIgnitorSupply" : "unavailable";
            }
            if (engine.propellants == null || engine.propellants.Count == 0) return "unavailable";
            foreach (var propellant in engine.propellants)
            {
                if (propellant == null || propellant.resourceDef == null) return "unavailable";
                if (propellant.ratio <= 0) continue;
                if (propellant.hasAlternatePropellant) return "unavailable";
                // Use this engine's flow mode, including local-only tanks and blocked crossfeed.
                double amount, capacity;
                engine.part.GetConnectedResourceTotals(propellant.id, propellant.GetFlowMode(), out amount, out capacity, true);
                if (CheatOptions.InfinitePropellant) continue;
                double usable = amount - propellant.minResToLeave;
                if (!(usable > 0 && capacity > 0)) return "noFeed";
                if (rf != null && !propellant.ignoreForIsp)
                {
                    if (!rf.ResidualFraction.HasValue || !MapGeometry.Finite(rf.ResidualFraction.Value)) return "unavailable";
                    if (usable / capacity <= rf.ResidualFraction.Value) return "noFeed";
                }
            }
            if (firing) return "firing";
            if (engine.throttleLocked && !engine.allowShutdown) return "fixedBurn";
            return active ? "armed" : "candidate";
        }
    }
}

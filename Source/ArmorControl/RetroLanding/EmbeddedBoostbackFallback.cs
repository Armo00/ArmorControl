using System;
using ArmorOverhaul.ArmorControl.Core;
using LandingPoc;
using UnityEngine;

namespace KspRetroLanding
{
    public sealed partial class KspLanding
    {
        private enum BoostbackPrediction { None, Ballistic, Trajectories, FarReturn, Far }

        private sealed class BoostbackFallback
        {
            internal long LandingBank;
            internal double NextEstimate, UpdatedAt, ImpactSpeed, Remaining, Miss, ImpulseLimit;
            internal double NextFuelCheck, FuelLimit;
            internal long LastFuelBank;
            internal int SamplesFromSource;
            internal BoostbackPrediction Source;
        }

        private bool TryBeginFallbackBoostback(TargetedRecovery active, Flight flight, Vector3d up, Vector3d velocity, double now)
        {
            if (now < active.NextFallbackAttempt) return false;
            active.NextFallbackAttempt = now + 0.25;
            // Retry the targeted FAR plan before degrading. The previous build
            // degraded on the first miss, which hid why FAR produced nothing.
            active.DegradeAttempts++;
            active.DegradeReason = FallbackCause(active);
            if (active.DegradeAttempts < RequiredDegradeAttempts)
            {
                active.NextBoostbackRetry = (float)(now + 2);
                active.Warning = "FAR plan unavailable (" + active.DegradeAttempts + "/" +
                    RequiredDegradeAttempts + "): " + active.DegradeReason;
                return false;
            }
            active.DegradeActive = true;
            active.DegradeOffsetKm = DegradedAimOffsetKm();
            active.Warning = "FAR plan unavailable after " + RequiredDegradeAttempts + " tries (" +
                active.DegradeReason + "); ballistic aim shifted " +
                active.DegradeOffsetKm.ToString("F1", Invariant) + " km short";
            if (!controller.TryFallbackBoostbackBanks(flight, out long main, out long precision, out long landing)) return false;
            active.Fallback = new BoostbackFallback { LandingBank = landing };
            active.Boost = new BoostbackApproach { Engines = main, PrecisionEngines = precision };
            if (!UpdateFallbackEstimate(active, flight, up, velocity, now) ||
                active.Fallback.Miss <= TargetedLandingGuidance.BoostbackCutoffDistance ||
                !controller.TryBoostbackLimits(main, flight, out _, out double maximum))
            {
                active.Fallback = null;
                active.Boost = null;
                return false;
            }
            double limit = FallbackFuelLimit(active, flight, main);
            if (limit <= 0)
            {
                active.Fallback = null;
                active.Boost = null;
                return false;
            }
            active.Fallback.ImpulseLimit = Math.Min(limit,
                active.Fallback.Remaining * TargetedLandingGuidance.BoostbackImpulseLimit);
            active.Boost.BoostThrustDeltaV = active.Fallback.Remaining;
            active.Boost.BurnSeconds = active.Fallback.ImpulseLimit * flight.Mass / maximum;
            double align = Vector3.Angle(frame.up, (Vector3)BoostbackDirection(active, up)) / TurnDegreesPerSecond;
            active.BoostDeadline = now + align + controller.BoostbackSpoolSeconds(main, flight) +
                active.Boost.BurnSeconds + Math.Max(1, cfg.AttitudeResponseSeconds);
            active.Leg = TargetedLeg.Boostback;
            active.CutoffReason = null;
            active.NextBoostbackRetry = float.PositiveInfinity;
            return true;
        }

        private bool UpdateFallbackEstimate(TargetedRecovery active, Flight flight, Vector3d up, Vector3d velocity, double now)
        {
            var fallback = active.Fallback;
            if (now < fallback.NextEstimate) return fallback.Source != BoostbackPrediction.None;
            fallback.NextEstimate = now + 0.5;
            TargetedBasis(up, out Vector3d east, out Vector3d north);
            double lat, lon, seconds, speed;
            BoostbackPrediction source;
            if (TrajectoriesBridge.TryReadImpact(vessel, now, out lat, out lon, out seconds, out speed))
                source = BoostbackPrediction.Trajectories;
            else if (BoostbackBallistic.TryImpact(active.Body.Radius, active.Body.gravParameter, RotationRate(active.Body),
                vessel.latitude, vessel.longitude, flight.SeaLevelAltitude,
                Vector3d.Dot(velocity, east), Vector3d.Dot(velocity, north), flight.Vz, active.Height,
                out lat, out lon, out seconds, out speed)) source = BoostbackPrediction.Ballistic;
            else
            {
                fallback.Source = BoostbackPrediction.None;
                fallback.SamplesFromSource = 0;
                return false;
            }

            Vector3d impact = active.Body.GetWorldSurfacePosition(lat, lon, active.Height);
            Vector3d target = active.Body.GetWorldSurfacePosition(active.Latitude, active.Longitude, active.Height);
            // Degraded aiming: aim the ballistic point short of the pad by
            // |default glide AoA| / 2 km, so the configured glide AoA still
            // covers the last part of the distance instead of the ballistic
            // point being forced onto the pad.
            //
            // Direction convention: "short" means on the approach side of the
            // waypoint, i.e. the point 4 km before the waypoint along the line
            // from the vessel to the waypoint. Flying east to west, that point
            // is 4 km EAST of the waypoint, so the vehicle has 4 km less to
            // fly. The direction is taken from the current position toward the
            // waypoint, not from the velocity: the boostback reverses the
            // velocity, and a velocity-based direction would flip the aim to
            // the far side of the pad halfway through the burn.
            if (active.DegradeActive && FootprintAtmosphere.Finite(active.DegradeOffsetKm))
            {
                Vector3d here = active.Body.GetWorldSurfacePosition(vessel.latitude, vessel.longitude, active.Height);
                Vector3d toTarget = target - here;
                toTarget -= Vector3d.Dot(toTarget, up) * up;
                if (toTarget.sqrMagnitude > 1)
                    target -= toTarget.normalized * (active.DegradeOffsetKm * 1000);
            }
            Vector3d offset = target - impact;
            // Include the measured thrust that persists after an immediate cutoff.
            Vector3d tail = Vector3d.zero;
            foreach (EngineBinding engine in engines)
                if (engine.Engine.finalThrust > 0)
                    tail += engine.ThrustVector() * engine.BoostbackShutdownTime(cfg.SampleSeconds);
            double duration = Math.Max(1, seconds);
            offset -= tail * (duration / flight.Mass);
            double eastSpeed = Vector3d.Dot(offset, east) / duration;
            double northSpeed = Vector3d.Dot(offset, north) / duration;
            active.Boost.EastDeltaV = eastSpeed;
            active.Boost.NorthDeltaV = northSpeed;
            fallback.Remaining = Controller.Norm(eastSpeed, northSpeed);
            fallback.Miss = fallback.Remaining * duration;
            fallback.ImpactSpeed = speed;
            fallback.UpdatedAt = now;
            fallback.SamplesFromSource = source == fallback.Source ? Math.Min(2, fallback.SamplesFromSource + 1) : 1;
            fallback.Source = source;
            return true;
        }

        private double FallbackFuelLimit(TargetedRecovery active, Flight flight, long bank)
        {
            if (flight.Propellant == null || flight.Mass <= 0) return 0;
            var fallback = active.Fallback;
            double landingSpeed = Math.Sqrt(2 * cfg.Gravity * Math.Max(0, cfg.MaxIgnitionAltitude));
            double apex = flight.SeaLevelAltitude + Math.Max(0, flight.Vz) * Math.Max(0, flight.Vz) / (2 * cfg.Gravity);
            double entry = active.ObservedAboveEntry || apex > cfg.EntryBurnAltitude
                ? Math.Max(0, fallback.ImpactSpeed - cfg.EntryBurnSpeed) : 0;
            double recoveryDv = landingSpeed + cfg.Gravity * (cfg.PrecisionSeconds + cfg.AttitudeResponseSeconds) + entry;
            double exhaust = cfg.SpecificImpulse * Settings.G0;
            double reserve = flight.Mass * (1 - Math.Exp(-recoveryDv / exhaust));
            if (flight.Propellant.Shortfall(0, 0, fallback.LandingBank, reserve) > 1e-6) return 0;
            double lo = 0, hi = Math.Min(flight.Propellant.ReachableTons(bank), flight.Mass - reserve);
            for (int i = 0; i < 10; i++)
            {
                double middle = (lo + hi) / 2;
                if (flight.Propellant.Shortfall(bank, middle, fallback.LandingBank, reserve) > 1e-6) hi = middle;
                else lo = middle;
            }
            return exhaust * Math.Log(flight.Mass / Math.Max(0.001, flight.Mass - lo));
        }

        private static void SetBoostbackPrediction(TargetedRecovery active, BoostbackPrediction source)
        {
            if (active.Prediction == source) return;
            active.Prediction = source;
            active.CutoffTrend = default;
        }

        private static string CoarseBoostbackCutoff(TargetedRecovery active)
        {
            var estimate = active.Fallback;
            if (estimate.Source == BoostbackPrediction.None) return "coarse_impact_unavailable";
            if (estimate.Miss <= TargetedLandingGuidance.BoostbackCutoffDistance) return "coarse_predicted_target";
            return active.BoostIgnitionCommitted && active.CutoffTrend.Observe(estimate.UpdatedAt, estimate.Miss)
                ? "coarse_predicted_distance_increasing" : null;
        }

        // Three consecutive misses before giving up on the targeted FAR plan.
        private const int RequiredDegradeAttempts = 3;

        // Why the targeted plan produced nothing, in the order the pipeline
        // fails: no FAR sample, no safe plan, no prediction source, then the
        // sampler's own reason.
        private static string FallbackCause(TargetedRecovery active)
        {
            if (!active.Samples[0].Valid && !active.Samples[1].Valid) return "no_far_samples";
            if (!active.Samples[0].Valid) return "retro_sample_missing";
            if (!active.Samples[1].Valid) return "aoa_sample_missing";
            if (active.AeroInvalid > 0) return "far_invalid";
            if (active.AeroBudgetDenied > 0) return "far_budget_denied";
            if (active.AeroVoxelPending > 0) return "far_voxel_pending";
            if (!HasBoostbackPrediction(active.Correction)) return "no_safe_boostback_plan";
            if (active.Prediction == BoostbackPrediction.None) return "no_prediction_source";
            return "far_unavailable";
        }

        // |default glide AoA| / 2 km, e.g. -8 deg aims the ballistic point 4 km
        // short of the pad.
        private double DegradedAimOffsetKm() => Math.Abs(cfg.CoastPitchAoaDegrees) / 2;

        // Cut on the no-lift impact point, which is the one Trajectories shows.
        // The glide-inclusive forecast was carrying kilometres of glide in its
        // budget, so the burn kept going until the ballistic point was already
        // west of the pad and the glide had to fight back east. Stop while the
        // ballistic point is still |default AoA| / 2 km short instead.
        private string BallisticCutoff(TargetedRecovery active, Flight flight, Vector3d up, Vector3d velocity)
        {
            if (active.Boost == null || active.Body == null) return null;
            TargetedBasis(up, out Vector3d east, out Vector3d north);
            if (!BoostbackBallistic.TryImpact(active.Body.Radius, active.Body.gravParameter, RotationRate(active.Body),
                vessel.latitude, vessel.longitude, flight.SeaLevelAltitude,
                Vector3d.Dot(velocity, east), Vector3d.Dot(velocity, north), flight.Vz, active.Height,
                out double lat, out double lon, out _, out _))
            {
                active.BallisticShortfall = double.NaN;
                return null;
            }
            Vector3d impact = active.Body.GetWorldSurfacePosition(lat, lon, active.Height);
            Vector3d target = active.Body.GetWorldSurfacePosition(active.Latitude, active.Longitude, active.Height);
            Vector3d here = active.Body.GetWorldSurfacePosition(vessel.latitude, vessel.longitude, active.Height);
            Vector3d toward = target - here;
            toward -= Vector3d.Dot(toward, up) * up;
            if (toward.sqrMagnitude < 1) { active.BallisticShortfall = double.NaN; return null; }
            Vector3d miss = impact - target;
            miss -= Vector3d.Dot(miss, up) * up;
            // Positive when the no-lift impact is still short of the pad on the
            // approach side, negative once it has passed.
            active.BallisticShortfall = -Vector3d.Dot(miss, toward.normalized);
            return active.BallisticShortfall <= DegradedAimOffsetKm() * 1000 ? "ballistic_target" : null;
        }

        private static bool HasBoostbackPrediction(BoostbackCorrectionResult correction) =>            TargetedLandingGuidance.CanGuideBoostback(correction?.CutNow) ||
            TargetedLandingGuidance.CanGuideBoostback(correction?.AfterCorrection);

        private static BoostbackPrediction PredictionSource(BoostbackCorrectionResult correction, BoostbackPrediction otherwise)
        {
            var route = correction?.CutNow ?? correction?.AfterCorrection;
            if (!TargetedLandingGuidance.CanGuideBoostback(route)) return otherwise;
            return route.ReturnOnly ? BoostbackPrediction.FarReturn : BoostbackPrediction.Far;
        }

        private static double BoostbackImpulseRemaining(TargetedRecovery active) => Math.Max(0,
            (active.Fallback?.ImpulseLimit ?? (active.Boost.BoostThrustDeltaV * TargetedLandingGuidance.BoostbackImpulseLimit)) -
            active.DeliveredMagnitude);
    }
}

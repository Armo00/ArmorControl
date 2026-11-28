using System;
using System.Threading;

namespace LandingPoc
{
    internal static class PoweredWaypointSteering
    {
        private const double MaximumCorrection = 4;

        internal static AttitudeVector AddCorrection(Phase phase, AttitudeVector baseline, AttitudeVector correction,
            double up, double maximum, double horizontalSpeed, double remaining)
        {
            if (correction.Length < 1e-6 || remaining <= 0.6 || up <= 0 || maximum <= up ||
                (phase != Phase.Main && phase != Phase.Final))
                return baseline;

            double available = Math.Sqrt(Math.Max(0, maximum * maximum - up * up));
            // Leave the baseline braking vector intact when it already uses the available thrust.
            if (baseline.Length >= available - 0.1) return baseline;
            if (phase == Phase.Final)
            {
                double demand = AttitudeGuidance.FinalLateralDemand(horizontalSpeed);
                double tilt = AttitudeGuidance.FinalTiltDegrees(demand, remaining) * AttitudeGuidance.Degree;
                available = Math.Min(available, up * Math.Tan(tilt));
                if (baseline.Length >= available - 0.1) return baseline;
            }

            double weight = Math.Max(0, Math.Min(1, (remaining - 0.6) / 1.4));
            var corrected = baseline + Limited(correction, MaximumCorrection) * weight;
            // Preserve the deceleration direction when the stage is still moving quickly.
            if (horizontalSpeed > 12 && baseline.Length > 0.5)
            {
                var brake = baseline.Unit;
                double deficit = baseline.Length * 0.8 - corrected.Dot(brake);
                if (deficit > 0) corrected += brake * deficit;
            }
            return Limited(corrected, available);
        }

        internal static TouchdownEstimate Choose(Func<AttitudeVector, CancellationToken, TouchdownEstimate> predict,
            AttitudeVector target, AttitudeVector previous, CancellationToken stop)
        {
            TouchdownEstimate nominal = predict(default, stop);
            double nominalMiss = Miss(nominal, target);
            nominal.PoweredNominalMiss = nominalMiss;
            if (!Safe(nominal) || !FootprintAtmosphere.Finite(nominalMiss) ||
                nominal.LandingSeconds <= 0.6 || nominalMiss < 3) return nominal;
            TouchdownEstimate best = nominal;
            double bestMiss = nominalMiss;
            double effort = Math.Max(1, nominal.LandingSeconds);
            var correction = Limited(new AttitudeVector(target.X - nominal.Along, target.Y - nominal.Cross, 0) *
                (3.5 / (effort * effort)), MaximumCorrection);
            if (previous.Length > 1e-6) Consider(previous, 0.75);
            Consider(correction, 1.5);
            // Actuation or an engine handoff can invalidate the full request; try less authority.
            if (bestMiss > 5) Consider(correction * 0.5, 1.5);
            best.PoweredNominalMiss = nominalMiss;
            return best;

            void Consider(AttitudeVector attempt, double hysteresis)
            {
                stop.ThrowIfCancellationRequested();
                if (attempt.Length < 1e-6) return;
                var candidate = predict(attempt, stop);
                double miss = Miss(candidate, target);
                if (!Safe(candidate) || miss + hysteresis >= bestMiss) return;
                candidate.PoweredCorrection = attempt;
                best = candidate;
                bestMiss = miss;
            }
        }

        private static bool Safe(TouchdownEstimate result) => result.HasPoint && result.Status == "estimated";
        private static double Miss(TouchdownEstimate result, AttitudeVector target) =>
            result.HasPoint ? Controller.Norm(result.Along - target.X, result.Cross - target.Y) : double.NaN;
        private static AttitudeVector Limited(AttitudeVector v, double maximum) =>
            v.Length > maximum ? v.Unit * maximum : v;
    }
}

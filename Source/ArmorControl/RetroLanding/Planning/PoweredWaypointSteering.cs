using System;
using System.Threading;

namespace LandingPoc
{
    internal static class PoweredWaypointSteering
    {
        // Raised from 4 to 8 m/s^2 by request on 2026-11-28. The vertical
        // deceleration command leaves roughly 25 m/s^2 of lateral margin during
        // the main burn, so the old cap used about a sixth of it. The tilt
        // limit in Final and the available-thrust cap below still bound the
        // result, and the baseline braking direction is preserved.
        private const double MaximumCorrection = 8;
        // Final arrived with the vertical demand eating the whole thrust budget,
        // so every terminal correction was refused: the landing point moved by
        // about 1 m over the last 200 m on the 00:04 and 00:12 flights. Budget
        // the lateral correction against a slightly reduced vertical demand and
        // keep a floor so the last seconds are never correction-free.
        private const double FinalLateralReserve = 0.10;
        private const double FinalLateralFloor = 0.03;

        internal static bool AllowsCorrection(Command command) => !command.WaypointCorrectionLocked && !command.Emergency &&
            command.Engines != 0 && (command.Phase == Phase.Main || (command.Phase == Phase.Final && !command.SelectsSingleEngine));

        internal static double HandoffWeight(double timeToHandoff, double attitudeResponseSeconds)
        {
            double fraction = Math.Max(0, Math.Min(1, timeToHandoff / attitudeResponseSeconds - 1));
            return fraction * fraction * (3 - 2 * fraction);
        }

        internal static AttitudeVector AddCorrection(Command command, AttitudeVector baseline, AttitudeVector correction,
            double up, double maximum, double horizontalSpeed, double remaining, AttitudeVector lateralAxis)
        {
            double handoffWeight = command.MainWaypointHandoffWeight ?? 1;
            if (!AllowsCorrection(command) || handoffWeight <= 0 || correction.Length < 1e-6 ||
                remaining <= 0.6 || up <= 0 || maximum <= up)
                return baseline;

            Phase phase = command.Phase;
            double reserve = phase == Phase.Final ? FinalLateralReserve : 0;
            double upBudget = up * (1 - reserve);
            double available = Math.Sqrt(Math.Max(0, maximum * maximum - upBudget * upBudget));
            // Leave the baseline braking vector intact when it already uses the available thrust.
            if (baseline.Length >= available - 0.1) return baseline;
            if (phase == Phase.Final)
            {
                double demand = AttitudeGuidance.FinalLateralDemand(horizontalSpeed);
                double tilt = AttitudeGuidance.FinalTiltDegrees(demand, remaining) * AttitudeGuidance.Degree;
                double tiltAvailable = upBudget * Math.Tan(tilt);
                available = Math.Min(available, Math.Max(tiltAvailable, maximum * FinalLateralFloor));
                if (baseline.Length >= available - 0.1) return baseline;
            }

            // Unload optional steering while the main bank can still bring the
            // airframe back toward the smaller terminal bank's braking vector.
            double weight = Math.Max(0, Math.Min(1, (remaining - 0.6) / 1.4)) * handoffWeight;
            var corrected = baseline + Limited(correction, MaximumCorrection) * weight;
            // Preserve the deceleration direction when the stage is still moving quickly.
            if (horizontalSpeed > 12 && baseline.Length > 0.5)
            {
                var brake = baseline.Unit;
                double deficit = baseline.Length * 0.8 - corrected.Dot(brake);
                if (deficit > 0) corrected += brake * deficit;
            }
            corrected = Limited(corrected, available);
            if (command.MainLateralBrakingFloor.HasValue)
            {
                double along = baseline.Dot(lateralAxis);
                double floor = Math.Min(along, command.MainLateralBrakingFloor.Value);
                double change = (corrected - baseline).Dot(lateralAxis);
                // Ramp down the waypoint contribution as measured thrust uses up the braking margin.
                if (along + change < floor)
                    corrected = baseline + (corrected - baseline) * ((floor - along) / change);
            }
            return corrected;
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
            best.PoweredCorrectedMiss = bestMiss;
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

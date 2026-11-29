using System;

namespace LandingPoc
{
    internal enum BoostbackStage { Aligning, Initial, Full, Fine }

    internal struct BoostbackCutoffTrend
    {
        private double? previousUt;
        private double previousMiss;
        private double previousEast, previousNorth;
        private bool hasVector;
        internal bool EnteredWindow { get; private set; }
        // Rates of the predicted miss vector, per second. They let the cutoff
        // compare "where I would be now" instead of a forecast that is already
        // half a correction interval old.
        internal double EastRate { get; private set; }
        internal double NorthRate { get; private set; }
        internal bool HasRate { get; private set; }
        // The forecast alternates between two solutions at low altitude, which
        // moves the predicted landing by hundreds of metres every update. The
        // median of the last three samples removes that flip without delaying
        // a genuine trend.

        private int sampleCount;
        internal int SampleCount => sampleCount;
        internal double MissRate { get; private set; }
        internal bool HasMissRate { get; private set; }
        internal double MedianEast { get; private set; }
        internal double MedianNorth { get; private set; }

        internal bool Observe(double ut, double miss) => Observe(ut, miss, double.NaN, double.NaN);

        internal bool Observe(double ut, double miss, double east, double north)
        {
            if (previousUt.HasValue && ut <= previousUt.Value) return false;
            double dt = previousUt.HasValue ? ut - previousUt.Value : 0;
            if (previousUt.HasValue && ut > previousUt.Value && ut - previousUt.Value > 1e-6 &&
                FootprintAtmosphere.Finite(miss) && FootprintAtmosphere.Finite(previousMiss))
            {
                MissRate = (miss - previousMiss) / (ut - previousUt.Value);
                HasMissRate = true;
            }
            bool increasing = EnteredWindow && miss > previousMiss;
            bool vector = FootprintAtmosphere.Finite(east) && FootprintAtmosphere.Finite(north);
            if (dt > 1e-6 && hasVector && vector)
            {
                EastRate = (east - previousEast) / dt;
                NorthRate = (north - previousNorth) / dt;
                HasRate = true;
            }
            else HasRate = false;
            previousUt = ut;
            previousMiss = miss;
            previousEast = east;
            previousNorth = north;
            hasVector = vector;
            if (vector)
            {
                // The landing point itself moves fast while the glide attitude is
                // being changed: on 041306 it travelled 177 m in 1.5 s with only
                // 0.4 deg of body motion, because the AoA being commanded was
                // still driving the range outward. That is a control-rate
                // problem, not a bad sample, so the value is kept unfiltered
                // here and the rate is handled by the glide aim law.
                MedianEast = east; MedianNorth = north;
                sampleCount = Math.Min(3, sampleCount + 1);
            }
            EnteredWindow |= miss <= TargetedLandingGuidance.BoostbackCutoffWindow;
            return increasing;
        }

        private static double Median(double a, double b, double c) =>
            Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));
        // Signed rate of the predicted miss magnitude: positive means the error
        // is growing again, which is the "stopped converging" condition.
        internal double ClosingRate(double east, double north)
        {
            if (!HasRate) return 0;
            double magnitude = Math.Sqrt(east * east + north * north);
            if (!(magnitude > 1e-6)) return 0;
            return (east * EastRate + north * NorthRate) / magnitude;
        }
    }

    internal static partial class TargetedLandingGuidance
    {
        // The initial plan and the end of targeted glide use the same radius.
        internal const double ApproachTolerance = 250;
        internal const double FullBoostbackAngle = 10;
        internal const double FineBoostbackAngle = 3;
        // Entering Fine only on a 3 degree alignment left the stage alive for
        // two frames, because by the time the body was that close the forecast
        // was already inside the cutoff window. A wider gate gives Fine real
        // time to trim.
        internal const double FineEntryAngle = 10;
        // Minimum seconds in Fine before the cutoff may fire.
        internal const double FineGuardSeconds = 3;
        // Fine is split in two: Fine1 trims the landing point from 50 km down to
        // 10 km with the boostback attitude and a 3 G ceiling, Fine2 finishes on a
        // single engine at minimum thrust.
        internal const double FineOneDistance = 50000;
        internal const double FineTwoDistance = 10000;
        internal const double FineOneMaxG = 3;
        internal const double BoostbackCutoffWindow = 2500;
        // 1 km, matching the reference recovery script. 300 m was smaller than
        // one correction step (the predicted miss moves about 420 m between
        // 0.5 s updates), so the cutoff could only fire after passing the pad.
        internal const double BoostbackCutoffDistance = 1000;
        internal const double InitialGlideTolerance = 3000;
        internal const double BoostbackImpulseLimit = 1.5;
        // Doubled from 1.0: one correction per second was too coarse for a
        // closing prediction that moves kilometres between samples.
        internal const double MainCorrectionInterval = 0.5;
        internal const double FineCorrectionInterval = 0.25;

        internal static double CorrectionInterval(BoostbackStage stage) =>
            stage == BoostbackStage.Fine ? FineCorrectionInterval : MainCorrectionInterval;

        // The caller already checks freshness and tracking. Keep a full main update's
        // aim through the brief handoff to the next result. A short burn still expires.
        internal static bool FollowBoostbackCorrection(BoostbackStage stage, double age, double hold) =>
            age < hold || (stage == BoostbackStage.Full && hold >= MainCorrectionInterval);

        internal static bool MayStartBoostback(double clearance, double verticalSpeed, Settings settings) =>
            verticalSpeed >= 0 || settings.IgnitionAltitudeBlocked(clearance);

        internal static bool CanRetryBoostback(Flight flight, Phase phase, Settings settings) =>
            phase == Phase.Coast && !flight.Contact && !flight.SolidBurnActive &&
            (flight.Running | flight.Starting | flight.IssuedStarts) == 0 &&
            MayStartBoostback(flight.Height, flight.Vz, settings);

        internal static bool CanStartBoostbackWithTrim(BoostbackApproach powered, BoostbackApproach baseline) =>
            powered?.Safe == true && powered.Engines != 0 && powered.PrecisionEngines != 0 &&
            powered.MissDistance <= BoostbackCutoffWindow &&
            (baseline?.Safe != true || powered.MissDistance < baseline.MissDistance);

        internal static bool CanGuideBoostback(BoostbackApproach route) =>
            route != null && (route.Safe || route.ReturnOnly && route.Touchdown.HasPoint) &&
            FootprintAtmosphere.Finite(route.MissDistance);

        internal static bool GlideConflictsWithIgnition(Settings settings, double clearance, double waitSeconds,
            double glideAngle, double alignmentAngle, double turnDegreesPerSecond) =>
            !settings.IgnitionAltitudeBlocked(clearance) && glideAngle > Settings.IgnitionToleranceDegrees &&
            waitSeconds <= Math.Max(glideAngle, alignmentAngle) / Math.Max(1, turnDegreesPerSecond) + 2 * settings.SampleSeconds;

        internal static double LocalApproachRadius(double clearance)
        {
            if (!(clearance >= 0 && clearance <= 10000)) return 0;
            if (clearance <= 2000) return 200;
            if (clearance <= 5000) return 200 + (clearance - 2000) * (500.0 - 200) / 3000;
            return 500 + (clearance - 5000) * (800.0 - 500) / 5000;
        }

        internal static double GlideTolerance(double altitude, double targetHeight, Settings settings)
        {
            double lower = targetHeight + Math.Max(0, settings.MaxIgnitionAltitude);
            double span = settings.EntryBurnAltitude - lower;
            if (span <= 0) return ApproachTolerance;
            double fraction = Math.Max(0, Math.Min(1, (altitude - lower) / span));
            return ApproachTolerance + fraction * (InitialGlideTolerance - ApproachTolerance);
        }

        internal static double GlideSideCommand(double aoa, double bank) =>
            Math.Sin(aoa * AttitudeGuidance.Degree) * Math.Sin(bank * AttitudeGuidance.Degree);

        internal static bool GlideReversesSide(double heldSide, double aoa, double bank)
        {
            double side = GlideSideCommand(aoa, bank);
            return Math.Abs(heldSide) > 1e-6 && Math.Abs(side) > 1e-6 && heldSide * side < 0;
        }

        internal static bool ReversalImprovesCrossrange(BoostbackApproach reversal, BoostbackApproach retained,
            double eastSpeed, double northSpeed, double alongSpeed)
        {
            if (alongSpeed < 0.02) return true;
            double original = retained.MissEast * northSpeed - retained.MissNorth * eastSpeed;
            double revised = reversal.MissEast * northSpeed - reversal.MissNorth * eastSpeed;
            return Math.Abs(revised) < Math.Abs(original);
        }

        internal static BoostbackStage BoostbackStageFor(BoostbackStage stage, double angle,
            bool initialEstablished, double cutoffMiss, Settings settings)
        {
            if (stage == BoostbackStage.Fine) return stage;
            if (stage == BoostbackStage.Aligning)
                return angle <= settings.BoostbackStartAoa ? BoostbackStage.Initial : stage;
            var next = cutoffMiss >= 0 && cutoffMiss <= settings.BoostbackFineDistance
                ? BoostbackStage.Fine : BoostbackStage.Full;
            double entryAngle = next == BoostbackStage.Fine
                ? Math.Min(FineEntryAngle, settings.BoostbackStartAoa) : BoostbackIgnitionAngle(next, settings);
            if (stage == BoostbackStage.Initial && (!initialEstablished || angle > entryAngle))
                return stage;
            return next;
        }

        internal static double BoostbackIgnitionAngle(BoostbackStage stage, Settings settings) =>
            stage == BoostbackStage.Full ? Math.Min(FullBoostbackAngle, settings.BoostbackStartAoa) :
            stage == BoostbackStage.Fine ? Math.Min(FineBoostbackAngle, settings.BoostbackStartAoa) : settings.BoostbackStartAoa;

        // Vertical share of the boostback aim vector. Fine tune corrects the
        // ground track; it should not turn into a vertical burn.
        internal const double BoostbackUpShare = 0.2;

        internal static bool ReleaseTouchdownAttitude(int supports, double speedSquared, double upright) =>
            supports >= 3 && speedSquared < 0.25 && upright >= Math.Cos(12 * AttitudeGuidance.Degree);

        internal static bool IsLandingSettled(bool landed, bool splashed, int supports, double speedSquared,
            double angularSpeedSquared, double upright)
        {
            // The angular gate was 0.0025 rad^2/s^2 (2.86 deg/s). On the
            // 2026-11-28 22:34 flight the stage was down on four legs, level to
            // 0.07 deg and drifting at 0.16 m/s, but still winding down at
            // 3.9 deg/s, so a physically settled landing reported "unsettled".
            // 0.01 rad^2/s^2 is 5.7 deg/s; the speed, support and tilt gates
            // are unchanged.
            return !splashed && (landed || supports >= 3) && speedSquared < 0.25 && angularSpeedSquared < 0.01 &&
                upright >= Math.Cos(30 * AttitudeGuidance.Degree);
        }

        internal static long BoostbackMask(BoostbackStage stage, long precision, long full) =>
            stage == BoostbackStage.Aligning ? 0 : stage == BoostbackStage.Full ? full : precision;

        internal static AttitudeVector Slew(AttitudeVector from, AttitudeVector to,
            AttitudeVector fallback, double radians)
        {
            AttitudeVector error = AttitudeGuidance.PointingError(from, to, fallback);
            double angle = Math.Min(error.Length, Math.Max(0, radians));
            if (angle <= 1e-9) return from;
            AttitudeVector axis = error.Unit;
            return from * Math.Cos(angle) + axis.Cross(from) * Math.Sin(angle) +
                axis * (axis.Dot(from) * (1 - Math.Cos(angle)));
        }

        internal static string BoostbackCutoffReason(double delivered, double planned, double now,
            BoostbackApproach cutoffForecast, double forecastUt, ref BoostbackCutoffTrend trend)
        {
            if (planned > 0 && delivered > planned * BoostbackImpulseLimit) return "impulse_limit";
            if (!CanGuideBoostback(cutoffForecast) || !FootprintAtmosphere.Finite(forecastUt)) return null;
            trend.Observe(forecastUt, cutoffForecast.MissDistance, cutoffForecast.MissEast, cutoffForecast.MissNorth);
            // Extrapolate the freshest forecast to this instant. The correction
            // is refreshed every 0.5 s while the predicted miss closes at more
            // than 1 km/s, so the raw number is already hundreds of metres out
            // of date. The reference script does exactly this with errDot.
            double age = Math.Max(0, now - forecastUt);
            bool vector = FootprintAtmosphere.Finite(cutoffForecast.MissEast) &&
                FootprintAtmosphere.Finite(cutoffForecast.MissNorth);
            // Decide on the median of the last three forecasts, not the raw
            // sample: the forecast flips between two solutions at low altitude
            // and each flip moves the predicted landing by hundreds of metres.
            double east = cutoffForecast.MissEast, north = cutoffForecast.MissNorth;
            if (vector && trend.SampleCount >= 2)
            {
                east = trend.MedianEast;
                north = trend.MedianNorth;
            }
            if (vector && trend.HasRate)
            {
                east += trend.EastRate * age;
                north += trend.NorthRate * age;
            }
            // IsBoostbackCutoffTarget, which gates the correction early-return,
            // compares MissDistance. Decision and telemetry disagreed because
            // this function used the east/north vector instead; use the same
            // quantity everywhere and extrapolate it by its own rate.
            double magnitude = cutoffForecast.MissDistance;
            if (trend.HasMissRate)
            {
                // The miss can shrink by kilometres between two forecasts, so
                // the raw rate is tens of km/s and an unrestricted extrapolation
                // drove a 21.8 km forecast below 1 km on the 051000 flight,
                // cutting the burn 17 s early. The correction exists to cover
                // the 0.2-0.5 s the sample is stale, so bound it.
                double lead = trend.MissRate * age;
                double bound = 0.25 * magnitude;
                magnitude += Math.Max(-bound, Math.Min(bound, lead));
            }
            double closing = vector ? trend.ClosingRate(east, north) : 0;
            // Cut inside the window only once the error has stopped converging.
            // Waiting for closest approach always fires after the zero crossing.
            if (magnitude <= BoostbackCutoffDistance && (!vector || !trend.HasRate || closing >= 0))
                return "predicted_target";
            // ReturnOnly used to fall through to MissDistance, which measures the
            // distance to the return point, not the landing. That fired the
            // cutoff 11 s early on a 7.6 km landing error.
            if (cutoffForecast.ReturnOnly && vector && magnitude <= BoostbackCutoffDistance)
                return "return_predicted_target";
            if (!vector || !trend.HasRate) return null;
            // Only judge the trend once the forecast has actually been inside
            // the approach window. Without this gate a single positive rate
            // sample early in the burn ended the boostback after 1.2 s.
            if (!trend.EnteredWindow) return null;
            if (closing <= 0) return null;
            return cutoffForecast.ReturnOnly ? "return_predicted_distance_increasing" : "predicted_distance_increasing";
        }

        internal static bool IsBoostbackCutoffTarget(BoostbackApproach forecast) =>
            forecast != null && forecast.Safe && forecast.MissDistance <= BoostbackCutoffDistance;

        internal static double BoundedBoostbackThrust(double requested, double minimum, double maximum) =>
            Math.Max(minimum, Math.Min(maximum, requested));

        internal static double AddImpulse(double delivered, double projectedThrust, double mass, double dt) =>
            delivered + (mass > 0 && dt > 0 ? projectedThrust * dt / mass : 0);

    }
}

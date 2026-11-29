using System;

namespace LandingPoc
{
    internal readonly struct GlideOffsets
    {
        internal readonly double Pitch, Yaw;
        internal GlideOffsets(double pitch, double yaw) { Pitch = pitch; Yaw = yaw; }

        internal static GlideOffsets Interpolate(GlideOffsets from, GlideOffsets to, double weight) =>
            new GlideOffsets(from.Pitch + (to.Pitch - from.Pitch) * weight,
                from.Yaw + (to.Yaw - from.Yaw) * weight);

        internal static double HoldWeight(double ignitionWait, double alignmentSeconds)
        {
            if (!FootprintAtmosphere.Finite(ignitionWait)) return 1;
            double window = Math.Max(2.5, alignmentSeconds + 1.5);
            double fraction = Math.Max(0, Math.Min(1, (ignitionWait - 0.35) / window));
            return fraction * fraction * (3 - 2 * fraction);
        }
        // Lead compensation for the landing point's own motion. The plain
        // correction chases the current along error, but the AoA-to-range
        // response takes far longer than one control step: on flight 041306 the
        // landing point travelled 177 m in 1.5 s (~118 m/s) while the AoA still
        // demanded more range. The lead is adaptive: the measured response time
        // extended by how fast the point moves, clamped at both ends.
        internal static double LeadAlong(double along, double rate, double responseSeconds)
        {
            if (!FootprintAtmosphere.Finite(along) || !FootprintAtmosphere.Finite(rate)) return along;
            double lead = Math.Max(0.4, Math.Min(2.5, responseSeconds + Math.Abs(rate) / 120.0));
            // Predict where the error will be after the response delay. A
            // positive rate means the landing point is drifting further past,
            // so the error used now must be the future one, not the current one.
            return along + rate * lead;
        }

        internal static GlideOffsets Correct(double along, double across, GlideOffsets pitchResponse,
            GlideOffsets yawResponse, double stepLimit)
        {
            // The two columns come from trial forecasts in the same wind frame.
            double pp = pitchResponse.Pitch, py = pitchResponse.Yaw;
            double yp = yawResponse.Pitch, yy = yawResponse.Yaw;
            double determinant = pp * yy - py * yp;
            double scale = Controller.Norm(pp, py) * Controller.Norm(yp, yy);
            if (scale > 0.01 && Math.Abs(determinant) > 0.15 * scale)
                return new GlideOffsets(Limit(0.7 * (across * yp - along * yy) / determinant, stepLimit),
                    Limit(0.7 * (along * py - across * pp) / determinant, stepLimit));

            double pitch = Project(pp, py), yaw = Project(yp, yy);
            // Nearly parallel responses should not apply the same correction twice.
            return Math.Abs(pitch * Controller.Norm(pp, py)) >= Math.Abs(yaw * Controller.Norm(yp, yy))
                ? new GlideOffsets(pitch, 0) : new GlideOffsets(0, yaw);

            double Project(double x, double y)
            {
                double norm = x * x + y * y;
                return norm > 0.01 ? Limit(-0.7 * (x * along + y * across) / norm, stepLimit) : 0;
            }
        }

        private static double Limit(double value, double magnitude) =>
            Math.Max(-magnitude, Math.Min(magnitude, value));
    }

    // A snapshot of FAR forces for independent pitch/yaw offsets at one roll.
    // The worker receives its own copy and never calls FAR.
    internal sealed class DirectGlideAero
    {
        internal const double YawLimit = 10;
        internal const int SampleCount = 9;
        private readonly FootprintAero[] coefficients;
        private readonly double minimum, maximum;

        internal DirectGlideAero(double minimum, double maximum, FootprintAero[] samples)
        {
            this.minimum = Math.Min(0, minimum);
            this.maximum = Math.Max(0, maximum);
            coefficients = (FootprintAero[])samples.Clone();
        }

        internal static GlideOffsets SampleOffsets(int index, double minimum, double maximum)
        {
            int row = index / 3;
            double pitch = row == 0 ? Math.Min(0, minimum) : row == 1 ? 0 : Math.Max(0, maximum);
            return new GlideOffsets(pitch, (index % 3 - 1) * YawLimit);
        }

        internal FootprintAero For(GlideOffsets offsets)
        {
            int row = offsets.Pitch < 0 ? 0 : 1;
            int column = offsets.Yaw < 0 ? 0 : 1;
            double pitchFraction = Fraction(offsets.Pitch, row == 0 ? minimum : 0, row == 0 ? 0 : maximum);
            double yawFraction = Fraction(offsets.Yaw, column == 0 ? -YawLimit : 0, column == 0 ? 0 : YawLimit);
            int index = row * 3 + column;
            var lower = FootprintAeroGrid.Mix(coefficients[index], coefficients[index + 1], yawFraction);
            var upper = FootprintAeroGrid.Mix(coefficients[index + 3], coefficients[index + 4], yawFraction);
            return FootprintAeroGrid.Mix(lower, upper, pitchFraction);
        }

        private static double Fraction(double value, double from, double to) =>
            to > from ? Math.Max(0, Math.Min(1, (value - from) / (to - from))) : 0;
    }

    internal sealed class DirectGlideForecast
    {
        internal readonly DirectGlideAero Aero;
        private readonly GlideOffsets observed, commanded;
        private readonly double response, ignitionWait, handoffWeight, alignmentSeconds;

        internal DirectGlideForecast(DirectGlideAero aero, GlideOffsets observed, GlideOffsets commanded,
            double response, double ignitionWait, double handoffWeight)
        {
            Aero = aero;
            this.observed = observed;
            this.commanded = commanded;
            this.response = Math.Max(0.1, response);
            this.ignitionWait = ignitionWait;
            this.handoffWeight = handoffWeight;
            alignmentSeconds = Controller.Norm(commanded.Pitch, commanded.Yaw) / 20;
        }

        internal GlideOffsets Pose(double elapsed, bool canIgnite)
        {
            double weight = canIgnite
                ? Math.Min(handoffWeight, GlideOffsets.HoldWeight(ignitionWait - elapsed, alignmentSeconds)) : 1;
            // Hold the commanded aim instead of scaling it back to the nominal
            // attitude. Scaling silently erased every trim the search found
            // near ignition: on the 2026-11-28 22:34 flight the yaw offset fell
            // to zero while the predicted miss grew from 44 m to 157 m.
            // The handoff weight now only slows how fast the hull is assumed to
            // reach that aim.
            var goal = new GlideOffsets(commanded.Pitch, commanded.Yaw);
            double rate = response * (0.45 + 0.55 * weight);
            return GlideOffsets.Interpolate(observed, goal, Math.Min(1, elapsed / rate));
        }
    }
}

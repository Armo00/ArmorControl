using System;

namespace LandingPoc
{
    // Learns the angular response of the vessel to the input KSP actually applied.
    // Coordinates are physical Pitch, Roll and Yaw, in that order.
    internal struct GlideRateResponse
    {
        private const double SurfaceResponse = 0.075;
        private const double MeasurementResponse = 0.06;
        private const double RegressionPrior = 0.001;
        private const double MinimumAuthority = 0.001;

        private bool ready;
        private AttitudeVector previousRate, effectiveInput, sampledInput, meanInput, meanAcceleration;
        private AttitudeVector covarianceX, covarianceY, covarianceZ;
        private AttitudeVector inputResponseX, inputResponseY, inputResponseZ;
        private AttitudeVector responseX, responseY, responseZ;
        private AttitudeVector strength, confidence;

        internal AttitudeVector Acceleration { get; private set; }
        internal AttitudeVector Confidence => confidence;
        internal AttitudeVector EstimatedStrength => strength;
        internal double RollFromYaw => responseZ.Y * confidence.Z;

        internal void Observe(AttitudeVector rate, AttitudeVector applied, AttitudeVector positive,
                              AttitudeVector negative, double dt, bool reset)
        {
            if (reset || !ready || !(dt > 0) || dt > 0.1 ||
                !Finite(rate) || !Finite(applied))
            {
                this = default;
                ready = Finite(rate) && Finite(applied);
                previousRate = rate;
                effectiveInput = sampledInput = meanInput = applied;
                return;
            }

            var acceleration = (rate - previousRate) * (1 / dt);
            previousRate = rate;
            var nominal = (positive + negative) * 0.5;
            // Do not learn from frame jumps, docking impulses or abrupt disturbances.
            if (!Finite(acceleration) || acceleration.Length > Math.Max(1, 4 * nominal.Length))
            {
                Observe(rate, applied, positive, negative, dt, true);
                return;
            }
            effectiveInput = Filter(effectiveInput, applied, dt, SurfaceResponse);
            sampledInput = Filter(sampledInput, effectiveInput, dt, MeasurementResponse);
            Acceleration = Filter(Acceleration, acceleration, dt, MeasurementResponse);
            var inputChange = sampledInput - meanInput;
            var accelerationChange = Acceleration - meanAcceleration;
            meanInput = Filter(meanInput, sampledInput, dt, 0.45);
            meanAcceleration = Filter(meanAcceleration, Acceleration, dt, 0.45);

            double blend = 1 - Math.Exp(-dt / 1.6);
            double keep = 1 - blend;
            covarianceX = covarianceX * keep + inputChange * (blend * inputChange.X);
            covarianceY = covarianceY * keep + inputChange * (blend * inputChange.Y);
            covarianceZ = covarianceZ * keep + inputChange * (blend * inputChange.Z);
            inputResponseX = inputResponseX * keep + accelerationChange * (blend * inputChange.X);
            inputResponseY = inputResponseY * keep + accelerationChange * (blend * inputChange.Y);
            inputResponseZ = inputResponseZ * keep + accelerationChange * (blend * inputChange.Z);
            Fit(nominal);
        }

        private void Fit(AttitudeVector nominal)
        {
            var rowX = covarianceX + new AttitudeVector(RegressionPrior, 0, 0);
            var rowY = covarianceY + new AttitudeVector(0, RegressionPrior, 0);
            var rowZ = covarianceZ + new AttitudeVector(0, 0, RegressionPrior);
            var adjX = rowY.Cross(rowZ);
            double determinant = rowX.Dot(adjX);
            if (!(determinant > 1e-12)) return;

            var inverseX = adjX * (1 / determinant);
            var inverseY = rowZ.Cross(rowX) * (1 / determinant);
            var inverseZ = rowX.Cross(rowY) * (1 / determinant);
            var correlationsX = inputResponseX + new AttitudeVector(RegressionPrior * nominal.X, 0, 0);
            var correlationsY = inputResponseY + new AttitudeVector(0, RegressionPrior * nominal.Y, 0);
            var correlationsZ = inputResponseZ + new AttitudeVector(0, 0, RegressionPrior * nominal.Z);
            responseX = FitColumn(inverseX);
            responseY = FitColumn(inverseY);
            responseZ = FitColumn(inverseZ);
            strength = new AttitudeVector(LimitSlope(responseX.X, nominal.X), LimitSlope(responseY.Y, nominal.Y),
                LimitSlope(responseZ.Z, nominal.Z));
            confidence = new AttitudeVector(Trust(inverseX.X, covarianceX.X, responseX.X, nominal.X),
                Trust(inverseY.Y, covarianceY.Y, responseY.Y, nominal.Y),
                Trust(inverseZ.Z, covarianceZ.Z, responseZ.Z, nominal.Z));

            AttitudeVector FitColumn(AttitudeVector inverse) =>
                correlationsX * inverse.X + correlationsY * inverse.Y + correlationsZ * inverse.Z;
        }

        internal double Input(int axis, double targetRate, double rate, double applied, double fallback,
            double positive, double negative, AttitudeVector otherCommands, double dt, double budget)
        {
            double trust = Component(confidence, axis);
            double reference = Component(sampledInput, axis);
            double rateError = targetRate - rate;
            double nominal = rateError >= 0 ? positive : negative;
            double measured = Component(strength, axis);
            double total = 0.5 * (positive + negative);
            double authority = total > MinimumAuthority ? nominal * measured / total : 0;
            double crossAcceleration = ProjectCoupling(axis, otherCommands - sampledInput, dt, total);
            double correction = total > MinimumAuthority ? crossAcceleration / total : 0;
            double command = fallback - correction;
            if (trust > 0 && authority > MinimumAuthority)
            {
                double desiredAcceleration = DesiredAcceleration(rateError, authority);
                // Invert a local model around the measured input/acceleration pair.
                double target = reference + (desiredAcceleration - Component(Acceleration, axis) - crossAcceleration) / authority;
                command += trust * (Clamp(target, budget) - command);
            }
            if ((command >= 0 ? positive : negative) <= 0) return 0;
            return Clamp(applied + Clamp(command - applied, 4 * dt), budget);
        }

        private static double DesiredAcceleration(double rateError, double authority)
        {
            double error = Math.Abs(rateError);
            // Proportional relaxation near the target, a bounded braking demand farther out.
            return Math.Sign(rateError) * Math.Min(error / 0.32, Math.Sqrt(8 * error * authority));
        }

        private double ProjectCoupling(int axis, AttitudeVector inputChange, double dt, double nominal)
        {
            double result = (axis == 0 ? 0 : Component(responseX, axis) * inputChange.X * confidence.X) +
                            (axis == 1 ? 0 : Component(responseY, axis) * inputChange.Y * confidence.Y) +
                            (axis == 2 ? 0 : Component(responseZ, axis) * inputChange.Z * confidence.Z);
            double fraction = 1 - Math.Exp(-(dt + MeasurementResponse) / SurfaceResponse);
            return Clamp(result * fraction, nominal * 0.45);
        }

        private static double LimitSlope(double measured, double nominal) =>
            Math.Max(nominal * 0.2, Math.Min(nominal * 2.5, measured));

        private static double Trust(double inverseDiagonal, double variance, double measured, double nominal)
        {
            if (!(nominal > MinimumAuthority) || !(measured > nominal * 0.05) ||
                inverseDiagonal <= 0 || variance <= 0) return 0;
            // The other columns must leave independent evidence for this actuator.
            double excited = 1 / inverseDiagonal - RegressionPrior;
            double independent = Math.Max(0, Math.Min(1, (excited / variance - 0.15) / 0.5));
            return independent * Math.Max(0, Math.Min(0.9, (excited - 0.0003) / 0.003));
        }

        private static AttitudeVector Filter(AttitudeVector previous, AttitudeVector input, double dt, double time) =>
            previous + (input - previous) * (1 - Math.Exp(-dt / time));

        internal static double Component(AttitudeVector v, int axis) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        private static double Clamp(double n, double limit) => Math.Max(-limit, Math.Min(limit, n));
        private static bool Finite(AttitudeVector v) =>
            FootprintAtmosphere.Finite(v.X) && FootprintAtmosphere.Finite(v.Y) && FootprintAtmosphere.Finite(v.Z);
    }
}

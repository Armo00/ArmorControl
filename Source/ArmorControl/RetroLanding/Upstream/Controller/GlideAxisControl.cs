using System;

namespace LandingPoc
{
    internal struct GlideAxisControl
    {
        // Command-to-torque lag that is not covered by the target-rate filter.
        // Subtracting it from the room left keeps the braking cap from relying
        // on authority that arrives too late.
        private const double ActuationLagSeconds = 0.12;
        // Keep a little margin below the theoretical stop rate so the axis
        // does not arrive exactly at the limit and overshoot.
        private const double BrakingMargin = 0.85;
        // Time constant of the rate schedule. The previous 1.15 s was the
        // tighter bound for most of the approach: it made the first correction
        // slow and dropped the request below the measured rotation long before
        // braking was required.
        private const double AngleResponseSeconds = 0.55;
        // The rate loop needs about this long to reach a new demand (filter
        // plus loop response). The schedule subtracts the angle covered during
        // that time, which is what keeps the shorter time constant from
        // overshooting.
        private const double ScheduleLagSeconds = 0.45;
        // A rising demand is a request to start turning: follow it at once.
        private const double RiseSeconds = 0.06;
        // A falling demand is a request to wind a turn down: keep the old
        // time constant so the brake itself stays smooth.
        private const double FallSeconds = 0.16;

        private double command, integral;
        private double previousError;
        private bool hasPreviousError;

        internal double TargetRate { get; private set; }
        internal double UnsmoothedTargetRate { get; private set; }
        internal double RequestedInput { get; private set; }
        internal double BrakingAuthority { get; private set; }
        internal long Crossings { get; private set; }

        // The axes here follow physical torque signs. The KSP input sign is
        // converted by the caller.
        //
        // `measuredAuthority` is the learned angular acceleration for full
        // input on this axis and `authorityTrust` is how much the learning is
        // trusted (0..1). Both come from GlideRateResponse; pass 0 to keep the
        // nominal authority.
        internal double Update(double error, double rate, double applied, double positive, double negative,
            double step, double maxRate, double budget, bool reset, double measuredAuthority, double authorityTrust)
        {
            if (reset)
            {
                integral = 0;
                command = Clamp(applied, budget);
                TargetRate = Clamp(rate, maxRate);
            }

            const double angleDeadband = 0.12 * AttitudeGuidance.Degree;
            double remaining = Math.Max(0, Math.Abs(error) - angleDeadband);
            double nominalBrake = error >= 0 ? negative : positive;
            double brake = EffectiveBrake(nominalBrake, measuredAuthority, authorityTrust);
            BrakingAuthority = brake;

            // Damped rate schedule, capped by the rate from which the axis can
            // still stop inside the angle that is left. The earlier law used
            // only `remaining / 1.15 s`, which made the first correction slow
            // and dropped the request below the measured rotation long before
            // braking was actually required.
            double lagAngle = Math.Abs(rate) * ActuationLagSeconds;
            double room = Math.Max(0, remaining - lagAngle);
            double scheduleRoom = Math.Max(0, remaining - Math.Abs(rate) * ScheduleLagSeconds);
            double schedule = scheduleRoom / AngleResponseSeconds;
            double stopRate = Math.Sqrt(2 * BrakingMargin * Math.Max(0, brake) * room);
            double desired = Math.Sign(error) * Math.Min(maxRate, Math.Min(schedule, stopRate));
            UnsmoothedTargetRate = desired;

            // Asymmetric filter: removing the symmetric 0.16 s filter on a
            // rising demand is what shortens "time until the turn starts".
            double filter = Math.Abs(desired) >= Math.Abs(TargetRate) ? RiseSeconds : FallSeconds;
            TargetRate += (desired - TargetRate) * (1 - Math.Exp(-step / filter));

            // Overshoot bookkeeping for the flight report: one crossing means
            // the axis went through the target instead of settling on it.
            if (hasPreviousError && remaining > angleDeadband &&
                Math.Sign(error) != 0 && Math.Sign(previousError) != 0 && Math.Sign(error) != Math.Sign(previousError))
                Crossings++;
            previousError = error;
            hasPreviousError = true;

            double rateError = TargetRate - rate;
            double response = error * rate < 0 && remaining > 2 * AttitudeGuidance.Degree ? 0.28 : 0.42;
            double demand = rateError / response;
            double authority = demand >= 0 ? positive : negative;
            double proportional = authority > 0 ? demand / authority : 0;
            if (integral * rateError < 0) integral *= Math.Exp(-step / 0.12);
            // Bounded integral corrects persistent rate error even when the
            // nominal torque overstates the response to a small input.
            double correction = 0.8 * Clamp(rateError / maxRate, 1) * step;
            bool correcting = remaining > 0 || Math.Abs(rate) > 0.08 * AttitudeGuidance.Degree;
            double raw = proportional + integral;
            if (!correcting)
                integral *= Math.Exp(-step / 0.5);
            else if (authority > 0 && (Math.Abs(raw) < budget || raw * correction < 0))
                integral = Clamp(integral + correction, 0.5);

            RequestedInput = proportional + integral;
            double request = (RequestedInput >= 0 ? positive : negative) > 0
                ? Clamp(RequestedInput, budget) : 0;
            command = Clamp(command + Clamp(request - command, 4 * step), budget);
            return command;
        }

        private static double EffectiveBrake(double nominal, double measured, double trust)
        {
            if (!(nominal > 0)) return 0;
            if (!(measured > 0) || !(trust > 0)) return nominal;
            double blended = nominal + (measured - nominal) * Math.Min(1, trust);
            // A learned value that disagrees wildly with the nominal authority
            // is more likely a bad fit than a real measurement.
            return Math.Max(nominal * 0.5, Math.Min(nominal * 2, blended));
        }

        private static double Clamp(double value, double limit) => Math.Max(-limit, Math.Min(limit, value));
    }
}

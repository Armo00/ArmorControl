using System;

namespace LandingPoc
{
    internal struct ManualAttitudeAxis
    {
        private const float Deadband = 0.015f;
        private const double HandoffSeconds = 0.25;
        private bool held, returning;
        private double releasedAt;

        internal bool IsOverridden => held || returning;

        internal float Resolve(float automatic, float pilot, double now)
        {
            if (Math.Abs(pilot) > Deadband)
            {
                held = true;
                returning = false;
                return Math.Max(-1f, Math.Min(1f, pilot));
            }
            if (held)
            {
                held = false;
                returning = true;
                releasedAt = now;
            }
            if (!returning) return automatic;
            double progress = (now - releasedAt) / HandoffSeconds;
            if (progress < 0 || progress >= 1)
            {
                returning = false;
                return automatic;
            }
            return automatic * (float)(progress * progress * (3 - 2 * progress));
        }
    }
}

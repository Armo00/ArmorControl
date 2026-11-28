using System;

namespace ArmorOverhaul.ArmorControl.Core
{
    internal static class EngineOperatingState
    {
        // kN: ignore numerical noise, but retain low-thrust electric engines.
        internal const double MinimumThrust = 0.000001;

        internal static double Nonnegative(double value)
        {
            return double.IsNaN(value) || double.IsInfinity(value) ? 0 : Math.Max(0, value);
        }

        internal static bool ProducingThrust(bool enabled, double thrust)
        {
            return enabled && Nonnegative(thrust) > MinimumThrust;
        }

        internal static string Classify(bool enabled, bool ignited, bool flameout, bool operational, double thrust)
        {
            if (!enabled) return "disabled";
            // Include physical spool-down thrust even after shutdown was requested.
            if (ProducingThrust(enabled, thrust)) return "running";
            if (!ignited) return "off";
            if (flameout) return "flameout";
            return operational ? "idle" : "unavailable";
        }
    }
}

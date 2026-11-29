using System;

namespace LandingPoc
{
    // Pure selection of the attitude the powered descent is assumed to hold.
    // Kept free of KSP types so the regression cases can compile and run
    // without the game: the recurring failure was a value arriving at the
    // forecast and never being consumed, which a compile cannot catch.
    internal static class PoweredAoaSelection
    {
        // A measurement only counts when the sampling code actually ran. The
        // caller passes the event, not a value inferred from the flight state.
        internal static bool Measured(bool sampleTaken, bool valid, double aoa,
            bool descending, double clearance, double ignitionCeiling)
        {
            if (!sampleTaken || !valid) return false;
            if (!Finite(aoa)) return false;
            if (!descending) return false;
            return clearance <= ignitionCeiling;
        }

        // Measured value first, then the supplied assumption, then the 2.5x
        // fallback the operator asked for.
        internal static double Choose(bool hasMeasurement, double measured,
            double assumption, double coastAoa)
        {
            if (hasMeasurement && Finite(measured)) return measured;
            if (Finite(assumption)) return assumption;
            return 2.5 * coastAoa;
        }

        // First-order angle interpolation between the 0 degree and coast-AoA
        // samples. AccelerationWithPitchFraction cannot do this: it picks the
        // table from the sign and returns the full sample at 1, so a sign flip
        // or a larger magnitude is lost. This extrapolates without a cap.
        internal static double Extrapolate(double atZero, double atCoast, double poweredAoa, double coastAoa)
        {
            if (coastAoa == 0 || !Finite(coastAoa)) return atZero;
            return atZero + (poweredAoa / coastAoa) * (atCoast - atZero);
        }
        // Which aerodynamic table the powered branch must use. The cutoff
        // forecast builds its own controller, where the glide forecast holds no
        // grid; without a second source the angle it passes is ignored.
        internal static string AeroSource(bool glideGrid, bool carriedGrid)
            => glideGrid ? "glide" : carriedGrid ? "carried" : "none";
        // What the forecast actually used. A parameter that arrives and is not
        // consumed was the recurring failure in this area, so the chosen source
        // and angle are recorded rather than inferred afterwards.
        internal static string Describe(bool farGrid, bool pitchSample, double aoa, bool fallback)
        {
            string source = fallback ? "retrograde_fallback"
                : farGrid ? "far_grid" : pitchSample ? "pitch_sample" : "none";
            return source + "@" + (Finite(aoa) ? aoa.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "nan");
        }
        internal static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}

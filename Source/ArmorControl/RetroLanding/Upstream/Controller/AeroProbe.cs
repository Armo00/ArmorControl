using System;

namespace LandingPoc
{
    // Records the attitude the forecast actually asked the aero model for, so the
    // trace can show the value used rather than the value the settings imply. The
    // forecast forces 0 above the entry altitude, and that is invisible otherwise.
    internal static class AeroProbe
    {
        internal static double Aoa = double.NaN;
        internal static double Altitude = double.NaN;
        internal static long Calls;
        internal static long ZeroByCeiling;
        internal static long ZeroBySetting;

        internal static void Record(double altitude, double aoa, bool aboveCeiling)
        {
            Altitude = altitude;
            Aoa = aoa;
            Calls++;
            if (aoa != 0) return;
            if (aboveCeiling) ZeroByCeiling++;
            else ZeroBySetting++;
        }

        internal static void Reset()
        {
            Aoa = Altitude = double.NaN;
            Calls = ZeroByCeiling = ZeroBySetting = 0;
        }
    }
}

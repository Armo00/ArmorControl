using System;
using System.Globalization;

namespace ArmorOverhaul.ArmorControl.Core
{
    internal sealed class KosRecoveryTarget
    {
        internal string Kind, Source;
        internal double Latitude, Longitude;
        internal string BodyName;

        internal static KosRecoveryTarget FromScreen(string screen)
        {
            if (string.IsNullOrEmpty(screen)) return null;
            string[] rows = screen.Split('\n');
            if (rows.Length < 4 || rows[0].Trim() != "Falcon 9 Recovery Guidance"
                || rows[1].Trim() != "---------------- TARGET ----------------") return null;
            string kind;
            switch (rows[2].Trim())
            {
                case "Target source: geoposition (fixed)": kind = "coordinates"; break;
                case "Target source: waypoint (fixed)": kind = "waypoint"; break;
                case "Target source: vessel (moving)": kind = "vessel"; break;
                case "Target source: natural impact (automatic)": kind = "naturalImpact"; break;
                default: return null;
            }
            const string prefix = "Lat/Lng: ";
            string line = rows[3].Trim();
            if (!line.StartsWith(prefix, StringComparison.Ordinal)) return null;
            string[] pair = line.Substring(prefix.Length).Split('/');
            double lat, lon;
            if (pair.Length != 2 || !ReadCoordinate(pair[0], out lat) || !ReadCoordinate(pair[1], out lon)
                || Math.Abs(lat) > 90 || Math.Abs(lon) > 360) return null;
            return new KosRecoveryTarget { Kind = kind, Source = "terminal", Latitude = lat, Longitude = MapGeometry.WrapLongitude(lon) };
        }

        private static bool ReadCoordinate(string text, out double value) =>
            double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && MapGeometry.Finite(value);
    }
}

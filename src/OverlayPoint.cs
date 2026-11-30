using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal readonly struct OverlayPoint
    {
        internal const double UnitsPerDip = 16;
        private const int CoordinateLimit = 1048576;
        internal readonly int Anchor, X, Y;

        internal OverlayPoint(int anchor, int x, int y) { Anchor = anchor; X = x; Y = y; }

        internal static bool TryRead(JToken data, bool ping, out OverlayPoint[] points)
        {
            points = null;
            if (!(data is JArray rows) || rows.Count < 1 || rows.Count > 256 || ping && rows.Count != 1) return false;
            var parsed = new OverlayPoint[rows.Count];
            for (int i = 0; i < parsed.Length; i++)
            {
                if (!(rows[i] is JArray row) || row.Count != 3 || !TryInteger(row[0], 0, 131072, out int anchor) ||
                    !TryInteger(row[1], -CoordinateLimit, CoordinateLimit, out int x) ||
                    !TryInteger(row[2], -CoordinateLimit, CoordinateLimit, out int y)) return false;
                parsed[i] = new OverlayPoint(anchor, x, y);
            }
            points = parsed;
            return true;
        }

        private static bool TryInteger(JToken token, int min, int max, out int value)
        {
            value = 0;
            return token is JValue integer && integer.Type == JTokenType.Integer &&
                int.TryParse(integer.ToString(Newtonsoft.Json.Formatting.None), System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
        }
    }
}

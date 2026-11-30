using System;
using System.Globalization;

namespace CodeTogether.VisualStudio
{
    internal static class PingFlash
    {
        internal static bool IsTinted(double age, double duration, bool reducedMotion) =>
            !reducedMotion && age >= 0 && age < duration && (int)(age / Math.Min(0.25, duration / 2)) % 2 != 0;

        internal static string Tint(string color)
        {
            if (color == null || color.Length != 7 || color[0] != '#' ||
                !int.TryParse(color.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb)) return color;
            int red = rgb >> 16, green = rgb >> 8 & 255, blue = rgb & 255;
            int target = 299 * red + 587 * green + 114 * blue >= 150000 ? 0 : 255;
            int Mix(int value) => (2 * value + target) / 3;
            return $"#{Mix(red):X2}{Mix(green):X2}{Mix(blue):X2}";
        }
    }
}

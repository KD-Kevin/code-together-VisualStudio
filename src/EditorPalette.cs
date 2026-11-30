using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal static class EditorPalette
    {
        internal const string DefaultColor = "#AD80F5";
        internal static readonly JArray Presets = JArray.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "palette.json")));
        private static readonly Dictionary<string, string> Colors = ReadColors();
        private static DateTime nextRead;
        private static string lastProfileFavorite, favoriteName, favoriteHex;

        internal static string FavoriteName(string profileFavorite)
        {
            ReadFavorite(profileFavorite);
            return favoriteName ?? "Light Purple";
        }

        internal static string FavoriteColor(string profileFavorite)
        {
            ReadFavorite(profileFavorite);
            return favoriteHex ?? DefaultColor;
        }

        private static void ReadFavorite(string profileFavorite)
        {
            DateTime now = DateTime.UtcNow;
            if (now < nextRead && lastProfileFavorite == profileFavorite) return;
            nextRead = now.AddSeconds(1);
            lastProfileFavorite = profileFavorite;
            string name = SharedFiles.ReadText(Path.Combine(SharedFiles.IdentityDirectory, "FavoriteColor.txt"))?.Trim();
            if (!TryNamedColor(name, out favoriteHex) && !TryNamedColor(name = profileFavorite, out favoriteHex))
            {
                string hex = SharedFiles.ReadText(Path.Combine(SharedFiles.ProfileDirectory, "favoriteColor.json"))?.Trim().Trim('"');
                favoriteHex = IsColor(hex) ? hex : null;
                name = null;
                for (int i = 0; favoriteHex != null && i < Presets.Count; i++)
                    if (string.Equals((string)Presets[i]["hex"], favoriteHex, StringComparison.OrdinalIgnoreCase))
                    {
                        name = (string)Presets[i]["name"];
                        break;
                    }
            }
            favoriteName = name;
        }

        private static bool TryNamedColor(string name, out string color) => Colors.TryGetValue(name ?? "", out color);

        internal static bool IsColor(string color) => color?.Length == 7 && color[0] == '#' &&
            int.TryParse(color.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _);

        private static Dictionary<string, string> ReadColors()
        {
            var colors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Presets.Count; i++) colors[(string)Presets[i]["name"]] = (string)Presets[i]["hex"];
            return colors;
        }
    }
}

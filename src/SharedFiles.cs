using System;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal static class SharedFiles
    {
        internal static string LocalData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        internal static string IdentityDirectory => Path.Combine(LocalData, "BlueTeamGames", "CodeTogether", "Profile");
        internal static string ProfileDirectory => Environment.GetEnvironmentVariable("SHARED_PERSPECTIVE_PROFILE_DIR") ??
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Environment.GetEnvironmentVariable("SHARED_PERSPECTIVE_DISCOVERY_DIR") ?? Path.Combine(LocalData, "Shared Perspective", "sessions")).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), "profile");

        internal static string ReadText(string path)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static JObject PreviewPreferences { get; set; }

        internal static JToken Preference(string key)
        {
            if (PreviewPreferences is JObject preview) return preview[key];
            string value = ReadText(PreferencePath(key));
            try { return value == null ? null : JToken.Parse(value); }
            catch (JsonException) { return null; }
        }

        private static string PreferencePath(string key) => Path.Combine(ProfileDirectory, "preferences",
            BitConverter.ToString(Encoding.UTF8.GetBytes(key)).Replace("-", "").ToLowerInvariant() + ".json");

        internal static void SetPreference(string key, JToken value)
        {
            if (PreviewPreferences is JObject preview) { preview[key] = value; return; }
            string path = PreferencePath(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temporary, value.ToString(Formatting.None));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal const string RuntimeFolderKey = "code-together.connection.runtime-folder";

        internal static string RuntimeFolder(string projectPath = null)
        {
            string configured = LocateRuntime((string)Preference(RuntimeFolderKey));
            if (configured != null) return configured;
            string environment = LocateRuntime(Environment.GetEnvironmentVariable("SHARED_PERSPECTIVE_HOME"));
            if (environment != null) return environment;
            return FindNearbyRuntime(projectPath) ?? FindNearbyRuntime(Path.GetDirectoryName(typeof(SharedFiles).Assembly.Location)) ?? "";
        }

        private static string FindNearbyRuntime(string origin)
        {
            if (string.IsNullOrWhiteSpace(origin) || !Directory.Exists(origin)) return null;
            for (var directory = new DirectoryInfo(origin); directory != null; directory = directory.Parent)
            {
                string candidate = LocateRuntime(Path.Combine(directory.FullName, "Shared Perspective"));
                if (candidate != null) return candidate;
            }
            return null;
        }

        internal static string ResolveRuntime(string path) =>
            LocateRuntime(path) ?? throw new DirectoryNotFoundException("Locate Shared Perspective with its server dependencies installed.");

        private static string LocateRuntime(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            string fullPath;
            try { fullPath = Path.GetFullPath(path.Trim()); }
            catch (Exception error) when (error is ArgumentException || error is NotSupportedException || error is PathTooLongException) { return null; }
            if (IsRuntime(fullPath)) return fullPath;
            string server = Path.Combine(fullPath, "server");
            if (IsRuntime(server)) return server;
            server = Path.Combine(fullPath, "Shared Perspective", "server");
            return IsRuntime(server) ? server : null;
        }

        private static bool IsRuntime(string path) => File.Exists(Path.Combine(path, "src", "startLocalSession.ts")) &&
            File.Exists(Path.Combine(path, "src", "SharedServer.ts")) && File.Exists(Path.Combine(path, "src", "local-session.ts")) &&
            File.Exists(Path.Combine(path, "node_modules", "tsx", "dist", "loader.mjs"));

        internal static string Quote(string value)
        {
            var quoted = new StringBuilder().Append('"');
            int slashes = 0;
            for (int i = 0; i < value.Length; i++)
            {
                char character = value[i];
                if (character == '\\') { slashes++; continue; }
                quoted.Append('\\', character == '"' ? slashes * 2 + 1 : slashes).Append(character);
                slashes = 0;
            }
            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }
    }
}

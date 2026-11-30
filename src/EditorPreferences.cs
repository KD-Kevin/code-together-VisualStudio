using System;
using System.IO;
using System.Reflection;
using System.Media;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Media;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal static class EditorPreferences
    {
        private static readonly string FilePath = Path.Combine(SharedFiles.IdentityDirectory, "VisualStudioSettings.json");
        private static readonly JObject Values = Read();
        private static JObject Current => SessionController.PreviewEditorPreferences ?? Values;
        private static readonly Dictionary<string, (string Path, MediaPlayer Player)> Audio = new Dictionary<string, (string, MediaPlayer)>();
        private static (string Path, double Volume, byte[] Wave) pingAudio;
        internal static event Action Changed;

        internal static int StrokeWidth => Number("strokeWidth", 2, 1, 16);
        internal static int EraserRadius => Number("eraserRadius", 8, 3, 48);
        internal static int HighlightSeconds => Number("highlightSeconds", 0, 0, 600);
        internal static int HighlightTransparency => Number("highlightTransparency", 65, 10, 75);
        internal static bool ScriptPermission(string right) => right switch
        {
            "write" => (bool?)Current["scriptPermission.write"] ?? false,
            "draw" => (bool?)Current["scriptPermission.draw"] ?? true,
            "highlight" => (bool?)Current["scriptPermission.highlight"] ?? true,
            "ping" => (bool?)Current["scriptPermission.ping"] ?? true,
            "suggest" => (bool?)Current["scriptPermission.suggest"] ?? true,
            _ => false
        };
        internal static bool ToggleHighlight => (bool?)Current["toggleHighlight"] == true;
        internal static bool RemoveEditedHighlight => (bool?)Current["removeEditedHighlight"] == true;
        internal static double PingSeconds => Number("pingSeconds", 5d, 0.5, 30);
        internal static double PingSize => Number("pingSize", 1d, 0.25, 3);
        internal static bool ShareScriptChanges => (bool?)Current["shareScriptChanges"] == true;
        internal static bool PingChatHistory => (bool?)Current["pingChatHistory"] == true;
        internal static bool ShowPingPopup => (bool?)Current["showPingPopup"] ?? true;
        internal static bool SimplePings => (string)Current["pingMode"] == "Simple";
        internal static string PingBinding => (string)Current["pingBinding"] ?? "Middle Click";
        internal static string PingModifier => (string)Current["pingModifier"] ?? "Alt";
        internal static bool ReducedMotion => (bool?)Current["reducedMotion"] == true || !System.Windows.SystemParameters.ClientAreaAnimation;
        internal static bool ShowEditorChat => (bool?)Current["editorChat"] == true;
        internal static bool ShowEditorAi => (bool?)Current["editorAi"] == true;
        internal static bool ShowLiveCursors => (bool?)Current["liveCursors"] ?? true;
        internal static bool UseDefaultProjectScopeOnJoin => (bool?)Current["projectAccess.autoScopeOne"] == true;
        internal static int Number(string key, int fallback, int min, int max) =>
            int.TryParse(Current[key]?.ToString(), out int value) ? Math.Max(min, Math.Min(max, value)) : fallback;

        internal static double Number(string key, double fallback, double min, double max) =>
            double.TryParse(Current[key]?.ToString(Formatting.None), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && !double.IsNaN(value)
                ? Math.Max(min, Math.Min(max, value)) : fallback;

        internal static void SetNumber(string key, int value) => Set(key, value);

        internal static void Set(string key, JToken value)
        {
            Current[key] = value;
            if (SessionController.PreviewEditorPreferences != null) { Changed?.Invoke(); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            string temp = FilePath + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, Values.ToString(Formatting.None));
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            Changed?.Invoke();
        }

        private static JObject Read()
        {
            try { return JObject.Parse(SharedFiles.ReadText(FilePath) ?? "{}"); }
            catch (JsonException) { return new JObject(); }
        }

        internal static string AudioKey(string name, string property) => "code-together.audio." + name.ToLowerInvariant() + "." + property;
        internal static string[] Clips(string name) => name == "Join" ? new[] { "confirmation_002.ogg", "question_003.ogg" } :
            new[] { name == "Ping" ? "bong_001.ogg" : "minimize_006.ogg" };

        internal static string Clip(string name)
        {
            string[] available = Clips(name);
            string saved = (string)SharedFiles.Preference(AudioKey(name, "clip"));
            return Array.IndexOf(available, saved) >= 0 ? saved : available[0];
        }

        internal static double Volume(string name)
        {
            JToken setting = SharedFiles.Preference(AudioKey(name, "volume"));
            return setting is JValue && double.TryParse((string)setting, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && !double.IsNaN(value)
                ? Math.Max(0, Math.Min(1, value)) : 0.7;
        }

        internal static void Play(string name, string clip = null, double? level = null)
        {
            double volume = level ?? Volume(name);
            if (volume <= 0) return;
            string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string file = Path.Combine(directory, "Sounds", name, Path.ChangeExtension(clip ?? Clip(name), ".wav"));
            if (!File.Exists(file)) { if (name == "Ping") SystemSounds.Asterisk.Play(); return; }
            try
            {
                if (name == "Ping")
                {
                    if (pingAudio.Path != file || pingAudio.Volume != volume)
                        pingAudio = (file, volume, WindowsPingAudio.Scale(File.ReadAllBytes(file), volume));
                    if (WindowsPingAudio.Play(pingAudio.Wave)) return;
                }
                if (!Audio.TryGetValue(name, out var sound) || sound.Path != file)
                {
                    var player = new MediaPlayer { Volume = volume };
                    player.MediaOpened += (_, __) => player.Play();
                    player.MediaFailed += (_, __) =>
                    {
                        if (Audio.TryGetValue(name, out var failed) && failed.Player == player) Audio.Remove(name);
                        if (name == "Ping") SystemSounds.Asterisk.Play();
                    };
                    sound.Player?.Close();
                    Audio[name] = (file, player);
                    player.Open(new Uri(file, UriKind.Absolute));
                    return;
                }
                sound.Player.Volume = volume;
                if (!sound.Player.NaturalDuration.HasTimeSpan) return;
                sound.Player.Position = TimeSpan.Zero;
                sound.Player.Play();
            }
            catch (Exception error) when (error is IOException || error is InvalidOperationException || error is TimeoutException)
            {
                System.Diagnostics.Debug.WriteLine(error.Message);
                if (name == "Ping") SystemSounds.Asterisk.Play();
            }
        }

    }
}

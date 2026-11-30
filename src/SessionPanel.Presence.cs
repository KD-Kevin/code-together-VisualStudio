using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionPanel
    {
        private readonly StackPanel people = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly Dictionary<string, PresenceClip> presenceClips = new Dictionary<string, PresenceClip>();
        private readonly List<PresenceTile> presenceTiles = new List<PresenceTile>();
        private readonly Dictionary<int, PresencePlayback> presencePlayback = new Dictionary<int, PresencePlayback>();
        private readonly HashSet<int> visibleParticipants = new HashSet<int>();
        private readonly List<int> departedParticipants = new List<int>();
        private readonly Stopwatch presenceClock = Stopwatch.StartNew();
        private ScrollViewer presenceScroll;
        private Button minimizePresence;
        private DispatcherTimer presenceFrames;
        private JArray presenceRoster;
        private int presenceUser;
        private bool compactPresence;

        private Border BuildPresence()
        {
            var body = new StackPanel();
            var bar = new DockPanel();
            minimizePresence = Button("Minimize", () => Request("preference", ("key", PresencePref), ("value", compactPresence ? "false" : "true")));
            minimizePresence.Visibility = Visibility.Collapsed;
            var actions = Actions(minimizePresence);
            DockPanel.SetDock(actions, Dock.Right);
            bar.Children.Add(actions);
            status.SetResourceReference(ForegroundProperty, "CtMuted");
            status.VerticalAlignment = VerticalAlignment.Center;
            status.TextWrapping = TextWrapping.NoWrap;
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            bar.Children.Add(status);
            body.Children.Add(bar);
            presenceScroll = new ScrollViewer { Content = people, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
            presenceScroll.ScrollChanged += (_, __) => DrawPresence();
            body.Children.Add(presenceScroll);
            presenceFrames = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(32) };
            presenceFrames.Tick += (_, __) => DrawPresence();
            return Frame(body, "CtPresence");
        }

        private void RenderPresence()
        {
            bool compact = IsEnabledSetting("presence");
            minimizePresence.Visibility = session.Joined ? Visibility.Visible : Visibility.Collapsed;
            minimizePresence.Content = compact ? "Expand" : "Minimize";
            minimizePresence.ToolTip = compact ? "Show participant animations" : "Show compact participant status";
            var participants = session.Joined ? session.Participants : null;
            if (participants == presenceRoster && compact == compactPresence && session.UserId == presenceUser) return;
            presenceRoster = participants;
            presenceUser = session.UserId;
            compactPresence = compact;
            people.Children.Clear();
            presenceTiles.Clear();
            visibleParticipants.Clear();
            long now = presenceClock.ElapsedMilliseconds;
            for (int i = 0; participants != null && i < participants.Count; i++)
            {
                JToken person = participants[i];
                int id = (int)person["userId"];
                if (!visibleParticipants.Add(id)) continue;
                string pose = ParticipantPose(person);
                string name = (string)person["username"] ?? "Participant";
                if ((int?)person["userId"] == presenceUser) name += " (You)";
                string activity = ParticipantActivity(pose);
                string apps = ParticipantApps(person);
                var content = new StackPanel { Orientation = compact ? Orientation.Horizontal : Orientation.Vertical };
                var dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 5, 0),
                    Background = ColorBrush((string)person["color"] ?? "#8CA1BD"), VerticalAlignment = VerticalAlignment.Center };
                if (!compact)
                {
                    var image = new Image { Width = 92, Height = 92, IsHitTestVisible = false };
                    bool entered = !presencePlayback.TryGetValue(id, out PresencePlayback playback);
                    if (entered) presencePlayback.Add(id, playback = new PresencePlayback());
                    playback.SetPose(pose, now, GetPresenceClip);
                    var mask = new ImageBrush { Stretch = Stretch.Uniform };
                    var tint = new Border { Background = dot.Background, OpacityMask = mask, Opacity = 0.55 };
                    var avatar = new Grid { Width = 92, Height = 92, IsHitTestVisible = false };
                    avatar.Children.Add(image);
                    avatar.Children.Add(tint);
                    presenceTiles.Add(new PresenceTile(image, mask, playback));
                    content.Children.Add(avatar);
                }
                var caption = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                caption.Children.Add(dot);
                caption.Children.Add(PresenceLabel(name, compact ? 145 : 90));
                content.Children.Add(caption);
                TextBlock captionActivity = PresenceLabel(compact ? " · " + activity : activity, 85);
                captionActivity.SetResourceReference(ForegroundProperty, "CtMuted");
                content.Children.Add(captionActivity);
                Border tile = Frame(content, "CtChip");
                tile.Width = compact ? double.NaN : 112;
                tile.Padding = new Thickness(6, 2, 6, 2);
                tile.Margin = new Thickness(0, 1, 5, 1);
                tile.ToolTip = apps.Length == 0 ? name + " · " + activity : name + " · " + activity + "\n" + apps;
                people.Children.Add(tile);
            }
            departedParticipants.Clear();
            using (var ids = presencePlayback.Keys.GetEnumerator())
                while (ids.MoveNext()) if (!visibleParticipants.Contains(ids.Current)) departedParticipants.Add(ids.Current);
            for (int i = 0; i < departedParticipants.Count; i++) presencePlayback.Remove(departedParticipants[i]);
            presenceScroll.Visibility = people.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdatePresence();
        }

        private static TextBlock PresenceLabel(string value, double maxWidth) => new TextBlock
        {
            Text = value, MaxWidth = maxWidth, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 1)
        };

        private static string ParticipantActivity(string pose) => pose switch
        {
            "IDE" => "In IDE",
            "ENGINE" => "In Engine",
            "GAMESTYLE" => "Game-Style",
            "CHATTING" => "Chatting",
            "AWAY" => "Away",
            _ => "Idle"
        };

        private static string ParticipantApps(JToken person)
        {
            if (!(person["clients"] is JArray clients)) return "";
            return string.Join(" · ", clients.Select(client => (string)client["ownerApp"]).Where(app => !string.IsNullOrEmpty(app))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(AppDisplayName));
        }

        private static string AppDisplayName(string app) => app.ToLowerInvariant() switch
        {
            "unity" => "Unity",
            "unreal" => "Unreal",
            "godot" => "Godot",
            "visual-studio" => "Visual Studio",
            "vscode" or "vs-code" => "VS Code",
            "rider" => "Rider",
            "game-style" or "gamestyle" => "Game-Style",
            _ => app
        };

        private static string ParticipantPose(JToken person)
        {
            switch ((string)person["activity"])
            {
                case "ide": return "IDE";
                case "visual-studio": return "IDE";
                case "chat":
                case "chatting": return "CHATTING";
                case "away": return "AWAY";
                case "gamestyle":
                case "game-style": return "GAMESTYLE";
                case "engine":
                    bool gameStyle = false;
                    var apps = person["clients"] as JArray;
                    for (int i = 0; apps != null && i < apps.Count; i++)
                    {
                        string app = (string)apps[i]["ownerApp"];
                        if (app == "unity" || app == "unreal" || app == "godot") return "ENGINE";
                        if (app == "game-style" || app == "gamestyle") gameStyle = true;
                    }
                    return gameStyle ? "GAMESTYLE" : "ENGINE";
                default: return "IDLE";
            }
        }

        private PresenceClip GetPresenceClip(string pose)
        {
            if (presenceClips.TryGetValue(pose, out PresenceClip clip)) return clip;
            string directory = Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), "Animations", pose);
            if (!File.Exists(Path.Combine(directory, "sprite-sheet.json")) || !File.Exists(Path.Combine(directory, "sprite-sheet.png")))
            {
                presenceClips.Add(pose, null);
                return null;
            }
            var definition = JObject.Parse(File.ReadAllText(Path.Combine(directory, "sprite-sheet.json")));
            var sheet = new BitmapImage();
            sheet.BeginInit();
            sheet.UriSource = new Uri(Path.Combine(directory, "sprite-sheet.png"));
            sheet.DecodePixelWidth = (int)definition["columns"] * Math.Min(128, (int)definition["frameWidth"]);
            sheet.CacheOption = BitmapCacheOption.OnLoad;
            sheet.EndInit();
            sheet.Freeze();
            clip = new PresenceClip(sheet, definition);
            presenceClips.Add(pose, clip);
            return clip;
        }

        private void UpdatePresence()
        {
            if (!IsLoaded || presenceTiles.Count == 0 || !SystemParameters.ClientAreaAnimation) presenceFrames.Stop();
            else presenceFrames.Start();
            DrawPresence();
        }

        private void StopPresence() => presenceFrames.Stop();

        private void DrawPresence()
        {
            bool animate = SystemParameters.ClientAreaAnimation;
            long time = presenceClock.ElapsedMilliseconds;
            for (int i = 0; i < presenceTiles.Count; i++)
            {
                PresenceTile tile = presenceTiles[i];
                if (!tile.Image.IsVisible) continue;
                double left = tile.Image.TranslatePoint(new Point(0, 0), presenceScroll).X;
                if (left >= presenceScroll.ViewportWidth || left + tile.Image.ActualWidth <= 0) continue;
                BitmapSource frame = animate ? tile.Playback.FrameAt(time, GetPresenceClip) : GetPresenceClip(tile.Playback.Pose)?.FrameAt(0);
                if (tile.Image.Source == frame) continue;
                tile.Image.Source = frame;
                tile.Mask.ImageSource = frame;
            }
        }

        private readonly struct PresenceTile
        {
            internal readonly Image Image;
            internal readonly ImageBrush Mask;
            internal readonly PresencePlayback Playback;
            internal PresenceTile(Image image, ImageBrush mask, PresencePlayback playback) { Image = image; Mask = mask; Playback = playback; }
        }

        private sealed class PresencePlayback
        {
            private long start;
            private PresenceClip clip;
            private string enteredPose;
            internal string Pose { get; private set; }

            internal void SetPose(string pose, long now, Func<string, PresenceClip> load)
            {
                if (Pose == pose) return;
                string previous = Pose;
                Pose = pose;
                if (enteredPose != null) return;
                StartClip(previous, now, load);
                if (previous == null && clip != null && !clip.Loop) enteredPose = pose;
            }

            private void StartClip(string previous, long now, Func<string, PresenceClip> load)
            {
                string transition = previous == null ? "ENTER_SESSION/" + Pose : previous + "_to_" + Pose;
                clip = load("Transitions/" + transition) ?? load(Pose);
                start = now;
            }

            internal BitmapSource FrameAt(long now, Func<string, PresenceClip> load)
            {
                if (clip != null && !clip.Loop && now - start >= clip.Duration)
                {
                    string entry = enteredPose;
                    enteredPose = null;
                    if (entry != null && entry != Pose) StartClip(entry, now, load);
                    else { clip = load(Pose); start = now; }
                }
                return clip?.FrameAt(now - start);
            }
        }

        private sealed class PresenceClip
        {
            private readonly CroppedBitmap[] frames;
            private readonly int[] endTimes;
            private readonly int duration;
            internal int Duration => duration;
            internal bool Loop { get; }

            internal PresenceClip(BitmapSource sheet, JObject definition)
            {
                Loop = (bool?)definition["loop"] == true;
                int columns = (int)definition["columns"];
                int width = sheet.PixelWidth / columns, height = sheet.PixelHeight / (int)definition["rows"];
                frames = new CroppedBitmap[(int)definition["frameCount"]];
                endTimes = new int[frames.Length];
                for (int i = 0; i < frames.Length; i++)
                {
                    frames[i] = new CroppedBitmap(sheet, new Int32Rect(i % columns * width, i / columns * height, width, height));
                    frames[i].Freeze();
                    duration += (int)definition["frameDurationsMs"][i];
                    endTimes[i] = duration;
                }
            }

            internal BitmapSource FrameAt(long elapsed)
            {
                int frame = Array.BinarySearch(endTimes, Loop ? (int)(elapsed % duration) + 1 : (int)Math.Min(duration, elapsed + 1));
                return frames[frame < 0 ? ~frame : frame];
            }
        }
    }
}

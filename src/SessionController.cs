using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class SessionController : IDisposable
    {
        internal static SessionController Instance { get; } = new SessionController();
        private readonly Dictionary<int, TaskCompletionSource<JToken>> pending = new Dictionary<int, TaskCompletionSource<JToken>>();
        private Dispatcher dispatcher;
        private Process bridge;
        private StreamWriter input;
        private readonly SemaphoreSlim inputLock = new SemaphoreSlim(1);
        private int sequence;
        private readonly SessionSoundRoster soundRoster = new SessionSoundRoster();
        private readonly List<int> soundPeers = new List<int>();
        internal event Action Changed;
        internal event Action<JObject> Message;
        internal JObject State { get; private set; } = new JObject();
        internal JObject Settings { get; private set; } = new JObject();
        internal JObject Moderation { get; private set; } = new JObject();
        internal JArray Participants { get; private set; } = new JArray();
        internal List<ChatLine> Chat { get; } = new List<ChatLine>();
        internal int ClientId { get; private set; }
        internal int UserId { get; private set; }
        internal int? SessionCapacity { get; private set; }
        internal bool SupportsSessionAi { get; private set; }
        internal JObject SessionScriptRules { get; private set; }
        private const string ScriptRulesKey = "code-together.session.script-permissions";
        internal uint[] ProjectScopes { get; private set; } = Array.Empty<uint>();
        private const string CapacityKey = "code-together.session.max-users";
        internal string Problem { get; private set; }
        internal bool Joined => (string)State["app"] == "joined";
        internal bool Ready => IsPreview ? !PreviewRuntimeMissing : bridge != null && State.HasValues;
        internal string RuntimeFolder { get; set; } = SharedFiles.RuntimeFolder();

        internal void Attach(Dispatcher owner) => dispatcher = owner;

        internal void Start()
        {
            if (IsPreview || bridge != null) return;
            RuntimeFolder = SharedFiles.ResolveRuntime(RuntimeFolder);
            string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string loader = Path.Combine(RuntimeFolder, "node_modules", "tsx", "dist", "loader.mjs");
            var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("SHARED_PERSPECTIVE_NODE") ?? "node.exe",
                "--import " + SharedFiles.Quote(new Uri(loader).AbsoluteUri) + " " + SharedFiles.Quote(Path.Combine(dir, "session-bridge.cjs")) + " " + SharedFiles.Quote(Path.Combine(RuntimeFolder, "src")))
            {
                WorkingDirectory = RuntimeFolder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, args) => { if (args.Data != null) Dispatch(process, () => Receive(args.Data)); };
            process.ErrorDataReceived += (_, args) => { if (args.Data != null) Debug.WriteLine(args.Data); };
            process.Exited += (_, __) => Dispatch(process, () => Stop(Problem ?? "Shared Perspective disconnected."));
            try
            {
                process.Start();
                bridge = process;
                input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                Problem = null;
            }
            catch
            {
                Stop(null);
                process.Dispose();
                throw;
            }
        }

        private void Dispatch(Process process, Action callback) =>
            dispatcher?.BeginInvoke(new Action(() => { if (bridge == process) callback(); }));

        internal async Task<JToken> Request(JObject request, int timeoutMilliseconds = 8000)
        {
            if (IsPreview) return PreviewRequest(request);
            if (bridge == null) throw new InvalidOperationException("Connect to Shared Perspective first.");
            int id = ++sequence;
            request["id"] = id;
            var result = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending.Add(id, result);
            try
            {
                await inputLock.WaitAsync();
                try
                {
                    if (input == null) throw new IOException("Shared Perspective disconnected.");
                    await input.WriteLineAsync(request.ToString(Formatting.None));
                }
                finally { inputLock.Release(); }
                using (var timeout = new System.Threading.CancellationTokenSource())
                {
                    if (await Task.WhenAny(result.Task, Task.Delay(timeoutMilliseconds, timeout.Token)) != result.Task)
                        throw new TimeoutException("Shared Perspective did not reply.");
                    timeout.Cancel();
                }
                return await result.Task;
            }
            finally { pending.Remove(id); }
        }

        internal async Task Refresh()
        {
            if (!Ready) return;
            var settings = (JObject)await Request(new JObject { ["op"] = "settings" });
            if (JToken.DeepEquals(Settings, settings)) return;
            Settings = settings;
            Changed?.Invoke();
        }

        internal Task<JToken> Send(string type, string route, JObject data, int? target = null, uint? scope = null)
        {
            var message = new JObject { ["type"] = type, ["route"] = route, ["data"] = data };
            if (target.HasValue) message["targetClientId"] = target.Value;
            if (scope.HasValue) message["scopeId"] = scope.Value;
            return Request(new JObject { ["op"] = "send", ["message"] = message });
        }

        internal void AddChat(string name, string text, int userId = 0, string color = null)
        {
            if (Chat.Count >= 250) Chat.RemoveAt(0);
            Chat.Add(new ChatLine(name, text, userId, color));
            Changed?.Invoke();
        }

        private void Receive(string line)
        {
            JObject frame;
            try { frame = JObject.Parse(line); }
            catch (JsonException) { return; }
            switch ((string)frame["type"])
            {
                case "reply":
                    if (!pending.TryGetValue((int?)frame["id"] ?? 0, out var reply)) return;
                    if ((bool?)frame["ok"] == true) reply.TrySetResult(frame["data"]);
                    else reply.TrySetException(new InvalidOperationException((string)frame["reason"] ?? "Request failed."));
                    return;
                case "state":
                    bool wasJoined = Joined;
                    bool wasReconnecting = (string)State["app"] == "reconnecting";
                    State = (JObject)frame["state"];
                    if (!Joined)
                    {
                        Participants = new JArray();
                        Moderation = new JObject();
                        SessionCapacity = null;
                        SupportsSessionAi = false;
                        SessionScriptRules = null;
                        ProjectScopes = Array.Empty<uint>();
                        ClientId = UserId = 0;
                        if (wasJoined && (string)State["app"] == "idle") Chat.Clear();
                    }
                    else Problem = null;
                    if (Joined) ObserveSounds();
                    else if (wasJoined) PlaySounds(soundRoster.Leave((string)State["app"] == "reconnecting"));
                    else if (wasReconnecting && (string)State["app"] == "idle") soundRoster.Leave(false);
                    break;
                case "joined":
                    SupportsSessionAi = false;
                    SessionScriptRules = null;
                    ClientId = (int?)frame["result"]?["clientId"] ?? 0;
                    UserId = (int?)frame["result"]?["userId"] ?? 0;
                    ProjectScopes = (frame["result"]?["scopeIds"] as JArray)?.Values<uint>().ToArray() ?? Array.Empty<uint>();
                    if (frame["result"]?["sessionData"] is JArray dataEntries)
                    {
                        for (int i = 0; i < dataEntries.Count; i++)
                        {
                            if (!(dataEntries[i] is JArray entry) || entry.Count != 2) continue;
                            if ((string)entry[0] == CapacityKey) SessionCapacity = ReadCapacity(entry[1]);
                            else if ((string)entry[0] == ScriptRulesKey) ReadScriptRules(entry[1]);
                            else if ((string)entry[0] == "code-together.ai") SupportsSessionAi = (string)entry[1] == "1";
                        }
                    }
                    break;
                case "roster":
                    Participants = (JArray)frame["users"];
                    RefreshChatColors();
                    if (Joined) ObserveSounds();
                    break;
                case "problem":
                    Problem = (string)frame["reason"];
                    break;
                case "message":
                    var message = (JObject)frame["message"];
                    var data = message["data"];
                    switch ((string)message["type"])
                    {
                        case "chat.message":
                            string text = (string)data?["text"];
                            if (string.IsNullOrWhiteSpace(text)) return;
                            int userId = (int?)message["sourceUserId"] ?? 0;
                            var user = Participants.FirstOrDefault(person => (int?)person["userId"] == userId);
                            AddChat((string)user?["username"] ?? "Participant", text, userId, (string)user?["color"]);
                            return;
                        case "session.moderation.state": Moderation = (JObject)data; break;
                        case "session.data.changed":
                            if ((string)data?["key"] == CapacityKey) SessionCapacity = ReadCapacity(data["value"]);
                            else if ((string)data?["key"] == ScriptRulesKey && ((int?)message["sourceClientId"] ?? 0) == 0) ReadScriptRules(data["value"]);
                            break;
                        case "session.error":
                        case "session.moderation.result": Problem = (string)data?["reason"]; break;
                    }
                    Message?.Invoke(message);
                    break;
                default: return;
            }
            Changed?.Invoke();
        }

        private void ReadScriptRules(JToken value)
        {
            if (value?.Type != JTokenType.String) return;
            try { SessionScriptRules = JObject.Parse((string)value); }
            catch (JsonException) { }
        }

        private void Stop(string reason)
        {
            if (Joined) PlaySounds(soundRoster.Leave(false));
            Process process = bridge;
            bridge = null;
            if (process != null)
            {
                StreamWriter writer = input;
                input = null;
                try { writer?.Close(); }
                catch (InvalidOperationException) { }
                catch (IOException) { }
                process.Dispose();
            }
            using (var replies = pending.Values.GetEnumerator())
                while (replies.MoveNext()) replies.Current.TrySetException(new IOException(reason ?? "Shared Perspective disconnected."));
            Problem = reason;
            ClientId = UserId = 0;
            Participants = new JArray();
            SessionCapacity = null;
            SupportsSessionAi = false;
            SessionScriptRules = null;
            ProjectScopes = Array.Empty<uint>();
            Moderation = new JObject();
            Chat.Clear();
            State = new JObject();
            Changed?.Invoke();
        }

        public void Dispose() => Stop(null);

        private void ObserveSounds()
        {
            if (UserId == 0) return;
            int adapterCount = 0;
            soundPeers.Clear();
            for (int i = 0; i < Participants.Count; i++)
            {
                JToken person = Participants[i];
                int id = (int?)person["userId"] ?? 0;
                if (id == UserId) adapterCount = (person["clients"] as JArray)?.Count ?? 0;
                else if (id != 0) soundPeers.Add(id);
            }
            PlaySounds(soundRoster.Observe(adapterCount, soundPeers));
        }

        private static void PlaySounds(SessionSound sound)
        {
            if ((sound & SessionSound.Join) != 0) EditorPreferences.Play("Join");
            if ((sound & SessionSound.Disconnect) != 0) EditorPreferences.Play("Disconnect");
        }

        private static int? ReadCapacity(JToken token) => int.TryParse(token?.ToString(), out int count) && count >= 2 ? count : (int?)null;

        internal void RefreshChatColors()
        {
            for (int i = 0; i < Participants.Count; i++)
            {
                var person = Participants[i];
                int userId = (int?)person["userId"] ?? 0;
                if (userId == 0 || (string)person["color"] is not string color) continue;
                for (int j = 0; j < Chat.Count; j++)
                    if (Chat[j].UserId == userId) Chat[j].SetColor(color);
            }
        }

        internal sealed class ChatLine : System.ComponentModel.INotifyPropertyChanged
        {
            private string color;
            internal int UserId { get; }
            public string Name { get; }
            public string Text { get; }
            public System.Windows.Media.Brush NameBrush { get; private set; }
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;

            internal ChatLine(string name, string text, int userId = 0, string color = null)
            {
                Name = name;
                Text = text;
                UserId = userId;
                SetColor(color);
            }

            internal void SetColor(string value)
            {
                if (color == value) return;
                color = value;
                NameBrush = SessionPanel.ColorBrush(value);
                PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(NameBrush)));
            }
        }
    }
}


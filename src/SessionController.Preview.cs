using System;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal enum PreviewConnection { Offline, RuntimeMissing, JoinFailed, Available, Joining, Attaching, Joined, Reconnecting, Leaving }
    internal enum PreviewRole { Owner, Admin, Member }
    internal enum PreviewAgent { Setup, Off, Ready }

    internal sealed class ScreenshotScenario
    {
        internal static readonly string[] Names = { "Alex", "Morgan", "Sam", "Casey", "Taylor", "Jordan" };
        internal static readonly string[] Activities = { "ide", "engine", "chatting", "idle", "away", "gamestyle" };
        internal static readonly string[] Colors = { "#AD80F5", "#6AB4FF", "#19B16C", "#F39A23", "#EF7F97", "#00DCF4" };
        internal PreviewConnection Connection = PreviewConnection.Joined;
        internal PreviewRole Role = PreviewRole.Owner;
        internal PreviewAgent Agent;
        internal int Participants = 4;
        internal bool Chat = true, EditorChat, Compact, EditorActivity = true;
        internal readonly string[] Poses = (string[])Activities.Clone();
    }

    internal sealed partial class SessionController
    {
        internal const uint PreviewScope = 41;
        internal static JObject PreviewEditorPreferences { get; private set; }
        internal bool IsPreview { get; private set; }
        private bool PreviewRuntimeMissing, resumeAfterPreview;
        internal bool PreviewEditorActivity { get; private set; }
        internal JObject PreviewWorkspace { get; private set; }
        internal JArray PreviewDiscovery { get; private set; } = new JArray();

        internal void ApplyScreenshotPreview(ScreenshotScenario scenario)
        {
            if (!IsPreview)
            {
                string phase = (string)State["phase"];
                if (bridge != null && string.IsNullOrEmpty(phase))
                    throw new InvalidOperationException("Wait for Shared Perspective to finish connecting before starting Screenshot Preview.");
                if (Joined || !string.IsNullOrEmpty(phase) && phase != "idle" || Settings["activeHost"] is JObject)
                    throw new InvalidOperationException("Leave the live session and stop any local host before starting Screenshot Preview.");
                resumeAfterPreview = bridge != null;
                EditorCollaboration.Instance.PreserveEditorBeforePreview();
                Stop(null);
                IsPreview = true;
                SharedFiles.PreviewPreferences = new JObject();
                PreviewEditorPreferences = new JObject { ["pingChatHistory"] = true };
            }

            PreviewRuntimeMissing = scenario.Connection == PreviewConnection.RuntimeMissing;
            PreviewEditorActivity = scenario.EditorActivity;
            PreviewEditorPreferences["editorChat"] = scenario.EditorChat;
            PreviewEditorPreferences["editorAi"] = scenario.EditorChat;
            SharedFiles.PreviewPreferences["code-together.presence.minimized"] = scenario.Compact ? "true" : "false";
            bool owned = scenario.Role == PreviewRole.Owner;
            var connection = new JObject { ["name"] = "Code Together Demo", ["url"] = "ws://preview.invalid:8080/",
                ["sessionId"] = "screenshot-preview", ["maxUsers"] = 12, ["passwordRequired"] = false, ["userCount"] = scenario.Participants };
            var saved = new JObject { ["name"] = "Tools Team", ["url"] = "ws://tools.preview.invalid:8081/",
                ["sessionId"] = "screenshot-tools", ["maxUsers"] = 8, ["passwordRequired"] = true, ["userCount"] = 3 };
            Settings = new JObject { ["name"] = ScreenshotScenario.Names[0], ["favorite"] = "Violet", ["endpoint"] = saved["url"].DeepClone(),
                ["visited"] = new JArray(connection.DeepClone(), saved.DeepClone()), ["favorites"] = new JArray(saved.DeepClone()) };
            if (owned && scenario.Connection >= PreviewConnection.Available) Settings["activeHost"] = connection.DeepClone();
            PreviewDiscovery = new JArray(connection, saved);
            string phaseName = scenario.Connection switch
            {
                PreviewConnection.Offline or PreviewConnection.RuntimeMissing or PreviewConnection.JoinFailed => "idle",
                PreviewConnection.Joining => "joining",
                PreviewConnection.Leaving => "leaving",
                _ => "active"
            };
            string app = scenario.Connection switch
            {
                PreviewConnection.Joined or PreviewConnection.Leaving => "joined",
                PreviewConnection.Joining or PreviewConnection.Attaching => "joining",
                PreviewConnection.Reconnecting => "reconnecting",
                _ => "idle"
            };
            State = new JObject { ["phase"] = phaseName, ["app"] = app };
            if (phaseName != "idle") State["server"] = connection.DeepClone();
            Problem = scenario.Connection switch
            {
                PreviewConnection.JoinFailed => "The server refused the connection password.",
                PreviewConnection.RuntimeMissing => "Shared Perspective runtime is unavailable.",
                _ => null
            };
            ClientId = UserId = Joined ? 1 : 0;
            ProjectScopes = Joined ? new[] { PreviewScope } : Array.Empty<uint>();
            SessionCapacity = phaseName == "active" ? 12 : (int?)null;
            SupportsSessionAi = Joined && scenario.Agent != PreviewAgent.Setup;
            SessionScriptRules = Joined ? new JObject { ["write"] = false, ["suggest"] = true, ["draw"] = true, ["highlight"] = true, ["ping"] = true } : null;
            Participants = new JArray();
            var members = new JArray();
            if (Joined) for (int i = 0; i < scenario.Participants; i++)
            {
                int id = i + 1;
                var clients = new JArray(new JObject { ["ownerApp"] = "visual-studio", ["clientId"] = id });
                if (i == 1 || i == 3) clients.Add(new JObject { ["ownerApp"] = "unity", ["clientId"] = id + 20 });
                Participants.Add(new JObject { ["userId"] = id, ["username"] = ScreenshotScenario.Names[i], ["color"] = ScreenshotScenario.Colors[i],
                    ["activity"] = scenario.Poses[i], ["participantKind"] = "human", ["clients"] = clients });
                string level = i == 0 ? scenario.Role.ToString().ToLowerInvariant() : i == 1 && !owned ? "owner" : "member";
                members.Add(new JObject { ["memberId"] = "preview-" + id, ["name"] = ScreenshotScenario.Names[i], ["isLocal"] = i == 0, ["role"] = level });
            }
            Moderation = Joined ? new JObject { ["role"] = scenario.Role.ToString().ToLowerInvariant(), ["mode"] = owned ? "hosted" : "standalone",
                ["hasOwner"] = true, ["members"] = members, ["allowList"] = members.DeepClone(),
                ["denyList"] = new JArray(new JObject { ["name"] = "Jamie", ["memberId"] = "preview-denied" }),
                ["bans"] = new JArray(new JObject { ["name"] = "Drew", ["memberId"] = "preview-banned",
                    ["expiresAt"] = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds() }) } : new JObject();
            Chat.Clear();
            if (Joined && scenario.Chat)
            {
                Chat.Add(new ChatLine("Morgan", "I marked the validation code. Can you take a look?", 2, ScreenshotScenario.Colors[1]));
                Chat.Add(new ChatLine("Alex", "I’ll check it before we merge.", 1, ScreenshotScenario.Colors[0]));
                Chat.Add(new ChatLine("Sam", "I can check the empty input case.", 3, ScreenshotScenario.Colors[2]));
            }

            bool agentReady = scenario.Agent == PreviewAgent.Ready;
            PreviewWorkspace = scenario.Agent == PreviewAgent.Setup ? null : new JObject { ["connected"] = true, ["editable"] = false,
                ["name"] = "Gameplay Tools", ["agents"] = new JArray(new JObject { ["id"] = "preview-cody", ["nickname"] = "Cody",
                    ["provider"] = "Codex", ["mode"] = agentReady ? "on-request" : "off", ["ready"] = agentReady, ["model"] = "Provider Default" }) };
            Changed?.Invoke();
            EditorCollaboration.Instance.ApplyPreviewEditor();
        }

        internal void StopScreenshotPreview()
        {
            if (!IsPreview) return;
            EditorCollaboration.Instance.ClearPreviewEditor();
            IsPreview = false;
            SharedFiles.PreviewPreferences = PreviewEditorPreferences = PreviewWorkspace = null;
            PreviewDiscovery = new JArray();
            Stop(null);
            EditorCollaboration.Instance.RestoreEditorAfterPreview();
            if (resumeAfterPreview)
            {
                resumeAfterPreview = false;
                try { Start(); }
                catch (Exception error) when (error is System.IO.IOException || error is InvalidOperationException || error is System.ComponentModel.Win32Exception)
                { Problem = error.Message; Changed?.Invoke(); }
            }
        }

        private JToken PreviewRequest(JObject request)
        {
            switch ((string)request["op"])
            {
                case "settings": return Settings;
                case "discovery": return PreviewDiscovery;
                case "preference":
                    if ((string)request["key"] is string key && key.Length != 0) SharedFiles.PreviewPreferences[key] = request["value"]?.DeepClone();
                    Changed?.Invoke();
                    return null;
                case "aiStatus": return PreviewWorkspace;
                case "aiAsk": return new JObject { ["reply"] = "I’d check the validation path first and add a test for an empty request." };
                case "send":
                    var message = request["message"] as JObject;
                    if ((string)message?["type"] == "chat.message")
                    {
                        AddChat(ScreenshotScenario.Names[0], (string)message["data"]["text"]);
                        return null;
                    }
                    break;
            }
            throw new InvalidOperationException("This action requires a live session. Screenshot Preview is active.");
        }
    }
}

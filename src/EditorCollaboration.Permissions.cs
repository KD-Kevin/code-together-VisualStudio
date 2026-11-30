using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed class ScriptAccessException : InvalidOperationException
    {
        internal const string Setup = "Open Misc > My Script Permissions > Project Access. Enter the host's scope ID and grant token, then leave and rejoin. If the host started without a grant, ask them to host again with one.";
        internal bool NeedsSetup { get; }

        internal ScriptAccessException(string message, bool needsSetup = true) : base(message) => NeedsSetup = needsSetup;

        internal string Help => NeedsSetup ? Message + "\n\n" + Setup : Message;
    }

    internal sealed partial class EditorCollaboration
    {
        internal bool SessionAllows(string right) => (bool?)session.SessionScriptRules?[right] != false;

        internal Task ChangeSessionRule(string key, bool enabled) =>
            session.Send(Prefix + "session-permissions", "server", new JObject { ["key"] = key, ["enabled"] = enabled });

        private static readonly string[] PersonalRights = { "write", "draw", "highlight", "ping", "suggest" };
        private readonly Dictionary<(uint Scope, int Client), JObject> personalRights = new Dictionary<(uint, int), JObject>();
        private readonly Dictionary<(uint Scope, int Client, string Path), bool> remoteLocks = new Dictionary<(uint, int, string), bool>();
        private DateTime nextPolicyAnnouncement;

        internal void ScriptPermissionsChanged()
        {
            nextPolicyAnnouncement = DateTime.MinValue;
            Updated?.Invoke();
            Redraw?.Invoke();
        }

        private async Task PublishPersonalRights(uint[] scopes, DateTime now)
        {
            if (now < nextPolicyAnnouncement) return;
            var rights = new JObject();
            for (int i = 0; i < PersonalRights.Length; i++) rights[PersonalRights[i]] = EditorPreferences.ScriptPermission(PersonalRights[i]);
            nextPolicyAnnouncement = now.AddSeconds(4);
            for (int i = 0; i < scopes.Length; i++)
                if (Allowed("read", scopes[i]) && projectRights[scopes[i]]["draw"] != null)
                    await Send("script-policy", "others", rights, scope: scopes[i]);
        }

        private bool RemoteAllows(RemoteDocument version, string right)
        {
            if (!personalRights.TryGetValue((version.Scope, version.Source), out var rights))
                return right != "write" || projectRights[version.Scope]["draw"] == null;
            return (bool?)rights[right] == true;
        }

        internal bool CanUseAnnotation(RemoteDocument version, string kind)
        {
            string right = AnnotationRight(kind);
            if (right == null) return false;
            if (version == null) return SessionAllows(right) && (!HasProjectAccess(Scope) || Allowed(right, Scope));
            return CanRead(version) && Allowed(right, version.Scope) && RemoteAllows(version, right);
        }

        internal bool CanShowMark(EditorMark mark, RemoteDocument version)
        {
            int owner = version?.Source ?? session.ClientId;
            if (mark.ContextOwner != 0 && mark.ContextOwner != owner) return false;
            if (mark.Source == owner) return true;
            string right = AnnotationRight(mark.Kind);
            if (version == null) return EditorPreferences.ScriptPermission(right);
            return !personalRights.TryGetValue((version.Scope, owner), out var rights) || (bool?)rights[right] == true;
        }

        internal bool RemoteLocked(RemoteDocument version) => version != null &&
            remoteLocks.TryGetValue((version.Scope, version.Source, version.Path), out bool locked) && locked;

        private void ReadRemoteLock(uint scope, int source, string path, JToken value)
        {
            if (!DocumentRevision.IsRelative(path) || value?.Type != JTokenType.Boolean) return;
            var key = (scope, source, path);
            bool locked = (bool)value;
            bool changed = RemoteLockedValue(key) != locked;
            if (locked)
            {
                if (!remoteLocks.ContainsKey(key) && remoteLocks.Count >= 512) return;
                remoteLocks[key] = true;
            }
            else remoteLocks.Remove(key);
            if (changed) Updated?.Invoke();
        }

        private bool RemoteLockedValue((uint Scope, int Client, string Path) key) => remoteLocks.ContainsKey(key);

        private static string AnnotationRight(string kind) => kind switch
        {
            "Draw" => "draw",
            "Highlight" => "highlight",
            "Ping" => "ping",
            _ => null
        };
    }
}

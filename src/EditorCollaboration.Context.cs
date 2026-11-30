using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Operations;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorCollaboration
    {
        private readonly Dictionary<uint, JObject> projectRights = new Dictionary<uint, JObject>();
        private readonly HashSet<uint> requestedAccess = new HashSet<uint>();
        private readonly Dictionary<int, ScriptContext> contexts = new Dictionary<int, ScriptContext>();
        private readonly Dictionary<string, (int Owner, uint Scope, TaskCompletionSource<string> Result)> draftRequests =
            new Dictionary<string, (int, uint, TaskCompletionSource<string>)>();
        private EditorOverlay focused;
        private string lastLocalFile;
        private ScriptContext announcedContext;
        private DateTime lastContext;
        private DateTime lastAnnouncement;
        private long contextOrder;
        private bool publishingEditor;

        internal bool CanRead(RemoteDocument version) => version != null && Allowed("read", version.Scope);
        internal bool CanEdit(RemoteDocument version) => CanRead(version) && Allowed("write", version.Scope) && RemoteAllows(version, "write") && !RemoteLocked(version);
        internal bool CanSuggest(RemoteDocument version) => CanRead(version) && Allowed("suggest", version.Scope) && RemoteAllows(version, "suggest");
        internal string ParticipantColor(int client) => Color(client);
        internal RemoteDocument DisplayedVersion => focused?.SharedVersion;

        internal bool Allowed(string right, uint scope) => SessionAllows(right) && session.Joined && projectRights.TryGetValue(scope, out var access) &&
            ((bool?)access[right] ?? (right == "draw" || right == "highlight" || right == "ping"));
        internal bool HasProjectAccess(uint scope) => session.Joined && projectRights.ContainsKey(scope);

        private void ForgetProject(uint scope)
        {
            int[] owners = remote.All.Concat(remote.Viewing).Where(item => item.Scope == scope).Select(item => item.Source).Distinct().ToArray();
            for (int i = 0; i < owners.Length; i++)
            {
                remote.RemoveClient(owners[i]);
                requests.Remove(owners[i]);
                cursors.Remove(owners[i]);
            }
            int[] viewers = contexts.Where(item => item.Value.Scope == scope).Select(item => item.Key).ToArray();
            for (int i = 0; i < viewers.Length; i++) contexts.Remove(viewers[i]);
            marks.RemoveAll(mark => mark.Scope == scope);
            pingNotices.RemoveAll(mark => mark.Scope == scope);
            pingHistory.RemoveAll(mark => mark.Scope == scope);
            annotationHistory.Clear();
            AnnotationGeneration++;
            if (scope == Scope) pending.Clear();
            Redraw?.Invoke();
        }

        internal IEnumerable<(int Viewer, RemoteDocument Version)> TeammateContexts()
        {
            for (int i = 0; i < session.Participants.Count; i++)
            {
                JToken person = session.Participants[i];
                if ((int?)person["userId"] == session.UserId || !(person["clients"] is JArray apps)) continue;
                int viewer = 0;
                long newest = -1;
                RemoteDocument candidate = null;
                for (int j = 0; j < apps.Count; j++)
                {
                    int client = (int?)apps[j]["clientId"] ?? 0;
                    if (contexts.TryGetValue(client, out var context))
                    {
                        if (context.Owner == 0 || context.Order <= newest) continue;
                        var version = context.Owner == session.ClientId && context.Scope == Scope
                            ? new RemoteDocument(context.Owner, context.Path, context.Revision, context.Scope) : remote.Find(context.Owner, context.Path);
                        if (!CanRead(version) || version.Scope != context.Scope || !IsPresent(context.Owner)) continue;
                        viewer = client;
                        newest = context.Order;
                        candidate = version;
                    }
                    else if (candidate == null && CanRead(remote.Find(client)))
                    {
                        viewer = client;
                        candidate = remote.Find(client);
                    }
                }
                if (candidate != null) yield return (viewer, candidate);
            }
        }

        internal IEnumerable<RemoteDocument> ContextChoices(string path, uint scope, int owner)
        {
            if (path == null || scope == 0) return Enumerable.Empty<RemoteDocument>();
            int ownerId = ParticipantId(owner);
            return remote.Viewing.Where(version => version.Path == path && version.Scope == scope && CanRead(version))
                .GroupBy(version => ParticipantId(version.Source)).Where(group => group.Key != 0 && group.Key != ownerId && group.Key != session.UserId)
                .Select(group => group.OrderByDescending(version => version.Sequence).First());
        }

        internal bool IsPresent(int client) => ParticipantId(client) != 0;

        private int ParticipantId(int client)
        {
            for (int i = 0; i < session.Participants.Count; i++)
            {
                JToken person = session.Participants[i];
                if (!(person["clients"] is JArray apps)) continue;
                for (int j = 0; j < apps.Count; j++)
                    if ((int?)apps[j]["clientId"] == client) return (int?)person["userId"] ?? 0;
            }
            return 0;
        }

        internal string LocalContextFile(RemoteDocument version, bool allowFallback = true)
        {
            return FindLocalContextFile(version.Scope, version.Path) ?? (allowFallback && File.Exists(lastLocalFile) ? lastLocalFile : null);
        }

        private string FindLocalContextFile(uint scope, string path)
        {
            if (session.IsPreview || scope != Scope || Root == null || !DocumentRevision.IsRelative(path)) return null;
            string file = Local(path)?.FilePath ?? Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(file) ? file : null;
        }

        private async Task PublishContext(EditorOverlay editor, string path, string revision)
        {
            var version = editor?.SharedVersion;
            uint scope = version?.Scope ?? Scope;
            if (!Allowed("read", scope)) scope = 0;
            int owner = scope == 0 || path == null || revision == null ? 0 : version?.Source ?? session.ClientId;
            ScriptViewport viewport = owner == 0 || editor.View.IsClosed || !ideActivity.IsForeground ? default : ReadViewport(editor.View);
            var current = new ScriptContext(scope, owner, owner == 0 ? null : path, revision, viewport: viewport, following: FollowedUser != 0);
            var previous = announcedContext;
            DateTime now = DateTime.UtcNow;
            if (current.SameLocation(previous) && now - lastContext < TimeSpan.FromSeconds(4)) return;
            if (previous.Scope != 0 && current.Scope != previous.Scope && Allowed("read", previous.Scope))
                await Send("context", "others", new JObject(), scope: previous.Scope);
            if (current.Scope != 0)
            {
                var data = owner == 0 ? new JObject() : Reference(path, revision);
                if (owner != 0)
                {
                    data["owner"] = owner;
                    data["following"] = current.Following;
                    if (viewport.Published)
                    {
                        data["caret"] = viewport.Caret;
                        data["top"] = viewport.Top;
                        data["left"] = viewport.Left;
                    }
                }
                await Send("context", "others", data, scope: current.Scope);
            }
            announcedContext = current;
            lastContext = now;
        }

        private void ReadContext(uint scope, int source, JObject data)
        {
            int owner = (int?)data["owner"] ?? 0;
            string path = (string)data["path"];
            string revision = (string)data["revision"];
            if (owner != 0 && (!DocumentRevision.IsRelative(path) || owner < 0 || revision?.Length != 64 || !revision.All(ValidHex))) return;
            if (owner != 0 && owner != session.ClientId && remote.Find(owner, path) == null)
                remote.Remember(owner, path, revision, scope);
            if (contexts.TryGetValue(source, out var prior) && owner == 0 && prior.Scope != scope) return;
            var next = new ScriptContext(scope, owner, path, revision, viewport: ScriptViewport.Parse(data), following: (bool?)data["following"] == true);
            if (next.SameLocation(prior)) return;
            bool switched = prior.Scope != scope || prior.Owner != owner || prior.Path != path;
            contexts[source] = new ScriptContext(scope, owner, path, revision, ++contextOrder, next.Viewport, next.Following);
            if (switched) Updated?.Invoke();
        }

        internal async Task SendDraft(RemoteDocument version, string baseline, string draft)
        {
            if (!CanEdit(version) || !IsPresent(version.Source)) throw new InvalidOperationException("Write access to this script is unavailable.");
            if (draft.Length > 131072) throw new InvalidOperationException("This draft exceeds the script size limit.");
            var data = Reference(version.Path, DocumentRevision.Hash(baseline));
            string nonce = Guid.NewGuid().ToString("N");
            data["nonce"] = nonce;
            DraftChange range = DraftChange.Between(baseline, draft);
            data["start"] = range.Start;
            data["before"] = range.Before;
            data["after"] = range.After;
            var result = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            draftRequests.Add(nonce, (version.Source, version.Scope, result));
            try
            {
                await SendPayload("edit", data, version.Source, version.Scope);
                if (await Task.WhenAny(result.Task, Task.Delay(5000)) != result.Task)
                    throw new TimeoutException("The owner did not confirm the edit. Open their current version before sending again.");
                string reason = await result.Task;
                if (reason != null) throw new InvalidOperationException(reason);
            }
            finally { draftRequests.Remove(nonce); }
        }

        private async Task ReceiveDraft(uint scope, int source, string path, string revision, JObject data)
        {
            string nonce = (string)data["nonce"];
            if (!Guid.TryParseExact(nonce, "N", out _)) return;
            int start = (int?)data["start"] ?? -1;
            string before = (string)data["before"], after = (string)data["after"];
            var document = scope == Scope ? Local(path) : null;
            string error = "Open the local script before applying this edit.";
            if (document != null && IsPresent(source) && before != null && after != null && after.Length <= 131072)
            {
                ITextBuffer buffer = document.TextBuffer;
                ITextSnapshot snapshot = buffer.CurrentSnapshot;
                string current = snapshot.GetText();
                var offer = new PendingEdit { Path = path, Revision = revision, Before = before, Start = start };
                error = DocumentRevision.ApplyBlocker(DocumentRevision.Hash(current), IsLocked(path),
                    Allowed("write", scope) && EditorPreferences.ScriptPermission("write"), false, document.IsDirty, offer, current);
                if (error == null && current.Length - before.Length + after.Length > 131072) error = "This edit exceeds the script size limit.";
                if (error == null)
                {
                    var components = (IComponentModel)ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel));
                    var undo = components.GetService<ITextUndoHistoryRegistry>().RegisterHistory(buffer);
                    using (var transaction = undo.CreateTransaction("Code Together Remote Edit"))
                    using (var edit = buffer.CreateEdit())
                    {
                        if (edit.Snapshot != snapshot || !edit.Replace(start, before.Length, after)) error = "The owner’s script changed or is read-only.";
                        else
                        {
                            edit.Apply();
                            if (edit.Canceled || edit.HasFailedChanges) error = "Visual Studio rejected the edit.";
                            else transaction.Complete();
                        }
                    }
                }
            }
            await Send("edit-result", "target", new JObject { ["nonce"] = nonce, ["error"] = error }, source, scope);
        }

        private readonly struct ScriptContext
        {
            internal readonly uint Scope;
            internal readonly int Owner;
            internal readonly string Path;
            internal readonly string Revision;
            internal readonly long Order;
            internal readonly ScriptViewport Viewport;
            internal readonly bool Following;
            internal ScriptContext(uint scope, int owner, string path, string revision, long order = 0, ScriptViewport viewport = default, bool following = false)
            { Scope = scope; Owner = owner; Path = path; Revision = revision; Order = order; Viewport = viewport; Following = following; }

            internal bool SameLocation(ScriptContext other) => Scope == other.Scope && Owner == other.Owner && Path == other.Path && Revision == other.Revision &&
                Viewport.Equals(other.Viewport) && Following == other.Following;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Operations;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorCollaboration
    {
        internal const string Prefix = "code.collaboration.";
        internal static EditorCollaboration Instance { get; } = new EditorCollaboration();
        private readonly SessionController session = SessionController.Instance;
        private readonly List<EditorOverlay> editors = new List<EditorOverlay>();
        private readonly DocumentVersions remote = new DocumentVersions();
        private (int Client, string Path, string Revision)? previewRequest;
        private TaskCompletionSource<RemoteDocument> previewResult;
        private JArray participantSnapshot;
        private readonly Dictionary<int, RemoteCursor> cursors = new Dictionary<int, RemoteCursor>();
        private readonly List<EditorMark> marks = new List<EditorMark>();
        private AnnotationHistory<EditorMark> annotationHistory = new AnnotationHistory<EditorMark>();
        internal int AnnotationGeneration { get; private set; }
        private readonly List<PendingEdit> pending = new List<PendingEdit>();
        private readonly Dictionary<int, (string Path, string Revision)> requests = new Dictionary<int, (string, string)>();
        private readonly DocumentTransfer transfers = new DocumentTransfer();
        private readonly Dictionary<string, TaskCompletionSource<bool>> authorizations = new Dictionary<string, TaskCompletionSource<bool>>();
        private int priorClient;
        private uint priorScope;
        private string announcedPath, announcedRevision;
        private int announcedPosition = -1;
        private DateTime lastCursor = DateTime.MinValue, lastActivity = DateTime.MinValue;
        private readonly IdeActivity ideActivity = new IdeActivity();
        private string reportedActivity;
        private int activityClient;
        private EditorOverlay active;
        private DispatcherTimer heartbeat;
        private DispatcherTimer pingAnimation;
        private bool ticking;
        private uint scope;
        internal uint Scope { get => session.IsPreview ? SessionController.PreviewScope : scope; set { if (!session.IsPreview) scope = value; } }
        internal string Root { get; set; }
        internal bool ChatFocused { get; set; }
        internal EditorOverlay Active => active;
        internal IEnumerable<RemoteDocument> Remote => remote.Viewing;
        internal IEnumerable<RemoteDocument> Versions => remote.All;
        internal IEnumerable<RemoteCursor> Cursors => cursors.Values;
        internal IEnumerable<EditorMark> Marks => marks;
        internal IReadOnlyList<PendingEdit> Pending => pending;
        internal event Action Updated;
        internal event Action Redraw;
        internal Func<RemoteDocument, Task> OpenVersion;
        internal Func<System.Windows.FrameworkElement> CreateEditorChat;
        internal Func<bool> EditorAiAvailable;
        internal event Action EditorAiChanged;
        internal void UpdateEditorAi() => EditorAiChanged?.Invoke();
        internal event Action<PendingEdit> ReviewRequested;
        private readonly Dictionary<int, (EditorMark Mark, DateTime Started)> pingFlashes = new Dictionary<int, (EditorMark, DateTime)>();
        private readonly Dictionary<(uint Scope, string Path, int Owner), EditorMark> lastPings = new Dictionary<(uint, string, int), EditorMark>();
        private DateTime pingAnimationUntil;

        internal double PingFlashSeconds(int client, RemoteDocument version)
        {
            if (!pingFlashes.TryGetValue(client, out var ping) || ping.Mark.Scope != version.Scope || ping.Mark.Path != version.Path) return 0;
            return Math.Max(0, 2.4 - (DateTime.UtcNow - ping.Started).TotalSeconds);
        }

        private void AnnouncePing(EditorMark mark)
        {
            var key = (mark.Scope, mark.Path, mark.ContextOwner);
            if (!lastPings.ContainsKey(key) && lastPings.Count >= 64)
            {
                var oldest = lastPings.Aggregate((first, second) => first.Value.ReceivedAt <= second.Value.ReceivedAt ? first : second);
                lastPings.Remove(oldest.Key);
            }
            lastPings[key] = mark;
            if (!EditorPreferences.ReducedMotion)
            {
                DateTime until = mark.ReceivedAt.AddSeconds(mark.FlashSeconds);
                if (until > pingAnimationUntil) pingAnimationUntil = until;
                pingAnimation?.Start();
            }
            EditorPreferences.Play("Ping");
            if (!session.Joined) return;
            pingFlashes[mark.Source] = (mark, DateTime.UtcNow);
            AddPingNotice(mark);
            Updated?.Invoke();
        }

        internal bool Review(PendingEdit edit)
        {
            if (ReviewRequested == null || !pending.Contains(edit)) return false;
            ReviewRequested(edit);
            return true;
        }

        private EditorCollaboration()
        {
            session.Message += Receive;
            session.Changed += SessionChanged;
        }

        internal void StartHeartbeat(Dispatcher dispatcher)
        {
            if (heartbeat != null) return;
            pingAnimation = new DispatcherTimer(DispatcherPriority.Render, dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
            pingAnimation.Tick += (_, __) =>
            {
                if (DateTime.UtcNow >= pingAnimationUntil || EditorPreferences.ReducedMotion) pingAnimation.Stop();
                Redraw?.Invoke();
            };
            heartbeat = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(300) };
            heartbeat.Tick += async (_, __) =>
            {
                WindowsPingAudio.CollectFinished();
                DateTime now = DateTime.UtcNow;
                UpdatePingNotices(now);
                if (marks.RemoveAll(mark => mark.ExpiresAt <= now) > 0) Redraw?.Invoke();
                if (ticking || !session.Joined) return;
                ticking = true;
                try { await Tick(); }
                catch (Exception error) when (error is IOException || error is TimeoutException || error is InvalidOperationException)
                { System.Diagnostics.Debug.WriteLine(error.Message); }
                finally { ticking = false; }
            };
            heartbeat.Start();
        }

        internal void StopHeartbeat()
        {
            heartbeat?.Stop();
            heartbeat = null;
            pingAnimation?.Stop();
            pingAnimation = null;
            WindowsPingAudio.Stop();
        }

        internal bool Allowed(string right) => Allowed(right, Scope);
        internal bool HasAccess => session.Joined && projectRights.ContainsKey(Scope);

        internal void Register(EditorOverlay editor) => editors.Add(editor);

        internal void Unregister(EditorOverlay editor)
        {
            editors.Remove(editor);
            if (active == editor) active = null;
            if (focused == editor)
            {
                focused = null;
                Updated?.Invoke();
            }
        }

        internal void SetActive(EditorOverlay editor)
        {
            if (focused == editor) return;
            focused = editor;
            if (!editor.IsRemote)
            {
                active = editor;
                if (editor.Document != null) lastLocalFile = editor.Document.FilePath;
            }
            if (session.IsPreview) StagePreviewEditor();
            Updated?.Invoke();
        }

        internal string Identity(ITextDocument document)
        {
            if (!session.IsPreview) return DocumentRevision.Relative(Root, document?.FilePath);
            if (document == null) return null;
            string path = "preview/" + Path.GetFileName(document.FilePath).ToLowerInvariant();
            return DocumentRevision.IsRelative(path) ? path : null;
        }
        internal ITextDocument Local(string path)
        {
            for (int i = 0; i < editors.Count; i++)
            {
                var candidate = editors[i];
                if (!candidate.IsRemote && candidate.Path == path) return candidate.Document;
            }
            return null;
        }

        internal async Task Tick()
        {
            if (session.IsPreview || !session.Joined || session.ClientId == 0) return;
            string activity = ideActivity.Read(ChatFocused);
            DateTime now = DateTime.UtcNow;
            if (activityClient != session.ClientId || reportedActivity != activity || now - lastActivity >= TimeSpan.FromSeconds(5))
            {
                int client = session.ClientId;
                await session.Send("activity.update", "server", new JObject { ["state"] = activity });
                activityClient = client;
                reportedActivity = activity;
                lastActivity = now;
            }
            uint[] scopes = session.ProjectScopes;
            for (int i = 0; i < scopes.Length; i++)
            {
                uint scope = scopes[i];
                if (!requestedAccess.Contains(scope))
                {
                    await Send("access", "server", new JObject(), scope: scope);
                    requestedAccess.Add(scope);
                }
            }
            await PublishPersonalRights(scopes, now);
            ReadFollowTarget();
            await PublishEditor();
            UpdateFollowing();
        }

        internal async Task PublishEditor()
        {
            if (session.IsPreview || publishingEditor || !session.Joined || DateTime.UtcNow - lastCursor < TimeSpan.FromMilliseconds(110)) return;
            publishingEditor = true;
            try { await PublishFocusedEditor(); }
            finally { publishingEditor = false; }
        }

        private async Task PublishFocusedEditor()
        {
            var editor = focused;
            string contextPath = editor?.Path;
            string contextRevision = contextPath == null ? null : editor.SharedVersion?.Revision ?? editor.Revision;
            await PublishContext(editor, contextPath, contextRevision);
            if (!Allowed("read") || focused != editor || editor?.View.IsClosed == true) return;
            if (editor?.IsRemote == true) editor = null;
            string path = editor?.Path;
            string revision = path == null ? null : editor.Revision;
            if (revision == null) path = null;
            if (announcedPath != path || announcedRevision != revision || DateTime.UtcNow - lastAnnouncement >= TimeSpan.FromSeconds(4))
            {
                announcedPath = path;
                announcedRevision = revision;
                announcedPosition = -1;
                var activityData = path == null ? new JObject() : Reference(path, revision);
                if (path != null) activityData["locked"] = IsLocked(path);
                await Send("activity", "others", activityData);
                lastAnnouncement = DateTime.UtcNow;
            }
            if (path == null || editor.View.IsClosed || !editor.View.HasAggregateFocus || revision != editor.Revision) return;
            int position = editor.View.Caret.Position.BufferPosition.Position;
            if (announcedPosition == position) return;
            announcedPosition = position;
            lastCursor = DateTime.UtcNow;
            var data = Reference(path, revision);
            data["position"] = position;
            await Send("cursor", "others", data);
        }

        internal Task ChangeRight(string key, bool enabled, uint scope) =>
            Send("permissions", "server", new JObject { ["key"] = key, ["enabled"] = enabled }, scope: scope);

        internal async Task Follow(int client, string path = null)
        {
            StopFollowing();
            RemoteDocument version = remote.Find(client, path);
            if (!CanRead(version))
            {
                if (!session.ProjectScopes.Any(HasProjectAccess) || version != null && !HasProjectAccess(version.Scope))
                    throw new ScriptAccessException("Project access is required to follow this teammate's script.");
                if (version != null || !session.ProjectScopes.Any(scope => Allowed("read", scope)))
                    throw new ScriptAccessException("Ask the host to enable Read / View under Session > Project File Access.", needsSetup: false);
                throw new ScriptAccessException("No script is available yet. Ask your teammate to join with the same project grant and open a script in their workspace.", needsSetup: false);
            }
            CancelFollow();
            if (version.Text != null) { await Show(version); return; }
            previewRequest = (client, version.Path, version.Revision);
            var result = new TaskCompletionSource<RemoteDocument>(TaskCreationOptions.RunContinuationsAsynchronously);
            previewResult = result;
            if (requests.Count >= 64) requests.Clear();
            requests[client] = (version.Path, version.Revision);
            try
            {
                await Send("request", "target", Reference(version.Path, version.Revision), client, version.Scope);
                if (await Task.WhenAny(result.Task, Task.Delay(5000)) != result.Task)
                    throw new TimeoutException("The script changed or the teammate did not respond. Select their current tab to try again.");
                version = await result.Task;
                if (version != null && previewResult == result) await Show(version);
            }
            finally
            {
                if (previewResult == result) CancelFollow();
            }
        }

        private Task Show(RemoteDocument version) => OpenVersion?.Invoke(version) ??
            throw new InvalidOperationException("Open the Code Together panel to initialize script collaboration.");

        internal void CancelFollow()
        {
            previewResult?.TrySetResult(null);
            previewResult = null;
            previewRequest = null;
        }

        internal void CommitMark(EditorMark mark)
        {
            if (mark.IsHighlight) { CommitHighlight(mark); return; }
            AddMark(mark);
            if (mark.Kind != "Ping") annotationHistory.Record(HistoryPath(mark.Scope, mark.Path, mark.ContextOwner), mark.Revision, Array.Empty<EditorMark>(), new[] { mark });
        }

        internal void UndoMark(uint scope, string path, string revision, bool redo, int contextOwner)
        {
            if (!annotationHistory.Take(HistoryPath(scope, path, contextOwner), revision, redo, out EditorMark[] removed, out EditorMark[] added)) return;
            for (int i = 0; i < removed.Length; i++)
            {
                int index = marks.IndexOf(removed[i]);
                if (index >= 0) RemoveMark(index);
            }
            for (int i = 0; i < added.Length; i++)
                if (!marks.Contains(added[i]) && added[i].ExpiresAt > DateTime.UtcNow) AddMark(added[i], announce: false);
        }

        internal EditorMark[] CaptureDrawings(uint scope, string path, string revision, int contextOwner) => marks.Where(mark => IsOwnMark(mark, scope, path, revision, contextOwner)).ToArray();

        internal void FinishErasure(uint scope, string path, string revision, int generation, EditorMark[] before, int contextOwner)
        {
            if (generation != AnnotationGeneration) return;
            EditorMark[] after = CaptureDrawings(scope, path, revision, contextOwner);
            annotationHistory.Record(HistoryPath(scope, path, contextOwner), revision, before.Except(after).ToArray(), after.Except(before).ToArray());
        }

        private void AddMark(EditorMark mark, bool announce = true)
        {
            if (marks.Count >= 256) marks.RemoveAt(0);
            marks.Add(mark);
            if (mark.Kind == "Ping" && announce) AnnouncePing(mark);
            Redraw?.Invoke();
            PublishMark(mark, announce);
        }

        private void PublishMark(EditorMark mark, bool announce = true)
        {
            string right = AnnotationRight(mark.Kind);
            if (right == null || !Allowed("read", mark.Scope) || !Allowed(right, mark.Scope)) return;
            var data = Reference(mark.Path, mark.Revision);
            data["id"] = mark.Id;
            data["kind"] = mark.Kind;
            data["positions"] = new JArray(mark.Positions);
            if (mark.ContextOwner != 0) data["owner"] = mark.ContextOwner;
            if (!announce && mark.Kind == "Ping") data["silent"] = true;
            data["created"] = new DateTimeOffset(mark.CreatedAt).ToUnixTimeMilliseconds();
            if (mark.ExpiresAt != DateTime.MaxValue)
                data["remaining"] = Math.Max(0, (mark.ExpiresAt - DateTime.UtcNow).TotalSeconds);
            if (mark.Points != null)
            {
                var points = new JArray();
                for (int i = 0; i < mark.Points.Length; i++)
                {
                    OverlayPoint point = mark.Points[i];
                    points.Add(new JArray(point.Anchor, point.X, point.Y));
                }
                data["points"] = points;
            }
            _ = SendQuiet("mark", data, mark.Scope);
        }

        internal bool Erase(uint scope, string path, string revision, Predicate<EditorMark> hit, int contextOwner)
        {
            int i = marks.FindLastIndex(mark => IsOwnMark(mark, scope, path, revision, contextOwner) && hit(mark));
            if (i < 0) return false;
            RemoveMark(i);
            return true;
        }

        internal void DeleteDrawings(uint scope, string path, string revision, int contextOwner)
        {
            EditorMark[] removed = CaptureDrawings(scope, path, revision, contextOwner);
            for (int i = marks.Count - 1; i >= 0; i--)
                if (IsOwnMark(marks[i], scope, path, revision, contextOwner)) RemoveMark(i);
            annotationHistory.Record(HistoryPath(scope, path, contextOwner), revision, removed, Array.Empty<EditorMark>());
        }

        internal void CutDrawing(uint scope, string path, string revision, Func<OverlayPoint, OverlayPoint, bool> intersects, int contextOwner)
        {
            int limit = marks.Count;
            for (int i = limit - 1; i >= 0; i--)
            {
                if (i >= marks.Count) continue;
                EditorMark mark = marks[i];
                if (!IsOwnMark(mark, scope, path, revision, contextOwner) || mark.Kind != "Draw" || mark.Points == null) continue;
                OverlayPoint[] points = mark.Points;
                int start = 0;
                List<EditorMark> remainder = null;
                for (int j = 0; j < points.Length; j++)
                {
                    if (!intersects(points[Math.Max(0, j - 1)], points[j])) continue;
                    if (remainder == null) remainder = new List<EditorMark>();
                    Preserve(start, j);
                    start = j + 1;
                }
                if (remainder == null) continue;
                Preserve(start, points.Length);
                RemoveMark(i);
                for (int j = 0; j < remainder.Count; j++) AddMark(remainder[j]);
                return;

                void Preserve(int from, int to)
                {
                    if (to <= from) return;
                    var kept = new OverlayPoint[to - from];
                    var anchors = new int[kept.Length];
                    Array.Copy(points, from, kept, 0, kept.Length);
                    for (int j = 0; j < kept.Length; j++) anchors[j] = kept[j].Anchor;
                    remainder.Add(new EditorMark(mark.Source, path, revision, "Draw", Guid.NewGuid().ToString("N"), anchors, kept, scope, contextOwner: mark.ContextOwner));
                }
            }
        }

        private bool IsOwnMark(EditorMark mark, uint scope, string path, string revision, int contextOwner) =>
            mark.ContextOwner == contextOwner && mark.Source == session.ClientId && mark.Matches(scope, path, revision);

        private void RemoveMark(int i)
        {
            if (i < 0) return;
            EditorMark mark = marks[i];
            var data = Reference(mark.Path, mark.Revision);
            data["id"] = mark.Id;
            marks.RemoveAt(i);
            if (mark.Kind == "Ping" && pingFlashes.TryGetValue(mark.Source, out var ping) && ping.Mark.Id == mark.Id)
            {
                pingFlashes.Remove(mark.Source);
                Updated?.Invoke();
            }
            Redraw?.Invoke();
            if (Allowed("read", mark.Scope)) _ = SendQuiet("erase", data, mark.Scope);
        }

        private async Task SendQuiet(string kind, JObject data, uint scope)
        {
            try { await Send(kind, "others", data, scope: scope); }
            catch (Exception error) when (error is IOException || error is InvalidOperationException || error is TimeoutException)
            { System.Diagnostics.Debug.WriteLine(error.Message); }
        }

        internal bool IsLocked(string path) => path != null && (session.IsPreview ? previewLocks.Contains(path) : Root != null && File.Exists(LockPath(path)));

        internal void ToggleLock(string path)
        {
            if (path == null) return;
            if (session.IsPreview)
            {
                if (!previewLocks.Add(path)) previewLocks.Remove(path);
                Updated?.Invoke();
                Redraw?.Invoke();
                return;
            }
            string file = LockPath(path);
            if (File.Exists(file)) File.Delete(file);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                using (File.Open(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) { }
            }
            if (HasProjectAccess(Scope) && projectRights[Scope]["draw"] != null && Allowed("read", Scope))
                _ = SendQuiet("script-lock", new JObject { ["path"] = path, ["locked"] = IsLocked(path) }, Scope);
            Updated?.Invoke();
            Redraw?.Invoke();
        }

        private string LockPath(string path) => Path.Combine(SharedFiles.LocalData, "BlueTeamGames", "CodeTogether", "VisualStudio", "locks",
            DocumentRevision.Hash(Path.GetFullPath(Root).TrimEnd('\\').ToLowerInvariant() + "\n" + path) + ".lock");

        internal const int SuggestionTitleLimit = 80;

        internal static string DefaultSuggestionTitle(string name) => name + "'s Suggestion";

        private static string SuggestionTitle(string title)
        {
            string value = title?.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return string.IsNullOrEmpty(value) ? null : value.Substring(0, Math.Min(value.Length, SuggestionTitleLimit));
        }

        internal string LocalSuggestionTitle => DefaultSuggestionTitle((string)session.Settings["name"] ?? Participant(session.ClientId));

        internal string SuggestionTitle(PendingEdit edit) => edit.Title ?? DefaultSuggestionTitle(Participant(edit.Source));

        internal async Task Propose(RemoteDocument version, int start, int length, string replacement, bool sync, string title = null)
        {
            if (sync ? !CanEdit(version) || !Allowed("sync", version.Scope) || version.Scope != Scope : !CanSuggest(version))
                throw new ScriptAccessException(sync
                    ? "File sync requires a shared project, an unlocked script, and the host's file sync permission."
                    : "Ask your teammate to allow suggestions for this script and check the session's Suggestions permission.",
                    needsSetup: version == null || !HasProjectAccess(version.Scope));
            if (version.Text == null || start < 0 || start > version.Text.Length || length < 0 || length > version.Text.Length - start ||
                replacement == null || replacement.Length > 131072) throw new InvalidOperationException("Choose a valid range or a smaller script.");
            if (remote.Find(version.Source, version.Path) != version)
                throw new InvalidOperationException("The teammate has moved to another script version.");
            var data = Reference(version.Path, version.Revision);
            data["start"] = start;
            data["before"] = version.Text.Substring(start, length);
            data["after"] = replacement;
            if (!sync) data["title"] = SuggestionTitle(title) ?? LocalSuggestionTitle;
            await SendPayload(sync ? "sync" : "suggestion", data, version.Source, version.Scope);
        }

        internal async Task<string> Accept(PendingEdit offer, ITextUndoHistoryRegistry undo)
        {
            if (!pending.Contains(offer)) return "The suggestion is no longer available.";
            if (IsLocked(offer.Path)) return "The local script is locked.";
            if (!CanAcceptOffer(offer)) return "Script permissions do not allow this edit.";
            string nonce = Guid.NewGuid().ToString("N");
            var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            authorizations.Add(nonce, result);
            try
            {
                await Send("authorize", "server", new JObject { ["source"] = offer.Source, ["kind"] = offer.Sync ? "sync" : "suggestion", ["nonce"] = nonce });
                if (await Task.WhenAny(result.Task, Task.Delay(3000)) != result.Task || !await result.Task)
                    return "The host did not authorize this edit.";
                return Apply(offer, undo);
            }
            finally { authorizations.Remove(nonce); }
        }

        private string Apply(PendingEdit offer, ITextUndoHistoryRegistry undo)
        {
            if (!pending.Contains(offer)) return "The suggestion is no longer available.";
            if (!session.Participants.Any(user => ((JArray)user["clients"]).Any(client => (int?)client["clientId"] == offer.Source)))
                return "The developer who sent this change has left the session.";
            ITextDocument document = Local(offer.Path);
            if (document == null) return "Open the local script before applying this change.";
            ITextBuffer buffer = document.TextBuffer;
            ITextSnapshot snapshot = buffer.CurrentSnapshot;
            string current = snapshot.GetText();
            string blocker = DocumentRevision.ApplyBlocker(DocumentRevision.Hash(current), IsLocked(offer.Path), CanAcceptOffer(offer),
                Allowed("sync"), document.IsDirty, offer, current);
            if (blocker != null) return blocker;
            var history = undo.RegisterHistory(buffer);
            using (var transaction = history.CreateTransaction(offer.Sync ? "Code Together File Sync" : "Code Together Suggestion"))
            using (var edit = buffer.CreateEdit())
            {
                if (edit.Snapshot != snapshot || !edit.Replace(offer.Start, offer.Before.Length, offer.After))
                    return "The range changed or is read-only.";
                edit.Apply();
                if (edit.Canceled || edit.HasFailedChanges) return "Visual Studio rejected the edit.";
                transaction.Complete();
            }
            Reject(offer);
            return null;
        }

        private bool CanAcceptOffer(PendingEdit offer) => offer.Sync
            ? Allowed("write") && EditorPreferences.ScriptPermission("write") && Allowed("sync")
            : Allowed("suggest") && EditorPreferences.ScriptPermission("suggest");

        internal void Reject(PendingEdit edit)
        {
            pending.Remove(edit);
            Updated?.Invoke();
            Redraw?.Invoke();
        }

        internal string AiContext()
        {
            var editor = focused ?? active;
            if (editor?.Path == null || editor.View.IsClosed || editor.IsRemote && !CanRead(editor.SharedVersion)) return null;
            uint scope = editor.SharedVersion?.Scope ?? Scope;
            string path = editor.Path, revision = editor.Revision;
            var snapshot = editor.View.TextSnapshot;
            var selected = editor.View.Selection.StreamSelectionSpan.SnapshotSpan;
            int center = selected.Start.Position;
            int start = Math.Max(0, center - 800);
            var context = new StringBuilder().Append(path).Append(" @ ").Append(revision);
            bool canRead = Allowed("read", scope);
            DateTime now = DateTime.UtcNow;
            lastPings.TryGetValue((scope, path, 0), out var last);
            int owner = editor.SharedVersion?.Source ?? session.ClientId;
            if (lastPings.TryGetValue((scope, path, owner), out var specific) && (last == null || specific.ReceivedAt > last.ReceivedAt))
                last = specific;
            if (last != null && CanShowMark(last, editor.SharedVersion) && (canRead || last.Source == session.ClientId))
                context.Append("\nLast ping: ").Append(DescribeMark(last, last.Revision == revision ? snapshot : null));
            AppendMarks("Ping", "Active ping", 3);
            AppendMarks("Highlight", "Highlight", 4);
            AppendMarks("Draw", "Drawing", 4);
            context.Append("\nSelection: ").Append(selected.Snapshot.GetText(selected.Start.Position, Math.Min(400, selected.Length)))
                .Append("\nDocument excerpt:\n").Append(snapshot.GetText(start, Math.Min(1600, snapshot.Length - start)));
            return context.ToString();

            void AppendMarks(string kind, string label, int limit)
            {
                for (int i = marks.Count - 1; i >= 0 && limit > 0; i--)
                {
                    var mark = marks[i];
                    if (mark.Kind != kind || !mark.Matches(scope, path, revision) || mark.ExpiresAt <= now ||
                        !CanShowMark(mark, editor.SharedVersion) || !canRead && mark.Source != session.ClientId) continue;
                    context.Append('\n').Append(label).Append(": ").Append(DescribeMark(mark, snapshot));
                    limit--;
                }
            }
        }

        private static string DescribeMark(EditorMark mark, ITextSnapshot snapshot)
        {
            int anchor = mark.Positions[0];
            if (snapshot == null || anchor > snapshot.Length) return "at character " + anchor + " in an earlier revision";
            var line = snapshot.GetLineFromPosition(anchor);
            string position = "line " + (line.LineNumber + 1) + ", column " + (anchor - line.Start.Position + 1);
            if (mark.Kind == "Ping" && mark.Points != null)
                return position + " (overlay offset " + mark.Points[0].X / OverlayPoint.UnitsPerDip + ", " + mark.Points[0].Y / OverlayPoint.UnitsPerDip + " dips)";
            if (mark.IsHighlight)
            {
                var range = mark.Range;
                int length = Math.Min(120, Math.Min(snapshot.Length, range.End) - range.Start);
                if (length > 0)
                {
                    var first = snapshot.GetLineFromPosition(range.Start);
                    return "line " + (first.LineNumber + 1) + ", column " + (range.Start - first.Start.Position + 1) +
                        ", highlighted text: " + snapshot.GetText(range.Start, length);
                }
            }
            if (mark.Kind == "Draw")
            {
                int low = Math.Min(snapshot.Length, mark.Positions.Min()), high = Math.Min(snapshot.Length, mark.Positions.Max());
                return "lines " + (snapshot.GetLineNumberFromPosition(low) + 1) + "–" + (snapshot.GetLineNumberFromPosition(high) + 1);
            }
            return position;
        }

        private async void Receive(JObject message)
        {
            try { await ReceiveMessage(message); }
            catch (Exception error) when (error is ArgumentException || error is FormatException || error is InvalidCastException || error is OverflowException ||
                error is IOException || error is TimeoutException || error is InvalidOperationException)
            { System.Diagnostics.Debug.WriteLine("Invalid collaboration message: " + error.Message); }
        }

        private async Task ReceiveMessage(JObject message)
        {
            string fullType = (string)message["type"];
            uint scope = (uint?)message["scopeId"] ?? 0;
            if (fullType == null || !fullType.StartsWith(Prefix, StringComparison.Ordinal) || scope == 0 || !session.ProjectScopes.Contains(scope)) return;
            string type = fullType.Substring(Prefix.Length);
            if (!(message["data"] is JObject data)) return;
            int source = (int?)message["sourceClientId"] ?? 0;
            if (type == "authorization" && source == 0 && scope == Scope)
            {
                string nonce = (string)data["nonce"];
                if (nonce != null && authorizations.TryGetValue(nonce, out var result))
                    result.TrySetResult((bool?)data["permitted"] == true);
                return;
            }
            if (type == "access" && source == 0)
            {
                projectRights[scope] = data;
                nextPolicyAnnouncement = DateTime.MinValue;
                if (scope == Scope) announcedPath = announcedRevision = null;
                if (!Allowed("read", scope)) ForgetProject(scope);
                Updated?.Invoke();
                return;
            }
            if (source <= 0 || source == session.ClientId || !Allowed("read", scope)) return;
            if (type == "script-policy")
            {
                for (int i = 0; i < PersonalRights.Length; i++)
                    if (data[PersonalRights[i]]?.Type != JTokenType.Boolean) return;
                var key = (scope, source);
                if (!personalRights.TryGetValue(key, out var previous) || !JToken.DeepEquals(previous, data))
                {
                    personalRights[key] = data;
                    Updated?.Invoke();
                    Redraw?.Invoke();
                }
                return;
            }
            if (type == "script-lock") { ReadRemoteLock(scope, source, (string)data["path"], data["locked"]); return; }
            if (type == "context") { ReadContext(scope, source, data); return; }
            if (type == "inspect-request") { await ServeInspection(scope, source, data); return; }
            if (type == "inspect-result") { ReadInspection(scope, source, data); return; }
            if (type == "edit-result")
            {
                string nonce = (string)data["nonce"];
                if (nonce != null && draftRequests.TryGetValue(nonce, out var request) && request.Owner == source && request.Scope == scope)
                    request.Result.TrySetResult((string)data["error"]);
                return;
            }
            if (scope != Scope && type != "activity" && type != "version" && type != "mark" && type != "erase" && type != "cursor") return;
            if (type == "version" || type == "suggestion" || type == "sync" || type == "edit")
            {
                if (type == "version" && !requests.ContainsKey(source)) return;
                if (type == "suggestion" && (!Allowed("suggest") || !EditorPreferences.ScriptPermission("suggest")) ||
                    type == "sync" && (!Allowed("sync") || !Allowed("write") || !EditorPreferences.ScriptPermission("write"))) return;
                data = transfers.Receive(source, type, data);
                if (data == null) return;
            }
            string path = (string)data["path"], revision = (string)data["revision"];
            if (type == "activity" && path == null)
            {
                if (remote.StopViewing(source)) Updated?.Invoke();
                if (cursors.Remove(source)) Redraw?.Invoke();
                return;
            }
            if (!DocumentRevision.IsRelative(path) || revision == null || revision.Length != 64 || !revision.All(ValidHex)) return;
            switch (type)
            {
                case "activity":
                    ReadRemoteLock(scope, source, path, data["locked"]);
                    if (remote.Advertise(source, path, revision, scope)) Updated?.Invoke();
                    break;
                case "request":
                    ITextDocument document = Local(path);
                    if (document?.TextBuffer.CurrentSnapshot.Length > 131072 || document == null) return;
                    string text = document.TextBuffer.CurrentSnapshot.GetText();
                    if (DocumentRevision.Hash(text) != revision) return;
                    var response = Reference(path, revision);
                    response["text"] = text;
                    response["locked"] = IsLocked(path);
                    try { await SendPayload("version", response, source, scope); }
                    catch (Exception error) when (error is IOException || error is TimeoutException || error is InvalidOperationException) { System.Diagnostics.Debug.WriteLine(error.Message); }
                    break;
                case "version":
                    if (!requests.TryGetValue(source, out var wanted) || wanted.Path != path || wanted.Revision != revision) return;
                    requests.Remove(source);
                    string content = (string)data["text"];
                    if (content == null || content.Length > 131072 || DocumentRevision.Hash(content) != revision) return;
                    if (remote.Find(source, path)?.Scope != scope) return;
                    var version = remote.Store(source, path, revision, content);
                    ReadRemoteLock(scope, source, path, data["locked"]);
                    if (version != null && previewRequest == (source, path, revision))
                    {
                        previewResult?.TrySetResult(version);
                    }
                    break;
                case "edit":
                    if (Allowed("write", scope)) await ReceiveDraft(scope, source, path, revision, data);
                    break;
                case "cursor":
                    int position = (int?)data["position"] ?? -1;
                    if (position < 0 || position > 131072) return;
                    cursors[source] = new RemoteCursor(source, path, revision, position, scope);
                    Redraw?.Invoke();
                    break;
                case "mark":
                    string kind = (string)data["kind"], id = (string)data["id"];
                    string right = AnnotationRight(kind);
                    int owner = (int?)data["owner"] ?? 0;
                    if (!Allowed(right ?? "", scope) || owner == session.ClientId && !EditorPreferences.ScriptPermission(right)) return;
                    if (owner != 0 && owner != session.ClientId && !IsPresent(owner)) return;
                    if (kind != "Draw" && kind != "Highlight" && kind != "Ping" || !Guid.TryParse(id, out _) ||
                        !(data["positions"] is JArray points) || points.Count < 1 || points.Count > 256) return;
                    var offsets = new int[points.Count];
                    for (int i = 0; i < offsets.Length; i++)
                    {
                        if (points[i].Type != JTokenType.Integer || (long)points[i] < 0 || (long)points[i] > 131072) return;
                        offsets[i] = (int)points[i];
                    }
                    if (kind == "Highlight" && (offsets.Length != 2 || offsets[0] == offsets[1]) || kind == "Ping" && offsets.Length != 1) return;
                    OverlayPoint[] overlay = null;
                    if (data["points"] is JToken overlayData && (kind == "Highlight" || !OverlayPoint.TryRead(overlayData, kind == "Ping", out overlay))) return;
                    DateTime now = DateTime.UtcNow;
                    long time = (long?)data["created"] ?? 0;
                    DateTime created = time > 0 && time <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds()
                        ? DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime : now;
                    double? remaining = (double?)data["remaining"];
                    if (remaining.HasValue && (double.IsNaN(remaining.Value) || remaining <= 0)) return;
                    DateTime? expiration = remaining.HasValue ? now.AddSeconds(Math.Min(600, remaining.Value)) :
                        kind == "Highlight" ? DateTime.MaxValue : (DateTime?)null;
                    var mark = new EditorMark(source, path, revision, kind, id, offsets, overlay, scope, created, expiration, owner);
                    int existing = marks.FindIndex(item => item.Source == source && item.Scope == scope && item.Path == path && item.Id == id && item.Kind == kind);
                    if (existing >= 0) marks[existing] = mark;
                    else
                    {
                        if (marks.Count >= 256) marks.RemoveAt(0);
                        marks.Add(mark);
                        if (kind == "Ping" && (bool?)data["silent"] != true &&
                            (owner != 0 || EditorPreferences.ScriptPermission("ping") || focused?.IsRemote == true)) AnnouncePing(mark);
                    }
                    Redraw?.Invoke();
                    break;
                case "erase":
                    string erased = (string)data["id"];
                    marks.RemoveAll(mark => mark.Source == source && mark.Scope == scope && mark.Path == path && mark.Id == erased &&
                        (mark.IsHighlight || mark.Revision == revision));
                    if (pingFlashes.TryGetValue(source, out var flashed) && flashed.Mark.Id == erased && flashed.Mark.Matches(scope, path, revision))
                    {
                        pingFlashes.Remove(source);
                        Updated?.Invoke();
                    }
                    Redraw?.Invoke();
                    break;
                case "suggestion":
                case "sync":
                    JToken offset = data["start"];
                    if (offset?.Type != JTokenType.Integer || (long)offset < 0 || (long)offset > 131072) return;
                    string before = (string)data["before"], after = (string)data["after"];
                    if (before == null || after == null || before.Length > 131072 || after.Length > 131072 || pending.Count >= 100) return;
                    pending.Add(new PendingEdit { Path = path, Revision = revision, Before = before, After = after, Start = (int)offset, Source = source, Sync = type == "sync", Title = type == "suggestion" && data["title"]?.Type == JTokenType.String ? SuggestionTitle((string)data["title"]) : null });
                    Redraw?.Invoke();
                    Updated?.Invoke();
                    break;
            }
        }

        private JObject priorSessionRules;
        private string priorRole;

        private void SessionChanged()
        {
            string role = (string)session.Moderation["role"];
            if (priorRole != role || !JToken.DeepEquals(priorSessionRules, session.SessionScriptRules))
            {
                priorRole = role;
                priorSessionRules = session.SessionScriptRules;
                Updated?.Invoke();
            }
            if (priorClient != session.ClientId || priorScope != Scope || !session.Joined && priorClient != 0)
            {
                if (priorClient != session.ClientId) SetFollowTarget(0);
                priorClient = session.ClientId;
                activityClient = 0;
                priorScope = Scope;
                requestedAccess.Clear();
                projectRights.Clear();
                announcedContext = default;
                announcedPath = announcedRevision = null;
                announcedPosition = -1;
                ClearRemote();
                Updated?.Invoke();
            }
            if (ReferenceEquals(participantSnapshot, session.Participants)) return;
            participantSnapshot = session.Participants;
            var clients = new HashSet<int>(session.Participants.SelectMany(user => ((JArray)user["clients"]).Select(client => (int)client["clientId"])));
            if (session.Participants.Count == 0) return;
            int[] disconnected = remote.Clients.Concat(contexts.Keys).Distinct().Where(id => !clients.Contains(id)).ToArray();
            var departedPolicies = personalRights.Keys.Where(key => !clients.Contains(key.Client)).ToArray();
            var departedLocks = remoteLocks.Keys.Where(key => !clients.Contains(key.Client)).ToArray();
            for (int i = 0; i < departedPolicies.Length; i++) personalRights.Remove(departedPolicies[i]);
            for (int i = 0; i < departedLocks.Length; i++) remoteLocks.Remove(departedLocks[i]);
            for (int i = 0; i < disconnected.Length; i++)
            {
                remote.RemoveClient(disconnected[i]);
                contexts.Remove(disconnected[i]);
                pingFlashes.Remove(disconnected[i]);
                requests.Remove(disconnected[i]);
                cursors.Remove(disconnected[i]);
            }
            Updated?.Invoke();
            if (disconnected.Length != 0) Redraw?.Invoke();
        }

        private void ClearRemote()
        {
            remote.Clear();
            inspectionRequest.Result?.TrySetCanceled();
            inspectionRequest = default;
            personalRights.Clear();
            remoteLocks.Clear();
            nextPolicyAnnouncement = DateTime.MinValue;
            contexts.Clear();
            pingFlashes.Clear();
            lastPings.Clear();
            pingNotices.Clear();
            pingHistory.Clear();
            newestPing = null;
            using (var drafts = draftRequests.Values.GetEnumerator())
                while (drafts.MoveNext()) drafts.Current.Result.TrySetResult("The session connection changed.");
            CancelFollow();
            requests.Clear();
            transfers.Clear();
            using (var values = authorizations.Values.GetEnumerator())
                while (values.MoveNext()) values.Current.TrySetResult(false);
            cursors.Clear();
            marks.Clear();
            annotationHistory.Clear();
            AnnotationGeneration++;
            pending.Clear();
            Redraw?.Invoke();
        }

        internal string Participant(int client)
        {
            var user = session.Participants.FirstOrDefault(item => ((JArray)item["clients"]).Any(app => (int?)app["clientId"] == client));
            return (string)user?["username"] ?? "Participant";
        }

        internal string Color(int client)
        {
            if (client == session.ClientId)
            {
                if (session.Joined && session.UserId != 0)
                {
                    for (int i = 0; i < session.Participants.Count; i++)
                    {
                        JToken person = session.Participants[i];
                        if ((int?)person["userId"] == session.UserId && (string)person["color"] is string color) return color;
                    }
                }
                return EditorPalette.FavoriteColor((string)session.Settings["favorite"]);
            }
            var user = session.Participants.FirstOrDefault(item => ((JArray)item["clients"]).Any(app => (int?)app["clientId"] == client));
            return (string)user?["color"] ?? EditorPalette.DefaultColor;
        }

        private async Task SendPayload(string type, JObject data, int target, uint? scope = null)
        {
            using (var parts = DocumentTransfer.Parts(data).GetEnumerator())
                while (parts.MoveNext()) await Send(type, "target", parts.Current, target, scope);
        }

        private Task<JToken> Send(string type, string route, JObject data, int? target = null, uint? scope = null) => session.Send(Prefix + type, route, data, target, scope ?? Scope);
        private static JObject Reference(string path, string revision) => new JObject { ["path"] = path, ["revision"] = revision };
        private static string HistoryPath(uint scope, string path, int contextOwner) => scope + ":" + contextOwner + ":" + path;
        private static bool ValidHex(char character) => character >= '0' && character <= '9' || character >= 'a' && character <= 'f';
    }

    internal sealed class RemoteCursor
    {
        internal int Source { get; }
        internal string Path { get; }
        internal string Revision { get; }
        internal int Position { get; }
        internal uint Scope { get; }
        internal RemoteCursor(int source, string path, string revision, int position, uint scope)
        { Source = source; Path = path; Revision = revision; Position = position; Scope = scope; }
    }

    internal sealed class EditorMark
    {
        internal int Source { get; }
        internal string Path { get; }
        internal string Revision { get; }
        internal string Kind { get; }
        internal string Id { get; }
        internal int[] Positions { get; }
        internal OverlayPoint[] Points { get; }
        internal DateTime ExpiresAt { get; }
        internal DateTime CreatedAt { get; }
        internal DateTime ReceivedAt { get; } = DateTime.UtcNow;
        internal double FlashSeconds => Math.Min(1.75, Math.Max(0, (ExpiresAt - ReceivedAt).TotalSeconds * 0.5));
        internal uint Scope { get; }
        internal int ContextOwner { get; }
        internal bool IsHighlight => Kind == "Highlight";
        internal HighlightRange Range => new HighlightRange(Positions[0], Positions[1]);
        internal bool Matches(uint scope, string path, string revision) => Scope == scope && Path == path && Revision == revision;
        internal EditorMark Fragment(int start, int end) => new EditorMark(Source, Path, Revision, Kind, Guid.NewGuid().ToString("N"),
            new[] { start, end }, scope: Scope, createdAt: CreatedAt, expiresAt: ExpiresAt, contextOwner: ContextOwner);

        internal EditorMark(int source, string path, string revision, string kind, string id, int[] positions, OverlayPoint[] points = null, uint scope = 0,
            DateTime? createdAt = null, DateTime? expiresAt = null, int contextOwner = 0)
        {
            Source = source; Path = path; Revision = revision; Kind = kind; Id = id; Positions = positions; Points = points; Scope = scope;
            ContextOwner = contextOwner;
            CreatedAt = createdAt ?? DateTime.UtcNow;
            double duration = kind == "Ping" ? EditorPreferences.PingSeconds : kind == "Highlight" ? EditorPreferences.HighlightSeconds : 0;
            ExpiresAt = expiresAt ?? (duration > 0 ? DateTime.UtcNow.AddSeconds(duration) : DateTime.MaxValue);
        }
    }
}







using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.Text;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorCollaboration
    {
        private readonly HashSet<string> previewLocks = new HashSet<string>();
        private string stagedPath, stagedRevision;
        private AnnotationHistory<EditorMark> savedAnnotationHistory;
        private EditorMark[] savedMarks;

        internal void PreserveEditorBeforePreview()
        {
            savedMarks = marks.ToArray();
            savedAnnotationHistory = annotationHistory;
            annotationHistory = new AnnotationHistory<EditorMark>();
        }

        internal void RestoreEditorAfterPreview()
        {
            if (savedAnnotationHistory == null) return;
            marks.AddRange(savedMarks);
            annotationHistory = savedAnnotationHistory;
            savedMarks = null;
            savedAnnotationHistory = null;
            Redraw?.Invoke();
        }

        internal void ApplyPreviewEditor()
        {
            ClearPreviewEditor();
            if (session.Joined)
                projectRights[Scope] = new JObject { ["read"] = true, ["draw"] = true, ["highlight"] = true, ["ping"] = true, ["suggest"] = true, ["write"] = false, ["sync"] = false };
            StagePreviewEditor();
        }

        internal void ClearPreviewEditor()
        {
            if (session.IsPreview) active?.SetPreviewCursor(null);
            stagedPath = stagedRevision = null;
            previewLocks.Clear();
            projectRights.Remove(SessionController.PreviewScope);
            ClearRemote();
            Updated?.Invoke();
        }

        internal void StagePreviewEditor(bool force = false)
        {
            if (!session.IsPreview || !session.Joined || !session.PreviewEditorActivity || session.Participants.Count < 2) return;
            var editor = active;
            string path = editor?.Path, revision = editor?.Revision;
            if (path == null || revision == null || editor.View.IsClosed || !force && stagedPath == path && stagedRevision == revision) return;
            stagedPath = path;
            stagedRevision = revision;
            remote.Clear();
            contexts.Clear();
            cursors.Clear();
            marks.RemoveAll(mark => mark.Source != session.ClientId);
            pending.Clear();
            var snapshot = editor.View.TextSnapshot;
            int top = editor.View.InLayout || editor.View.TextViewLines?.Count <= 0 ? 0 :
                editor.View.TextViewLines?.FirstVisibleLine.Start.GetContainingLine().LineNumber ?? 0;
            top = Math.Min(top, snapshot.LineCount - 1);
            string text = snapshot.GetText();
            for (int i = 1; i < session.Participants.Count; i++)
            {
                int source = i + 1;
                var line = snapshot.GetLineFromLineNumber(Math.Min(snapshot.LineCount - 1, top + i + 1));
                int start = line.Start.Position + Math.Min(8, line.Length);
                cursors[source] = new RemoteCursor(source, path, revision, start, Scope);
                remote.Advertise(source, path, revision, Scope);
                remote.Store(source, path, revision, text);
                contexts[source] = new ScriptContext(Scope, source, path, revision, ++contextOrder);
            }

            var anchor = snapshot.GetLineFromLineNumber(Math.Min(snapshot.LineCount - 1, top + 2));
            if (anchor.Length > 0)
            {
                int start = anchor.Start.Position;
                marks.Add(new EditorMark(2, path, revision, "Highlight", Guid.NewGuid().ToString("N"), new[] { start, anchor.End.Position }, scope: Scope));
                pending.Add(new PendingEdit { Path = path, Revision = revision, Source = 2, Start = start, Before = anchor.GetText(), Title = "Validate before parsing",
                    After = "    // Validate the request before continuing." });
            }
            int point = anchor.Start.Position;
            var stroke = new[] { new OverlayPoint(point, 18 * 16, -7 * 16), new OverlayPoint(point, 9 * 16, 5 * 16),
                new OverlayPoint(point, 18 * 16, 17 * 16), new OverlayPoint(point, 27 * 16, 5 * 16), new OverlayPoint(point, 18 * 16, -7 * 16) };
            marks.Add(new EditorMark(2, path, revision, "Draw", Guid.NewGuid().ToString("N"), new[] { point }, stroke, Scope));
            Updated?.Invoke();
            Redraw?.Invoke();
        }

        internal void StagePreviewCursor(string mode)
        {
            if (!session.IsPreview || !session.Joined || active?.Path == null)
                throw new InvalidOperationException("Open a script and apply a joined preview first.");
            active.SetPreviewCursor(mode);
        }

        internal void StagePreviewPing()
        {
            if (!session.IsPreview || !session.Joined || session.Participants.Count < 2 || active?.Path == null || active.Revision == null)
                throw new InvalidOperationException("Open a script and preview a joined session with at least two participants.");
            var snapshot = active.View.TextSnapshot;
            int caret = Math.Min(snapshot.Length, active.View.Caret.Position.BufferPosition.Position);
            var mark = new EditorMark(2, active.Path, active.Revision, "Ping", Guid.NewGuid().ToString("N"), new[] { caret },
                new[] { new OverlayPoint(caret, 0, 0) }, Scope, expiresAt: DateTime.UtcNow.AddSeconds(20));
            marks.Add(mark);
            AnnouncePing(mark);
            Redraw?.Invoke();
        }
    }
}

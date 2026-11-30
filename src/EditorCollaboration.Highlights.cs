using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.Text;

namespace CodeTogether.VisualStudio
{
    internal sealed partial class EditorCollaboration
    {
        internal void CommitHighlight(EditorMark mark)
        {
            var selection = mark.Range;
            var uncovered = new List<HighlightRange> { selection };
            var removed = new List<EditorMark>();
            var added = new List<EditorMark>();
            int count = marks.Count;
            DateTime now = DateTime.UtcNow;
            for (int i = 0; i < count; i++)
            {
                var current = marks[i];
                if (!current.IsHighlight || !current.Matches(mark.Scope, mark.Path, mark.Revision) ||
                    current.ContextOwner != 0 && current.ContextOwner != mark.ContextOwner ||
                    current.ExpiresAt <= now || !current.Range.Intersects(selection)) continue;
                HighlightRange.Subtract(uncovered, current.Range);
                if (!EditorPreferences.ToggleHighlight || current.Source != mark.Source) continue;
                removed.Add(current);
                var range = current.Range;
                if (range.Start < selection.Start) added.Add(current.Fragment(range.Start, selection.Start));
                if (selection.End < range.End) added.Add(current.Fragment(selection.End, range.End));
            }
            for (int i = 0; i < uncovered.Count; i++) added.Add(mark.Fragment(uncovered[i].Start, uncovered[i].End));
            for (int i = 0; i < removed.Count; i++) RemoveMark(marks.IndexOf(removed[i]));
            for (int i = 0; i < added.Count; i++) AddMark(added[i]);
            annotationHistory.Record(HistoryPath(mark.Scope, mark.Path, mark.ContextOwner), mark.Revision, removed.ToArray(), added.ToArray());
        }

        internal void MoveHighlights(uint scope, string path, TextContentChangedEventArgs change)
        {
            if (path == null || change.Before.Length > 131072 || change.After.Length > 131072 ||
                !marks.Exists(mark => mark.IsHighlight && mark.Scope == scope && mark.Path == path)) return;
            string before = DocumentRevision.Hash(change.Before.GetText());
            string after = null;
            bool changed = false;
            for (int i = marks.Count - 1; i >= 0; i--)
            {
                EditorMark mark = marks[i];
                if (!mark.IsHighlight || !mark.Matches(scope, path, before) || mark.Range.End > change.Before.Length) continue;
                var range = mark.Range;
                bool remove = false;
                if (EditorPreferences.RemoveEditedHighlight)
                    for (int j = 0; j < change.Changes.Count && !remove; j++)
                        remove = range.EditedInside(change.Changes[j].OldPosition, change.Changes[j].OldLength);

                int start = new SnapshotPoint(change.Before, range.Start).TranslateTo(change.After, PointTrackingMode.Positive).Position;
                int end = new SnapshotPoint(change.Before, range.End).TranslateTo(change.After, PointTrackingMode.Negative).Position;
                bool own = mark.Source == session.ClientId;
                changed = true;
                if (remove || end <= start)
                {
                    if (own) RemoveMark(i);
                    else marks.RemoveAt(i);
                    continue;
                }
                after ??= DocumentRevision.Hash(change.After.GetText());
                if (after == before) continue;
                var moved = new EditorMark(mark.Source, path, after, mark.Kind, mark.Id, new[] { start, end }, scope: scope,
                    createdAt: mark.CreatedAt, expiresAt: mark.ExpiresAt, contextOwner: mark.ContextOwner);
                marks[i] = moved;
                if (own) PublishMark(moved);
            }
            if (changed) Redraw?.Invoke();
        }
    }
}

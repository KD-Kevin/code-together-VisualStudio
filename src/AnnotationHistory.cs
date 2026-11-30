using System;
using System.Collections.Generic;

namespace CodeTogether.VisualStudio
{
    internal sealed class AnnotationHistory<T> where T : class
    {
        private readonly List<Change> undo = new List<Change>(), redo = new List<Change>();

        internal void Record(string path, string revision, T[] removed, T[] added)
        {
            if (removed.Length == 0 && added.Length == 0) return;
            redo.RemoveAll(edit => edit.Path == path && edit.Revision == revision);
            if (undo.Count >= 256) undo.RemoveAt(0);
            undo.Add(new Change(path, revision, removed, added));
        }

        internal bool Take(string path, string revision, bool forward, out T[] removed, out T[] added)
        {
            var from = forward ? redo : undo;
            int index = from.FindLastIndex(edit => edit.Path == path && edit.Revision == revision);
            if (index < 0) { removed = added = Array.Empty<T>(); return false; }
            Change change = from[index];
            from.RemoveAt(index);
            (forward ? undo : redo).Add(change);
            removed = forward ? change.Removed : change.Added;
            added = forward ? change.Added : change.Removed;
            return true;
        }

        internal void Clear() { undo.Clear(); redo.Clear(); }

        private readonly struct Change
        {
            internal readonly string Path, Revision;
            internal readonly T[] Removed, Added;
            internal Change(string path, string revision, T[] removed, T[] added)
            { Path = path; Revision = revision; Removed = removed; Added = added; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed class DocumentVersions
    {
        private const int CachedLimit = 50;
        private readonly Dictionary<(int Client, string Path), RemoteDocument> versions = new Dictionary<(int, string), RemoteDocument>();
        private readonly Dictionary<int, RemoteDocument> viewing = new Dictionary<int, RemoteDocument>();
        internal IEnumerable<RemoteDocument> Viewing => viewing.Values;
        internal IEnumerable<RemoteDocument> All => versions.Values;
        internal IEnumerable<int> Clients => viewing.Keys.Concat(versions.Keys.Select(key => key.Client)).Distinct();

        internal bool Advertise(int source, string path, string revision, uint scope = 0)
        {
            if (viewing.TryGetValue(source, out var open) && open.Path == path && open.Revision == revision && open.Scope == scope) return false;
            viewing[source] = Remember(source, path, revision, scope);
            return true;
        }

        internal RemoteDocument Remember(int source, string path, string revision, uint scope)
        {
            var key = (source, path);
            if (!versions.TryGetValue(key, out RemoteDocument version) || version.Revision != revision || version.Scope != scope)
            {
                if (versions.Count >= CachedLimit && !versions.ContainsKey(key)) RemoveOldestInactive();
                version = new RemoteDocument(source, path, revision, scope);
                if (versions.Count < CachedLimit || versions.ContainsKey(key)) versions[key] = version;
            }
            return version;
        }

        internal RemoteDocument Find(int source, string path = null)
        {
            if (path == null) return viewing.TryGetValue(source, out var current) ? current : null;
            if (viewing.TryGetValue(source, out var open) && open.Path == path) return open;
            return versions.TryGetValue((source, path), out var cached) ? cached : null;
        }

        internal RemoteDocument Store(int source, string path, string revision, string contents)
        {
            var version = Find(source, path);
            if (version == null || version.Revision != revision) return null;
            version.Text = contents;
            return version;
        }

        internal bool StopViewing(int source) => viewing.Remove(source);

        internal void RemoveClient(int source)
        {
            viewing.Remove(source);
            var keys = new List<(int, string)>();
            using (var entries = versions.Keys.GetEnumerator())
                while (entries.MoveNext()) if (entries.Current.Client == source) keys.Add(entries.Current);
            for (int i = 0; i < keys.Count; i++) versions.Remove(keys[i]);
        }

        internal void Clear()
        {
            viewing.Clear();
            versions.Clear();
        }

        private void RemoveOldestInactive()
        {
            (int, string)? oldest = null;
            long sequence = long.MaxValue;
            using (var entries = versions.GetEnumerator())
                while (entries.MoveNext())
                {
                    RemoteDocument item = entries.Current.Value;
                    if (item.Sequence >= sequence || viewing.TryGetValue(item.Source, out var active) && active == item) continue;
                    oldest = entries.Current.Key;
                    sequence = item.Sequence;
                }
            if (oldest.HasValue) versions.Remove(oldest.Value);
        }
    }

    internal sealed class RemoteDocument
    {
        private static long nextSequence;
        internal int Source { get; }
        internal uint Scope { get; }
        internal string Path { get; }
        internal string Revision { get; }
        internal string Text { get; set; }
        internal long Sequence { get; } = System.Threading.Interlocked.Increment(ref nextSequence);
        internal RemoteDocument(int source, string path, string revision, uint scope = 0) { Source = source; Path = path; Revision = revision; Scope = scope; }
    }
}


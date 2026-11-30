using System;
using System.Collections.Generic;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal sealed class DocumentTransfer
    {
        private const int ChunkBytes = 24576;
        private const int MaxChunks = 72;
        private const int MaxTransfers = 12;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly Dictionary<(int Source, string Type, string Id), Transfer> incoming = new Dictionary<(int, string, string), Transfer>();

        internal static IEnumerable<JObject> Parts(JObject message)
        {
            string json = message.ToString(Formatting.None);
            int byteCount = Utf8.GetByteCount(json);
            if (byteCount <= ChunkBytes) { yield return message; yield break; }
            int count = (byteCount + ChunkBytes - 1) / ChunkBytes;
            if (count > MaxChunks) throw new InvalidOperationException("This file change exceeds the collaboration transfer limit.");
            byte[] bytes = Utf8.GetBytes(json);
            string id = Guid.NewGuid().ToString("N");
            for (int i = 0, offset = 0; i < count; i++, offset += ChunkBytes)
            {
                int length = Math.Min(ChunkBytes, bytes.Length - offset);
                yield return new JObject { ["transfer"] = id, ["index"] = i, ["count"] = count, ["bytes"] = Convert.ToBase64String(bytes, offset, length) };
            }
        }

        internal JObject Receive(int source, string type, JObject part)
        {
            JToken transferId = part["transfer"];
            if (transferId == null) return part;
            string id = (string)transferId;
            int? index = (int?)part["index"], count = (int?)part["count"];
            string encoded = (string)part["bytes"];
            if (!Guid.TryParseExact(id, "N", out _) || !index.HasValue || !count.HasValue || index.Value < 0 ||
                count.Value < 2 || count.Value > MaxChunks || index.Value >= count.Value ||
                string.IsNullOrEmpty(encoded) || encoded.Length > ChunkBytes * 4 / 3) return null;
            Prune();
            var key = (source, type, id);
            if (!incoming.TryGetValue(key, out var transfer))
            {
                if (index.Value != 0 || incoming.Count >= MaxTransfers) return null;
                transfer = new Transfer(count.Value);
                incoming.Add(key, transfer);
            }

            if (transfer.Count != count.Value || transfer.Next != index.Value)
            {
                Remove(key, transfer);
                return null;
            }
            try
            {
                byte[] bytes = Convert.FromBase64String(encoded);
                if (bytes.Length == 0 || bytes.Length > ChunkBytes ||
                    bytes.Length != ChunkBytes && transfer.Next != transfer.Count - 1)
                {
                    Remove(key, transfer);
                    return null;
                }
                transfer.Buffer.Write(bytes, 0, bytes.Length);
                transfer.Next++;
                if (transfer.Next != transfer.Count) return null;
                JObject decoded = JObject.Parse(Utf8.GetString(transfer.Buffer.GetBuffer(), 0, (int)transfer.Buffer.Length));
                Remove(key, transfer);
                return decoded;
            }
            catch (Exception error) when (error is FormatException || error is DecoderFallbackException || error is JsonException)
            {
                Remove(key, transfer);
                return null;
            }
        }

        private void Prune()
        {
            if (incoming.Count == 0) return;
            DateTime cutoff = DateTime.UtcNow.AddSeconds(-20);
            List<(int Source, string Type, string Id)> expired = null;
            using (var entries = incoming.GetEnumerator())
                while (entries.MoveNext())
                    if (entries.Current.Value.Since < cutoff)
                        (expired ?? (expired = new List<(int, string, string)>())).Add(entries.Current.Key);
            if (expired == null) return;
            for (int i = 0; i < expired.Count; i++) Remove(expired[i], incoming[expired[i]]);
        }

        internal void Clear()
        {
            using (var values = incoming.Values.GetEnumerator())
                while (values.MoveNext()) values.Current.Buffer.Dispose();
            incoming.Clear();
        }

        private void Remove((int Source, string Type, string Id) key, Transfer transfer)
        {
            incoming.Remove(key);
            transfer.Buffer.Dispose();
        }

        private sealed class Transfer
        {
            internal DateTime Since { get; } = DateTime.UtcNow;
            internal System.IO.MemoryStream Buffer { get; } = new System.IO.MemoryStream();
            internal int Count { get; }
            internal int Next { get; set; }
            internal Transfer(int count) { Count = count; }
        }
    }
}

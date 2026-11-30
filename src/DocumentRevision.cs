using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CodeTogether.VisualStudio
{
    internal static class DocumentRevision
    {
        internal static string Hash(string text)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-", "").ToLowerInvariant();
        }

        internal static bool IsRelative(string path)
        {
            if (string.IsNullOrEmpty(path) || path.Length > 1024 || path.IndexOfAny(new[] { '\\', ':', '\0' }) >= 0) return false;
            string[] parts = path.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal) ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            }
            return true;
        }

        internal static string Relative(string root, string file)
        {
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(file)) return null;
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullFile = Path.GetFullPath(file);
            if (!fullFile.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) return null;
            string relative = fullFile.Substring(fullRoot.Length).Replace('\\', '/');
            return IsRelative(relative) ? relative.ToLowerInvariant() : null;
        }

        internal static string ApplyBlocker(string actualRevision, bool locked, bool write, bool sync, bool dirty, PendingEdit edit, string current)
        {
            if (locked) return "The local script is locked.";
            if (!write || (edit.Sync && !sync)) return "Project file permissions no longer allow this edit.";
            if (edit.Sync && dirty) return "Sync conflicts with unsaved local changes.";
            if (actualRevision != edit.Revision || edit.Start < 0 || edit.Start > current.Length || edit.Before == null ||
                edit.Before.Length > current.Length - edit.Start || string.CompareOrdinal(current, edit.Start, edit.Before, 0, edit.Before.Length) != 0)
                return "The target revision or range changed. Review the suggestion against the current version.";
            return null;
        }
    }

    internal sealed class PendingEdit
    {
        internal string Path;
        internal string Revision;
        internal string Before;
        internal string After;
        internal string Title { get; set; }
        internal int Start;
        internal int Source;
        internal bool Sync;
    }
}

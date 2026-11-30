using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace CodeTogether.VisualStudio
{
    internal static class ScriptChanges
    {
        internal const int MaxText = 131072;
        internal const int MaxFiles = 100;
        private static readonly HashSet<string> Extensions = new HashSet<string>(
            new[] { ".cs", ".fs", ".vb", ".cpp", ".c", ".cc", ".cxx", ".h", ".hpp", ".inl", ".py", ".js", ".jsx", ".ts", ".tsx",
                ".lua", ".gd", ".java", ".kt", ".kts", ".rs", ".go", ".rb", ".swift", ".shader", ".hlsl", ".glsl", ".compute", ".usf", ".ush" },
            StringComparer.OrdinalIgnoreCase);

        internal static bool IsScript(string path) => DocumentRevision.IsRelative(path) && Extensions.Contains(Path.GetExtension(path));

        internal static Dictionary<string, string> ParseStatus(string status, string prefix = "")
        {
            var changes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] records = status.Split('\0');
            for (int i = 0; i < records.Length && changes.Count < MaxFiles; i++)
            {
                string line = records[i];
                if (line.Length < 4 || line[2] != ' ') continue;
                char staged = line[0], unstaged = line[1];
                string path = line.Substring(3);
                if (staged == 'R' || staged == 'C' || unstaged == 'R' || unstaged == 'C') i++;
                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                path = path.Substring(prefix.Length);
                if (staged == 'D' || unstaged == 'D' || line.StartsWith("!!", StringComparison.Ordinal) || !IsScript(path)) continue;
                changes[path] = staged == '?' || staged == 'A' || unstaged == 'A' ? "New" : "Modified";
            }
            return changes;
        }

        internal static Dictionary<string, string> Scan(string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return ParseStatus("");
            string prefix = RunGit(root, "rev-parse --show-prefix");
            if (prefix == null) return ParseStatus("");
            string status = RunGit(root, "status --porcelain=v1 -z --untracked-files=all -- .");
            return ParseStatus(status ?? "", prefix.TrimEnd('\r', '\n'));
        }

        private static string RunGit(string root, string arguments)
        {
            try
            {
                using (var git = Process.Start(new ProcessStartInfo("git", arguments)
                {
                    WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true,
                    RedirectStandardError = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8
                }))
                {
                    var stdout = git.StandardOutput.ReadToEndAsync();
                    var stderr = git.StandardError.ReadToEndAsync();
                    if (!git.WaitForExit(4000)) { try { git.Kill(); } catch (InvalidOperationException) { } return null; }
                    if (!Task.WaitAll(new Task[] { stdout, stderr }, 1000) || git.ExitCode != 0) return null;
                    return stdout.Result;
                }
            }
            catch (Exception failure) when (failure is IOException || failure is InvalidOperationException ||
                failure is System.ComponentModel.Win32Exception || failure is AggregateException) { return null; }
        }

        internal static string ReadDisk(string root, string path)
        {
            if (string.IsNullOrEmpty(root) || !IsScript(path)) return null;
            try
            {
                string file = root;
                string[] parts = path.Split('/');
                for (int i = 0; i < parts.Length; i++)
                {
                    file = Path.Combine(file, parts[i]);
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return null;
                }
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > MaxText * 4L) return null;
                using (var reader = new StreamReader(file, new UTF8Encoding(false, true), true))
                {
                    var buffer = new char[MaxText + 1];
                    int length = reader.ReadBlock(buffer, 0, buffer.Length);
                    return length > MaxText || Array.IndexOf(buffer, '\0', 0, length) >= 0 ? null : new string(buffer, 0, length);
                }
            }
            catch (Exception failure) when (failure is IOException || failure is UnauthorizedAccessException || failure is DecoderFallbackException) { return null; }
        }
    }
}

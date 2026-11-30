using System;

namespace CodeTogether.VisualStudio
{
    internal readonly struct DraftChange
    {
        internal readonly int Start;
        internal readonly string Before, After;
        private DraftChange(int start, string before, string after) { Start = start; Before = before; After = after; }

        internal static DraftChange Between(string baseline, string draft)
        {
            int common = Math.Min(baseline.Length, draft.Length);
            int start = 0, end = 0;
            while (start < common && baseline[start] == draft[start]) start++;
            while (start + end < common && baseline[baseline.Length - end - 1] == draft[draft.Length - end - 1]) end++;
            return new DraftChange(start, baseline.Substring(start, baseline.Length - start - end), draft.Substring(start, draft.Length - start - end));
        }
    }
}

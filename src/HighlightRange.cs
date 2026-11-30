using System;
using System.Collections.Generic;

namespace CodeTogether.VisualStudio
{
    internal readonly struct HighlightRange
    {
        internal readonly int Start, End;
        internal HighlightRange(int start, int end) { Start = Math.Min(start, end); End = Math.Max(start, end); }
        internal bool Intersects(HighlightRange other) => Start < other.End && other.Start < End;
        internal bool EditedInside(int start, int length) => length == 0 ? Start < start && start < End : Start < (long)start + length && start < End;

        internal static void Subtract(List<HighlightRange> ranges, HighlightRange covered)
        {
            for (int i = ranges.Count - 1; i >= 0; i--)
            {
                HighlightRange range = ranges[i];
                if (!range.Intersects(covered)) continue;
                ranges.RemoveAt(i);
                if (covered.End < range.End) ranges.Insert(i, new HighlightRange(covered.End, range.End));
                if (range.Start < covered.Start) ranges.Insert(i, new HighlightRange(range.Start, covered.Start));
            }
        }
    }
}

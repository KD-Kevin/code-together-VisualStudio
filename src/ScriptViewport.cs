using System;
using Newtonsoft.Json.Linq;

namespace CodeTogether.VisualStudio
{
    internal readonly struct ScriptViewport : IEquatable<ScriptViewport>
    {
        internal readonly bool Published;
        internal readonly int Caret, Top, Left;

        internal ScriptViewport(int caret, int top, int left)
        { Published = true; Caret = caret; Top = top; Left = left; }

        internal static ScriptViewport Parse(JObject data)
        {
            const int maxPosition = 131072;
            return Read("caret", maxPosition, out int caret) && Read("top", maxPosition, out int top) && Read("left", 100000, out int left)
                ? new ScriptViewport(caret, top, left) : default;

            bool Read(string key, int max, out int value)
            {
                value = 0;
                return data[key]?.Type == JTokenType.Integer && int.TryParse(data[key].ToString(), out value) && value >= 0 && value <= max;
            }
        }

        internal bool Fits(int length) => Published && Caret <= length && Top <= length;
        public bool Equals(ScriptViewport other) => Published == other.Published && Caret == other.Caret && Top == other.Top && Left == other.Left;
    }
}

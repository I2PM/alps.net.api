using System;
using System.Collections.Generic;

namespace Alps.Api.Internal
{
    /// <summary>The lines of a text (from 1), found without counting from the start each time.</summary>
    internal sealed class LineIndex
    {
        private readonly string text;
        private readonly List<int> starts = new List<int> { 0 };

        public LineIndex(string text)
        {
            this.text = text;
            for (var i = text.IndexOf('\n'); i >= 0; i = text.IndexOf('\n', i + 1)) starts.Add(i + 1);
        }

        /// <summary>The line an offset is on.</summary>
        public int LineOf(int offset)
        {
            var at = starts.BinarySearch(offset);
            return at >= 0 ? at + 1 : ~at;
        }

        /// <summary>The line of a value's first occurrence; 0 if it is empty or does not occur.</summary>
        public int LineOf(string value)
        {
            var at = value.Length == 0 ? -1 : text.IndexOf(value, StringComparison.Ordinal);
            return at < 0 ? 0 : LineOf(at);
        }
    }
}

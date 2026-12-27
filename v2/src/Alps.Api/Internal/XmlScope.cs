using System;
using System.Collections.Generic;

namespace Alps.Api.Internal
{
    /// <summary>
    /// The namespace declarations in force at an XML element: its own and, through its parent, those around it. Nothing
    /// is copied for an element inside, so many elements below many declarations stay cheap.
    /// </summary>
    internal sealed class XmlScope
    {
        private readonly XmlScope? parent;
        private readonly Dictionary<string, string> own = new Dictionary<string, string>(StringComparer.Ordinal);

        public XmlScope(XmlScope? parent = null) => this.parent = parent;

        /// <summary>The namespace a prefix is bound to here, or null.</summary>
        public string? this[string prefix]
        {
            get
            {
                for (var scope = this; scope != null; scope = scope.parent)
                {
                    if (scope.own.TryGetValue(prefix, out var ns)) return ns;
                }
                return null;
            }
        }

        /// <summary>Binds a prefix at this element.</summary>
        public void Bind(string prefix, string ns) => own[prefix] = ns;
    }
}

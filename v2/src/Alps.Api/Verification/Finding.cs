using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>One result of a verification.</summary>
    public sealed class Finding
    {
        internal Finding(string rule, Severity severity, Element? inSpecification, Element? inImplementation, string message,
            IEnumerable<string> path)
        {
            Rule = rule;
            Severity = severity;
            InSpecification = inSpecification;
            InImplementation = inImplementation;
            Message = message;
            Path = path.ToList().AsReadOnly();
        }

        /// <summary>An element of one of the models.</summary>
        public sealed class Element
        {
            internal Element(string name, string iri)
            {
                Name = name;
                Iri = iri;
            }

            /// <summary>The element's label, else its ID, else the end of its IRI.</summary>
            public string Name { get; }

            /// <summary>The element's IRI.</summary>
            public string Iri { get; }

            internal static Element Of(PassElement e) => new Element(Names.Of(e), e.Iri);
        }

        /// <summary>The rule in the design document, e.g. <c>B5</c>.</summary>
        public string Rule { get; }

        /// <summary>How serious it is.</summary>
        public Severity Severity { get; }

        /// <summary>The element of the specification it is about, if any.</summary>
        public Element? InSpecification { get; }

        /// <summary>The element of the implementing model it is about, if any.</summary>
        public Element? InImplementation { get; }

        /// <summary>What is wrong, in words.</summary>
        public string Message { get; }

        /// <summary>An example run through the implementing behavior that shows it (state names), or empty.</summary>
        public IReadOnlyList<string> Path { get; }

        /// <summary>The finding as one line of the report.</summary>
        public override string ToString() => Severity.Text() + " [" + Rule + "] " + Message
            + (Path.Count == 0 ? "" : " Example: " + string.Join(" -> ", Path));
    }
}

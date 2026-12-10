using System;

namespace Alps.Api
{
    /// <summary>What an <see cref="RdfTerm"/> is.</summary>
    public enum TermKind
    {
        /// <summary>A named node: an IRI.</summary>
        Iri,
        /// <summary>A blank node.</summary>
        BlankNode,
        /// <summary>A literal: a lexical form with a datatype and, for language-tagged strings, a language.</summary>
        Literal,
    }

    /// <summary>
    /// An RDF term: an IRI, a blank node or a literal. Terms are immutable values; two terms are equal when kind,
    /// value, datatype and language are equal (compared ordinally, exactly as written).
    /// </summary>
    /// <remarks>
    /// The library keeps IRIs as plain strings rather than <see cref="Uri"/> objects, so that IRIs are never
    /// normalized: a model reads, and is written back, with exactly the IRIs of its file.
    /// </remarks>
    public sealed class RdfTerm : IEquatable<RdfTerm>
    {
        /// <summary>xsd:string, the datatype of plain literals.</summary>
        public const string XsdString = "http://www.w3.org/2001/XMLSchema#string";

        /// <summary>rdf:langString, the datatype of language-tagged literals.</summary>
        public const string RdfLangString = "http://www.w3.org/1999/02/22-rdf-syntax-ns#langString";

        private readonly int hash;

        private RdfTerm(TermKind kind, string value, string datatype, string language)
        {
            Kind = kind;
            Value = value ?? throw new ArgumentNullException(nameof(value));
            Datatype = datatype;
            Language = language;
            unchecked
            {
                var h = (int)kind * 397 ^ StringComparer.Ordinal.GetHashCode(value);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(datatype);
                hash = h * 31 + StringComparer.Ordinal.GetHashCode(language);
            }
        }

        /// <summary>Whether this is an IRI, a blank node or a literal.</summary>
        public TermKind Kind { get; }

        /// <summary>The IRI, the blank node's label, or the literal's lexical form.</summary>
        public string Value { get; }

        /// <summary>A literal's datatype IRI (xsd:string for plain literals, rdf:langString with a language); empty for other terms.</summary>
        public string Datatype { get; }

        /// <summary>A literal's language tag, empty if it has none (and for other terms).</summary>
        public string Language { get; }

        /// <summary>Whether this is an IRI.</summary>
        public bool IsIri => Kind == TermKind.Iri;

        /// <summary>Whether this is a blank node.</summary>
        public bool IsBlankNode => Kind == TermKind.BlankNode;

        /// <summary>Whether this is a literal.</summary>
        public bool IsLiteral => Kind == TermKind.Literal;

        /// <summary>A named node.</summary>
        public static RdfTerm Iri(string iri) => new RdfTerm(TermKind.Iri, iri, "", "");

        /// <summary>A blank node with a label (unique within its graph).</summary>
        public static RdfTerm BlankNode(string label) => new RdfTerm(TermKind.BlankNode, label, "", "");

        /// <summary>A literal; without a datatype a plain string (xsd:string).</summary>
        public static RdfTerm Literal(string value, string? datatypeIri = null) =>
            new RdfTerm(TermKind.Literal, value, string.IsNullOrEmpty(datatypeIri) ? XsdString : datatypeIri!, "");

        /// <summary>A language-tagged string (rdf:langString); an empty language gives a plain string.</summary>
        public static RdfTerm LangLiteral(string value, string language) => string.IsNullOrEmpty(language)
            ? Literal(value)
            : new RdfTerm(TermKind.Literal, value, RdfLangString, language);

        /// <inheritdoc />
        public bool Equals(RdfTerm? other) =>
            other is not null && (ReferenceEquals(this, other) || (hash == other.hash && Kind == other.Kind
                && string.Equals(Value, other.Value, StringComparison.Ordinal)
                && string.Equals(Datatype, other.Datatype, StringComparison.Ordinal)
                && string.Equals(Language, other.Language, StringComparison.Ordinal)));

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as RdfTerm);

        /// <inheritdoc />
        public override int GetHashCode() => hash;

        /// <summary>The term in N-Triples syntax.</summary>
        public override string ToString() => Internal.RdfWriters.Term(this);
    }

    /// <summary>An RDF statement: subject, predicate, object.</summary>
    public sealed class RdfTriple : IEquatable<RdfTriple>
    {
        /// <summary>A statement.</summary>
        public RdfTriple(RdfTerm subject, RdfTerm predicate, RdfTerm obj)
        {
            Subject = subject ?? throw new ArgumentNullException(nameof(subject));
            Predicate = predicate ?? throw new ArgumentNullException(nameof(predicate));
            Object = obj ?? throw new ArgumentNullException(nameof(obj));
        }

        /// <summary>The subject (an IRI or a blank node).</summary>
        public RdfTerm Subject { get; }

        /// <summary>The predicate (an IRI).</summary>
        public RdfTerm Predicate { get; }

        /// <summary>The object.</summary>
        public RdfTerm Object { get; }

        /// <inheritdoc />
        public bool Equals(RdfTriple? other) => other is not null
            && Subject.Equals(other.Subject) && Predicate.Equals(other.Predicate) && Object.Equals(other.Object);

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as RdfTriple);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                return (Subject.GetHashCode() * 31 + Predicate.GetHashCode()) * 31 + Object.GetHashCode();
            }
        }

        /// <summary>The statement as an N-Triples line (without the line break).</summary>
        public override string ToString() => $"{Subject} {Predicate} {Object} .";
    }
}

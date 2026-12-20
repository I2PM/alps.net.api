using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api
{
    /// <summary>RDF serializations the library reads and writes.</summary>
    public enum RdfFormat
    {
        /// <summary>RDF/XML, the format of OWL files written by Protégé and the PASS tools (.owl, .rdf, .xml).</summary>
        RdfXml,
        /// <summary>Turtle (.ttl).</summary>
        Turtle,
        /// <summary>N-Triples (.nt).</summary>
        NTriples,
        /// <summary>JSON-LD (.jsonld, .json); Protégé can also write it into .owl files.</summary>
        JsonLd,
        /// <summary>
        /// Turtle in the canonical form shared by all PASS libraries: one statement per line, sorted, with fixed
        /// prefixes, so that every library writes the same text for the same model and git can diff and merge it line
        /// by line. Reading it is reading Turtle. No file extension selects it; name it when saving
        /// (<see cref="PassDocument.Save(string, RdfFormat, SaveOptions?)"/>). A document whose blank nodes do not
        /// form trees (one is the object of several statements, or can reach itself), or with a language tag Turtle
        /// cannot write (such as <c>en_US</c>, possible from RDF/XML), cannot be written in this form.
        /// </summary>
        CanonicalTurtle,
    }

    /// <summary>What to do with IRIs that are not valid, such as <c>...#[Test]_Model</c> or <c>.../SID 18</c>.</summary>
    public enum IriHandling
    {
        /// <summary>
        /// Percent-encode the characters that make an IRI invalid (' ' becomes %20, '[' becomes %5B, ...). Valid IRIs
        /// are never changed, and the same invalid IRI is always repaired the same way. Each repair is reported.
        /// </summary>
        Repair,
        /// <summary>Refuse to load a document with invalid IRIs; the error lists all of them with their line numbers.</summary>
        Strict,
    }

    /// <summary>Which directions of a link are written, for links whose property has an inverse in the ontologies.</summary>
    public enum Links
    {
        /// <summary>
        /// Both directions: for <c>t hasSourceState s</c> the file also gets <c>s hasOutgoingTransition t</c>, and so
        /// on for every owl:inverseOf pair (including inverses of super-properties). Tools that do not apply the
        /// ontology then find every link from either end.
        /// </summary>
        BothDirections,
        /// <summary>Exactly the statements the document holds: a loaded file saved unchanged is written back unchanged.</summary>
        AsStated,
    }

    /// <summary>What kind of issue a <see cref="LoadIssue"/> is. Later versions may add kinds.</summary>
    public enum LoadIssueKind
    {
        /// <summary>An invalid IRI was replaced by a valid, percent-encoded one.</summary>
        IriRepaired,
        /// <summary>An invalid IRI was found (reported in strict mode, where nothing is repaired).</summary>
        IriInvalid,
        /// <summary>A literal does not match its datatype, e.g. "P1DT"^^xsd:dayTimeDuration. It is kept unchanged.</summary>
        LiteralInvalid,
    }

    /// <summary>Format helpers.</summary>
    public static class RdfFormats
    {
        /// <summary>Guesses the format from a file name's extension alone (null if unknown). Loading also looks at the content.</summary>
        public static RdfFormat? FromFileName(string name)
        {
            var n = name.ToLowerInvariant();
            if (n.EndsWith(".owl", StringComparison.Ordinal) || n.EndsWith(".rdf", StringComparison.Ordinal)
                || n.EndsWith(".xml", StringComparison.Ordinal)) return RdfFormat.RdfXml;
            if (n.EndsWith(".ttl", StringComparison.Ordinal)) return RdfFormat.Turtle;
            if (n.EndsWith(".nt", StringComparison.Ordinal)) return RdfFormat.NTriples;
            if (n.EndsWith(".jsonld", StringComparison.Ordinal) || n.EndsWith(".json", StringComparison.Ordinal)) return RdfFormat.JsonLd;
            return null;
        }
    }

    /// <summary>Something found while loading a document. Created by the library.</summary>
    public sealed class LoadIssue
    {
        internal LoadIssue(LoadIssueKind kind, int line, string original, string replacement = "", int occurrences = 1,
            string detail = "")
        {
            Kind = kind;
            Line = line;
            Original = original;
            Replacement = replacement;
            Occurrences = occurrences;
            Detail = detail;
        }

        /// <summary>What kind of issue this is.</summary>
        public LoadIssueKind Kind { get; }

        /// <summary>The line of the first occurrence in the source (1-based), or 0 if unknown.</summary>
        public int Line { get; }

        /// <summary>The text as it was in the source: the IRI, or the literal's lexical form.</summary>
        public string Original { get; }

        /// <summary>For IriRepaired the IRI used instead, for IriInvalid the IRI a repair would produce; empty for literals.</summary>
        public string Replacement { get; }

        /// <summary>How many times the same issue occurred in the source.</summary>
        public int Occurrences { get; }

        /// <summary>Where the issue is, e.g. the datatype, property and element of an invalid literal; may be empty.</summary>
        public string Detail { get; }

        /// <summary>A one-line description for logs and user messages (the same text as in Java, Python and TypeScript).</summary>
        public string Message
        {
            get
            {
                var where = Line > 0 ? $"line {Line}: " : "";
                var times = Occurrences > 1 ? $" ({Occurrences} occurrences)" : "";
                var about = Detail.Length > 0 ? " " + Detail : "";
                switch (Kind)
                {
                    case LoadIssueKind.IriRepaired:
                        return $"{where}invalid IRI <{Original}> repaired to <{Replacement}>{times}";
                    case LoadIssueKind.IriInvalid:
                        return $"{where}invalid IRI <{Original}>{times}";
                    default:
                        return $"{where}invalid value \"{Original}\"{about}{times}";
                }
            }
        }

        /// <summary><c>KIND: message</c>, with the kind's constant name (e.g. <c>IRI_REPAIRED</c>).</summary>
        public override string ToString() => $"{Kind.ToConstantName()}: {Message}";
    }

    /// <summary>Thrown when a file is not a readable RDF document (wrong format, malformed XML or JSON, ...).</summary>
    public class UnreadableDocumentException : Exception
    {
        /// <summary>An exception with a message.</summary>
        public UnreadableDocumentException(string message) : base(message)
        {
        }

        /// <summary>An exception with a message and its cause.</summary>
        public UnreadableDocumentException(string message, Exception? cause) : base(message, cause)
        {
        }
    }

    /// <summary>Thrown in strict mode (<see cref="IriHandling.Strict"/>) when a document contains invalid IRIs.</summary>
    public sealed class InvalidIriException : UnreadableDocumentException
    {
        internal InvalidIriException(IReadOnlyList<LoadIssue> issues)
            : base("Invalid IRIs (strict mode):\n" + string.Join("\n", issues.Select(i => i.Message)))
        {
            Issues = issues;
        }

        /// <summary>The invalid IRIs, as IriInvalid issues.</summary>
        public IReadOnlyList<LoadIssue> Issues { get; }
    }
}

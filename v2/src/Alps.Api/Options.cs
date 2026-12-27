using System;

namespace Alps.Api
{
    /// <summary>Options for loading a document.</summary>
    public class LoadOptions
    {
        /// <summary>What to do with invalid IRIs; default <see cref="Api.IriHandling.Repair"/>.</summary>
        public IriHandling IriHandling { get; set; } = IriHandling.Repair;

        /// <summary>Told about every load issue as it is found.</summary>
        public Action<LoadIssue>? OnIssue { get; set; }

        /// <summary>
        /// The document's validation options (null: <see cref="ValidationOptions.Defaults"/>); with
        /// <see cref="ValidationOptions.ValidateOnLoad"/> the document is validated right after loading and the report
        /// goes to <see cref="ValidationOptions.OnReport"/>.
        /// </summary>
        public ValidationOptions? Validation { get; set; }

        /// <summary>
        /// Whether to load contexts that a JSON-LD document only refers to (<c>"@context": "https://..."</c>); default
        /// false. Without this, such a document is refused, because loading it would make this computer contact any
        /// address the document names. Only for documents from people you trust.
        /// </summary>
        public bool AllowRemoteContexts { get; set; }
    }

    /// <summary>Options for parsing a document from text or bytes.</summary>
    public class ParseOptions : LoadOptions
    {
        /// <summary>The format; null takes it from the content and the name (see <see cref="PassDocument.Parse(string, ParseOptions?)"/>).</summary>
        public RdfFormat? Format { get; set; }

        /// <summary>The IRI relative IRIs are resolved against; default <c>urn:alps:document</c>.</summary>
        public string? BaseIri { get; set; }

        /// <summary>The document's name (a file name), for the format and for messages.</summary>
        public string? Name { get; set; }

        /// <summary>Load issues are not logged: for the library's own repeated readings of a model.</summary>
        internal bool Quiet { get; set; }
    }

    /// <summary>Options for saving a document.</summary>
    public class SaveOptions
    {
        /// <summary>The format; null takes it from the file name's extension.</summary>
        public RdfFormat? Format { get; set; }

        /// <summary>Which directions of links are written; default <see cref="Api.Links.BothDirections"/>.</summary>
        public Links Links { get; set; } = Links.BothDirections;
    }
}

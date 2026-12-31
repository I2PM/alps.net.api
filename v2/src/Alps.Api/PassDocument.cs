using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Alps.Api.Generated;
using Alps.Api.Internal;
using Microsoft.Extensions.Logging;

namespace Alps.Api
{
    /// <summary>
    /// A PASS document: an RDF graph holding process models and their elements.
    /// </summary>
    /// <remarks>
    /// <see cref="RawGraph"/> holds exactly the document's statements; <see cref="Graph"/> adds what they entail over
    /// the bundled ontologies (class and property hierarchies, inverse properties). Element views read
    /// <see cref="Graph"/>; changes go to <see cref="RawGraph"/>, and <see cref="Graph"/> follows them. A document is
    /// not thread-safe: use it from one thread at a time.
    /// </remarks>
    public sealed class PassDocument
    {
        private const string Owl = "http://www.w3.org/2002/07/owl#";
        private const string DefaultBase = "urn:alps:document";
        private static readonly RdfTerm Type = RdfTerm.Iri(Hierarchy.RdfType);
        private static readonly RdfTerm ElementClass = RdfTerm.Iri(StandardPass.PASSProcessModelElement);
        private static readonly RdfTerm IdProperty = RdfTerm.Iri(StandardPass.hasModelComponentID);

        private readonly PassGraph raw;
        private readonly Dictionary<string, PassElement> views = new Dictionary<string, PassElement>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<string, string>> prefixes;
        private PassGraph? inferred;
        private long inferredVersion = -1;
        private Hierarchy? hierarchyCache;
        /// <summary>The raw graph's version after the last change through the views, to notice direct edits.</summary>
        private long knownVersion;
        private ValidationOptions validationOptions = ValidationOptions.Defaults();
        /// <summary>The last validation, the revision it was made at and its options, for <see cref="CurrentValidation"/>.</summary>
        private ValidationReport? lastValidation;
        private long lastValidationRevision = -1;
        private ValidationOptions? lastValidationOptions;
        /// <summary>
        /// Where the document is stored, and the stored state it started from: its revision, and its content as the base
        /// of a merge. Null without a location.
        /// </summary>
        private Origin? origin;
        /// <summary>The <see cref="Revision"/> that is stored at the origin; -1 if the document differs from it from the start.</summary>
        private long storedRevision = -1;
        /// <summary>Whether the document was read with <see cref="IriHandling.Strict"/>, which then holds for merges, too.</summary>
        private bool strictIris;
        /// <summary>Whether the document was read with <see cref="LoadOptions.AllowRemoteContexts"/>; also holds for merges.</summary>
        private bool remoteContexts;

        private PassDocument(PassGraph raw, string baseIri, IReadOnlyList<LoadIssue>? loadIssues = null,
            IEnumerable<KeyValuePair<string, string>>? extraPrefixes = null)
        {
            this.raw = raw;
            BaseIri = baseIri;
            LoadIssues = loadIssues ?? Array.Empty<LoadIssue>();
            prefixes = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("pass", StandardPass.NS),
                new KeyValuePair<string, string>("alps", Alps.NS),
                new KeyValuePair<string, string>("owl", Owl),
            };
            if (extraPrefixes != null) prefixes.AddRange(extraPrefixes);
            knownVersion = raw.Version;
        }

        /// <summary>The document's IRI: the first declared owl:Ontology, else the base IRI it was loaded with.</summary>
        public string BaseIri { get; }

        /// <summary>What loading found (repaired IRIs, invalid literals), in the order of the other libraries.</summary>
        public IReadOnlyList<LoadIssue> LoadIssues { get; }

        // ---------------------------------------------------------------- creating and loading

        /// <summary>An empty document whose new elements get IRIs <c>&lt;base&gt;#&lt;id&gt;</c>. It declares the two ontologies as imports.</summary>
        public static PassDocument Create(string baseIri)
        {
            var b = baseIri.EndsWith("#", StringComparison.Ordinal) ? baseIri.Substring(0, baseIri.Length - 1) : baseIri;
            var raw = new PassGraph();
            raw.Add(RdfTerm.Iri(b), Type, RdfTerm.Iri(Owl + "Ontology"));
            foreach (var imported in Schema.OntologyIris) raw.Add(RdfTerm.Iri(b), RdfTerm.Iri(Owl + "imports"), RdfTerm.Iri(imported));
            return new PassDocument(raw, b, null, new[] { new KeyValuePair<string, string>("", b + "#") });
        }

        /// <summary>
        /// Loads a document from a file. The format is taken from the content and the file name; relative IRIs are
        /// resolved against the file's URL.
        /// </summary>
        /// <exception cref="UnreadableDocumentException">The file is not a readable RDF document.</exception>
        /// <exception cref="InvalidIriException">In strict mode: the document has invalid IRIs.</exception>
        public static PassDocument Load(string path, LoadOptions? options = null)
        {
            var data = File.ReadAllBytes(path);
            var full = Path.GetFullPath(path);
            var parse = new ParseOptions
            {
                Name = Path.GetFileName(path),
                BaseIri = new Uri(full).AbsoluteUri,
                IriHandling = options?.IriHandling ?? IriHandling.Repair,
                OnIssue = options?.OnIssue,
                Validation = options?.Validation,
                AllowRemoteContexts = options?.AllowRemoteContexts ?? false,
            };
            return Parse(data, parse);
        }

        /// <summary>
        /// Opens the model stored at a location, given as text: a file path, a <c>file:</c> URI or an
        /// <c>https:</c> address (see <see cref="ModelLocation.Of"/>). <see cref="Save()"/> writes it back there.
        /// </summary>
        /// <exception cref="ArgumentException">The text is not a valid address (see <see cref="ModelLocation.Of"/>).</exception>
        /// <exception cref="FileNotFoundException">There is no model at the location.</exception>
        /// <exception cref="IOException">The location cannot be read, for example because a server does not answer.</exception>
        /// <exception cref="UnreadableDocumentException">The stored model is not a readable RDF document.</exception>
        /// <exception cref="InvalidIriException">In strict mode: the document has invalid IRIs.</exception>
        public static PassDocument Open(string location, LoadOptions? options = null) => Open(ModelLocation.Of(location), options);

        /// <summary>
        /// Opens the model stored at a location, as <see cref="Load"/> does for a file; <see cref="Save()"/> writes it
        /// back there.
        /// </summary>
        /// <exception cref="FileNotFoundException">There is no model at the location.</exception>
        /// <exception cref="IOException">The location cannot be read, for example because a server does not answer.</exception>
        /// <exception cref="UnreadableDocumentException">The stored model is not a readable RDF document.</exception>
        /// <exception cref="InvalidIriException">In strict mode: the document has invalid IRIs.</exception>
        public static PassDocument Open(IModelLocation location, LoadOptions? options = null)
        {
            if (location == null) throw new ArgumentNullException(nameof(location));
            var stored = location.Read();
            var doc = Parse(stored.Content, new ParseOptions
            {
                Name = location.Name,
                Format = stored.Format,
                BaseIri = stored.BaseIri,
                IriHandling = options?.IriHandling ?? IriHandling.Repair,
                OnIssue = options?.OnIssue,
                Validation = options?.Validation,
                AllowRemoteContexts = options?.AllowRemoteContexts ?? false,
            });
            doc.origin = new Origin(location, stored);
            doc.storedRevision = doc.Revision;
            return doc;
        }

        /// <summary>
        /// Parses a document from bytes (RDF/XML in the encoding its XML declaration names, other formats as UTF-8).
        /// See <see cref="Parse(string, ParseOptions?)"/>.
        /// </summary>
        public static PassDocument Parse(byte[] data, ParseOptions? options = null) => Parse(data, null, options ?? new ParseOptions());

        /// <summary>
        /// Parses a document from text. Without a format, it is taken from the content (and the name, if given):
        /// Turtle and N-Triples by name, RDF/XML and JSON-LD by content, so an .owl file that Protégé saved as JSON-LD
        /// is read correctly. Invalid IRIs are repaired and reported (<see cref="LoadIssues"/>), or refused with
        /// <see cref="IriHandling.Strict"/>.
        /// </summary>
        /// <exception cref="UnreadableDocumentException">The text is not a readable RDF document.</exception>
        /// <exception cref="InvalidIriException">In strict mode: the document has invalid IRIs.</exception>
        public static PassDocument Parse(string text, ParseOptions? options = null) => Parse(null, text, options ?? new ParseOptions());

        private static PassDocument Parse(byte[]? data, string? textData, ParseOptions options)
        {
            var name = options.Name ?? "";
            var baseIri = options.BaseIri ?? DefaultBase;
            var text = textData ?? IriRepair.DecodeUtf8(data!);
            var format = options.Format ?? RdfParsers.DetectFormat(text, RdfFormats.FromFileName(name));
            if (format == RdfFormat.CanonicalTurtle) format = RdfFormat.Turtle; // reading it is reading Turtle
            if (format == null) throw new UnreadableDocumentException($"Unknown RDF format: {(name.Length > 0 ? name : "(text)")}");
            var formatName = format.Value.ToConstantName();
            var repair = options.IriHandling == IriHandling.Repair;
            ScanResult? scan = null;
            try
            {
                // before any parser sees the text: running out of stack would end the process
                if (format == RdfFormat.JsonLd) DocumentLimits.CheckJsonNesting(text);
                else if (format != RdfFormat.RdfXml) DocumentLimits.CheckTurtleNesting(text);
                if (format == RdfFormat.RdfXml) scan = IriRepair.ScanRdfXml(textData ?? IriRepair.Decode(data!), repair);
                else if (format == RdfFormat.JsonLd) scan = IriRepair.ScanJsonLd(Internal.Text.StartsWithBom(text) ? text.Substring(1) : text, repair);
            }
            catch (Exception e) when (e is not UnreadableDocumentException)
            {
                throw new UnreadableDocumentException($"Not a readable {formatName} document: {name}: {e.Message}", e);
            }
            var issues = new List<LoadIssue>(scan?.Issues ?? new List<LoadIssue>());
            if (!repair && issues.Count > 0) throw new InvalidIriException(issues);
            var source = scan?.Text ?? text;
            List<RdfTriple> triples;
            try
            {
                if (format == RdfFormat.RdfXml)
                {
                    source = DocumentLimits.ExpandEntities(source);
                    DocumentLimits.CheckXmlNesting(source);
                    RequireQualifiedRoot(source);
                }
                triples = RdfParsers.Parse(source, format.Value, baseIri, options.AllowRemoteContexts);
            }
            catch (Exception e) when (e is not UnreadableDocumentException)
            {
                throw new UnreadableDocumentException($"Not a readable {formatName} document: {name}: {e.Message}", e);
            }
            var raw = new PassGraph(triples);
            // lines of invalid literals as the reference names them: Turtle and RDF/XML from a scan of the text; else,
            // and for what the scan cannot place, searched in the text as written (repaired JSON-LD is written anew)
            var literalLines = LiteralLines.Find(format.Value, source, raw.Triples);
            issues.AddRange(LiteralCheck.Check(raw.Triples, format == RdfFormat.JsonLd ? text : source, literalLines));
            foreach (var issue in issues) options.OnIssue?.Invoke(issue);
            if (issues.Count > 0 && !options.Quiet)
            {
                AlpsLogging.Logger(typeof(PassDocument)).LogWarning("Loaded {Name} with {Count} issue(s); first: {First}",
                    name.Length > 0 ? name : "a document", issues.Count, issues[0].Message);
            }
            var declared = raw.Subjects(Type, RdfTerm.Iri(Owl + "Ontology")).Where(s => s.IsIri).Select(s => s.Value)
                .OrderBy(s => s, StringComparer.Ordinal).ToList();
            var doc = new PassDocument(raw, declared.Count > 0 ? declared[0] : baseIri, issues);
            doc.strictIris = options.IriHandling == IriHandling.Strict;
            doc.remoteContexts = options.AllowRemoteContexts;
            var validation = options.Validation;
            if (validation != null)
            {
                doc.ValidationOptions = validation;
                if (validation.ValidateOnLoad && validation.Enabled) validation.OnReport(doc.Validate());
            }
            return doc;
        }

        // ---------------------------------------------------------------- reading

        /// <summary>
        /// The document's own statements, without inferences. Change it preferably through the element views; direct
        /// changes are noticed (the inferred graph and the views follow them).
        /// </summary>
        public PassGraph RawGraph => raw;

        /// <summary>The document's statements plus inferences over the bundled ontologies (read only).</summary>
        public PassGraph Graph
        {
            get
            {
                NoticeDirectChanges();
                if (inferred == null)
                {
                    inferred = Hierarchy.Materialize(raw, Hierarchy);
                    inferredVersion = raw.Version;
                }
                return inferred;
            }
        }

        /// <summary>The class and property hierarchies: the ontologies' plus the document's own hierarchy statements.</summary>
        internal Hierarchy Hierarchy
        {
            get
            {
                NoticeDirectChanges();
                return hierarchyCache ??= Hierarchy.For(raw);
            }
        }

        /// <summary>
        /// Changes made directly in the raw graph (not through the views) are noticed by its version: then the
        /// inferences, the hierarchy and the views are all recomputed.
        /// </summary>
        private void NoticeDirectChanges()
        {
            if (raw.Version == knownVersion) return;
            views.Clear();
            hierarchyCache = null;
            inferred = null;
            knownVersion = raw.Version;
        }

        /// <summary>
        /// A number that grows with every change of the document's statements; equal numbers mean an unchanged
        /// document. Changes made directly in <see cref="RawGraph"/> count too.
        /// </summary>
        public long Revision => raw.Version;

        /// <summary>The process models of the document, sorted by IRI.</summary>
        public IReadOnlyList<ProcessModel> ProcessModels => Elements<ProcessModel>();

        /// <summary>All PASS elements described in this document, sorted by IRI.</summary>
        public IReadOnlyList<PassElement> Elements() => Elements<PassElement>();

        /// <summary>All PASS elements of a kind described in this document, e.g. <c>Elements&lt;Subject&gt;()</c>, sorted by IRI.</summary>
        public IReadOnlyList<T> Elements<T>() where T : PassElement
        {
            var result = new List<T>();
            foreach (var node in Graph.Subjects(Type, ElementClass))
            {
                if (!node.IsIri || raw.CountMatches(node, null, null) == 0) continue;
                if (View(node.Value) is T view) result.Add(view);
            }
            result.Sort((a, b) => string.CompareOrdinal(a.Iri, b.Iri));
            return result;
        }

        /// <summary>The element with this IRI, if the document has a PASS element there.</summary>
        public PassElement? Element(string iri) =>
            Graph.Contains(RdfTerm.Iri(iri), Type, ElementClass) ? View(iri) : null;

        /// <summary>The element whose hasModelComponentID equals the id; with several, the one with the smallest IRI.</summary>
        public PassElement? ElementById(string id) => ElementById<PassElement>(id);

        /// <summary>
        /// The element of the given kind whose hasModelComponentID equals the id, for example
        /// <c>ElementById&lt;Subject&gt;("Customer")</c>; if several have it, the one with the smallest IRI. Null if no
        /// element of that kind has the id.
        /// </summary>
        public T? ElementById<T>(string id) where T : PassElement
        {
            // With several matches (IDs are only unique by convention) the one with the smallest IRI, so the result
            // does not depend on the order of the statements.
            T? best = null;
            foreach (var q in raw.Find(null, IdProperty, null).ToList())
            {
                if (!q.Subject.IsIri || !q.Object.IsLiteral || q.Object.Value != id) continue;
                if (View(q.Subject.Value) is T view && (best == null || string.CompareOrdinal(view.Iri, best.Iri) < 0)) best = view;
            }
            return best;
        }

        /// <summary>The label of any resource, e.g. a class the model defines (rdfs:label, else hasModelComponentLabel).</summary>
        public string? LabelOf(string iri)
        {
            foreach (var p in new[] { "http://www.w3.org/2000/01/rdf-schema#label", StandardPass.hasModelComponentLabel })
            {
                var labels = raw.Objects(RdfTerm.Iri(iri), RdfTerm.Iri(p)).Where(o => o.IsLiteral).Select(o => o.Value)
                    .OrderBy(v => v, StringComparer.Ordinal).ToList();
                if (labels.Count > 0) return labels[0];
            }
            return null;
        }

        // ---------------------------------------------------------------- editing

        /// <summary>Adds a new, empty process model. New elements get the IRI <c>&lt;base IRI&gt;#&lt;id&gt;</c>.</summary>
        public ProcessModel CreateProcessModel(string id) => (ProcessModel)CreateElement(id, StandardPass.PASSProcessModel);

        // ---------------------------------------------------------------- validation

        /// <summary>Which checks <see cref="Validate()"/> runs, and whether validation runs on load and save.</summary>
        public ValidationOptions ValidationOptions
        {
            get => validationOptions;
            set => validationOptions = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Checks the document with its <see cref="ValidationOptions"/> and returns what was found; never changes it.</summary>
        public ValidationReport Validate() => Validate(validationOptions);

        /// <summary>
        /// Checks the document with the given options and returns what was found; never changes it. While the document
        /// is unchanged (see <see cref="Revision"/>), validating again with options that run the same checks, rules and
        /// minimum severity returns the previous report.
        /// </summary>
        public ValidationReport Validate(ValidationOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            var log = AlpsLogging.Logger(typeof(PassDocument));
            var revision = Revision;
            if (lastValidation != null && lastValidationRevision == revision && options.SameChecks(lastValidationOptions!))
            {
                log.LogDebug("Validation reused: the document has not changed since it was validated with these checks");
                return lastValidation;
            }
            var started = System.Diagnostics.Stopwatch.StartNew();
            var report = Validator.Validate(this, options);
            lastValidation = report;
            lastValidationRevision = revision;
            lastValidationOptions = options;
            log.LogDebug("Validated in {Milliseconds} ms: {Errors} error(s), {Warnings} warning(s), {Findings} finding(s) in all",
                started.ElapsedMilliseconds, report.Errors.Count, report.Warnings.Count, report.Issues.Count);
            return report;
        }

        /// <summary>
        /// The report of the last validation, if the document has not changed since (see <see cref="Revision"/>); null
        /// if it was never validated or has changed. Lets a later step (such as a model check) skip validating again.
        /// </summary>
        public ValidationReport? CurrentValidation => lastValidationRevision == Revision ? lastValidation : null;

        // ---------------------------------------------------------------- saving

        /// <summary>
        /// The document in a format. By default links are written in both directions (see <see cref="Api.Links"/>);
        /// <see cref="Links.AsStated"/> writes exactly the document's statements.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The document cannot be written in this format, as in Java: RDF/XML needs every property IRI to end in an XML
        /// name (split as Jena splits it) after a namespace Jena accepts, such as not <c>urn:x-props:</c>, and no IRI
        /// or literal with a character XML 1.0 does not allow (U+0000-U+0008, U+000B, U+000C, U+000E-U+001F, U+FFFE,
        /// U+FFFF); <see cref="RdfFormat.CanonicalTurtle"/> needs the blank nodes to form trees and language tags
        /// Turtle can write.
        /// </exception>
        public string Serialize(RdfFormat format, Links links = Links.BothDirections)
        {
            var graph = links == Links.BothDirections ? Hierarchy.WithInverseLinks(raw, Hierarchy) : raw;
            return format == RdfFormat.CanonicalTurtle ? CanonicalTurtleOf(graph) : RdfWriters.Write(graph, format, prefixes);
        }

        /// <summary>
        /// The content hash: the lowercase hexadecimal SHA-256 of the document in
        /// <see cref="RdfFormat.CanonicalTurtle"/> with the default save options (links in both directions). Equal
        /// documents have equal hashes, in every PASS library, whatever file format and statement order they were
        /// loaded from; any change of a statement changes it.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The document's blank nodes do not form trees, or it has a language tag Turtle cannot write (see
        /// <see cref="RdfFormat.CanonicalTurtle"/>).
        /// </exception>
        public string ContentHash() => CanonicalTurtle.Sha256(Serialize(RdfFormat.CanonicalTurtle));

        /// <summary>The statements with links in both directions, as <see cref="Serialize"/> writes them by default.</summary>
        internal IReadOnlyList<RdfTriple> StatementsInBothDirections() => Hierarchy.WithInverseLinks(raw, Hierarchy).Triples;

        /// <summary>A new document with these statements (for changed copies of a document).</summary>
        internal static PassDocument FromStatements(IEnumerable<RdfTriple> statements, string baseIri) =>
            new PassDocument(new PassGraph(statements), baseIri);

        /// <summary>The default save statements as canonical terms (for <see cref="PassMerge"/>).</summary>
        internal List<CanonicalTurtle.Terms> CanonicalTerms() =>
            CanonicalTurtle.StatementTerms(Hierarchy.WithInverseLinks(raw, Hierarchy));

        private string CanonicalTurtleOf(PassGraph graph) =>
            CanonicalTurtle.Write(graph, ProcessModels.Select(m => m.Iri).ToList());

        /// <summary>
        /// Where the document was opened or last saved with <see cref="SaveAs"/>; null for documents that were created,
        /// loaded or parsed.
        /// </summary>
        public IModelLocation? Location => origin?.Location;

        /// <summary>
        /// Whether the document has changes that are not stored at its <see cref="Location"/>. True for a document
        /// without a location.
        /// </summary>
        public bool HasUnsavedChanges => origin == null || storedRevision != Revision;

        /// <summary>
        /// Saves the document back to its <see cref="Location"/>. Does nothing without changes
        /// (<see cref="HasUnsavedChanges"/>). Validates first if the <see cref="ValidationOptions"/> say so.
        /// </summary>
        /// <exception cref="ConcurrentChangeException">
        /// Someone else changed the stored model since the document was opened or last saved. Nothing is written then, and
        /// <see cref="MergeWithStored"/> helps.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// The document has no location (use <see cref="SaveAs"/>), or the location returned no revision.
        /// </exception>
        /// <exception cref="IOException">
        /// Validation before saving found errors, the document cannot be written in the location's format, or the
        /// location cannot be written.
        /// </exception>
        public void Save()
        {
            var from = RequireOrigin();
            if (HasUnsavedChanges) Store(from.Location, from.Stored.Revision);
        }

        /// <summary>
        /// Saves the document to a location, replacing what is stored there, and makes it the document's
        /// <see cref="Location"/>. With the document's own location it overwrites the changes of others. If it fails,
        /// the document keeps its location.
        /// </summary>
        /// <exception cref="IOException">
        /// Validation before saving found errors, the document cannot be written in the location's format, or the
        /// location cannot be written.
        /// </exception>
        /// <exception cref="InvalidOperationException">The location returned no revision.</exception>
        public void SaveAs(IModelLocation location) =>
            Store(location ?? throw new ArgumentNullException(nameof(location)), null);

        private void Store(IModelLocation location, string? expectedRevision)
        {
            var format = location.Format;
            var content = ContentToSave(format, Links.BothDirections);
            var revision = location.Write(content, expectedRevision);
            // Without a revision, the next save would overwrite the changes of others unnoticed.
            if (string.IsNullOrEmpty(revision)) throw new InvalidOperationException("The location gave no revision: " + location.Name);
            origin = new Origin(location, new StoredModel(content, format, BaseIri, revision));
            storedRevision = Revision;
        }

        /// <summary>
        /// Merges this document with the model stored at its <see cref="Location"/> now, after <see cref="Save()"/>
        /// failed with a <see cref="ConcurrentChangeException"/>: the base is the state that was opened or last saved,
        /// <c>ours</c> this document, <c>theirs</c> the stored one (see <see cref="PassMerge"/>). This document is not
        /// changed and nothing is stored. The merged document has the same location: look at the conflicts, then
        /// <see cref="Save()"/> it.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The document has no location, or one of the documents cannot be merged (see <see cref="PassMerge.ThreeWay"/>).
        /// </exception>
        /// <exception cref="FileNotFoundException">The stored model no longer exists.</exception>
        /// <exception cref="IOException">The location cannot be read, for example because a server does not answer.</exception>
        /// <exception cref="UnreadableDocumentException">The model stored now is not a readable RDF document.</exception>
        public MergeResult MergeWithStored()
        {
            var from = RequireOrigin();
            var now = from.Location.Read();
            var result = PassMerge.ThreeWay(Reload(from.Stored, from.Location.Name), this, Reload(now, from.Location.Name));
            var merged = result.Merged;
            merged.origin = new Origin(from.Location, now);
            merged.validationOptions = validationOptions;
            merged.strictIris = strictIris;
            merged.remoteContexts = remoteContexts;
            return result;
        }

        /// <summary>Reads a stored state for a merge: like the document, but without logging, telling listeners or validating.</summary>
        private PassDocument Reload(StoredModel stored, string name) => Parse(stored.Content, new ParseOptions
        {
            Name = name,
            Format = stored.Format,
            BaseIri = stored.BaseIri,
            IriHandling = strictIris ? IriHandling.Strict : IriHandling.Repair,
            AllowRemoteContexts = remoteContexts,
            Quiet = true,
        });

        private Origin RequireOrigin() =>
            origin ?? throw new InvalidOperationException("The document has no location; use SaveAs");

        private sealed class Origin
        {
            public Origin(IModelLocation location, StoredModel stored)
            {
                Location = location;
                Stored = stored;
            }

            public IModelLocation Location { get; }

            public StoredModel Stored { get; }
        }

        /// <summary>
        /// Saves a copy of the document to a file, as UTF-8; its <see cref="Location"/> and
        /// <see cref="HasUnsavedChanges"/> stay as they are. The format defaults to the one the file name suggests; links are written in
        /// both directions unless <see cref="SaveOptions.Links"/> is <see cref="Links.AsStated"/>. With the document's
        /// <see cref="ValidationOptions"/>, it is validated first and, with
        /// <see cref="Api.ValidationOptions.RejectSaveWithErrors"/>, not saved if it has errors. The text is produced
        /// first, so a failure leaves an existing file intact.
        /// </summary>
        /// <exception cref="IOException">
        /// Validation before saving found errors, the document cannot be written in the format (see
        /// <see cref="Serialize"/>; the file is then left as it was), or the file cannot be written.
        /// </exception>
        public void Save(string path, SaveOptions? options = null)
        {
            var format = options?.Format ?? RdfFormats.FromFileName(path)
                ?? throw new ArgumentException($"Cannot tell the format from the file name: {path}", nameof(path));
            Save(path, format, options);
        }

        /// <summary>
        /// Saves the document as UTF-8 in the given format, for example <see cref="RdfFormat.CanonicalTurtle"/>, whatever
        /// the file name (it wins over <see cref="SaveOptions.Format"/>). Otherwise as
        /// <see cref="Save(string, SaveOptions?)"/>.
        /// </summary>
        /// <exception cref="IOException">
        /// Validation before saving found errors, the document cannot be written in the format (see
        /// <see cref="Serialize"/>; the file is then left as it was), or the file cannot be written.
        /// </exception>
        public void Save(string path, RdfFormat format, SaveOptions? options = null) =>
            File.WriteAllBytes(path, ContentToSave(format, options?.Links ?? Links.BothDirections));

        /// <summary>The bytes to save, after validating as the <see cref="ValidationOptions"/> say.</summary>
        private byte[] ContentToSave(RdfFormat format, Links links)
        {
            var validation = validationOptions;
            if (validation.ValidateOnSave && validation.Enabled)
            {
                var report = Validate();
                validation.OnReport(report);
                if (validation.RejectSaveWithErrors && !report.Conforms)
                {
                    throw new IOException($"Not saved: validation found {report.Errors.Count} error(s)\n{report}");
                }
            }
            try
            {
                return new UTF8Encoding(false).GetBytes(Serialize(format, links));
            }
            catch (InvalidOperationException e)
            {
                throw new IOException(e.Message, e);
            }
        }

        // ---------------------------------------------------------------- internals for the views

        internal PassElement View(string iri)
        {
            _ = Graph; // brings the views up to date with direct edits
            if (!views.TryGetValue(iri, out var view)) views[iri] = view = SelectView(iri)(this, iri);
            return view;
        }

        private Func<PassDocument, string, PassElement> SelectView(string iri)
        {
            var graph = Graph;
            var node = RdfTerm.Iri(iri);
            var matching = PassElement.ViewTypes.Where(v => graph.Contains(node, Type, RdfTerm.Iri(v.Type))).ToList();
            foreach (var (type, create) in matching)
            {
                if (!matching.Any(o => o.Type != type && Hierarchy.IsSubClassOf(o.Type, type))) return create;
            }
            return (d, i) => new PassElement(d, i);
        }

        /// <summary>
        /// Every change of the raw statements through the views ends here. <paramref name="keepInferences"/>: the
        /// inferred graph was brought up to date already (an added statement); otherwise it is recomputed when next read.
        /// </summary>
        private void Changed(bool hierarchyChanged, bool keepInferences = false)
        {
            if (!keepInferences) inferred = null;
            else inferredVersion = raw.Version;
            knownVersion = raw.Version;
            if (hierarchyChanged)
            {
                hierarchyCache = null;
                views.Clear();
            }
        }

        internal void Add(RdfTerm subject, string predicate, RdfTerm obj)
        {
            NoticeDirectChanges();
            var p = RdfTerm.Iri(predicate);
            if (!raw.Add(subject, p, obj)) return;
            // An added statement only adds what it entails itself, so the inferences are extended instead of
            // recomputed; hierarchy statements change the hierarchy itself and need the full recomputation.
            var hierarchyChanged = Hierarchy.HierarchyProperties.Contains(predicate);
            var incremental = inferred != null && !hierarchyChanged;
            if (incremental) Hierarchy.InferFrom(new RdfTriple(subject, p, obj), hierarchyCache ?? Hierarchy, inferred!);
            // a new type changes the view of that element only
            if (predicate == Hierarchy.RdfType) views.Remove(subject.Value);
            Changed(hierarchyChanged, incremental);
        }

        /// <summary>Removals recompute the inferences (when next read): what a removed statement entailed may still follow from others.</summary>
        internal void Remove(RdfTerm subject, string predicate, RdfTerm obj)
        {
            NoticeDirectChanges();
            var p = RdfTerm.Iri(predicate);
            if (!raw.Remove(subject, p, obj)) return;
            Withdrawn(new List<RdfTriple> { new RdfTriple(subject, p, obj) });
        }

        /// <summary>
        /// Every removal of raw statements through the views ends here: the inferences lose what only the removed
        /// statements entailed (see <c>Hierarchy.Withdraw</c>); hierarchy statements change the hierarchy itself and
        /// recompute everything.
        /// </summary>
        private void Withdrawn(List<RdfTriple> removed)
        {
            if (removed.Count == 0) return;
            if (removed.Any(q => Hierarchy.HierarchyProperties.Contains(q.Predicate.Value)))
            {
                Changed(true);
                return;
            }
            if (inferred != null) Hierarchy.Withdraw(removed, raw, hierarchyCache ?? Hierarchy, inferred);
            foreach (var q in removed) if (q.Predicate.Value == Hierarchy.RdfType) views.Remove(q.Subject.Value);
            Changed(false, inferred != null);
        }

        /// <summary>
        /// Removes <c>subject prop object</c> (null: any) in every form the document states it: directly, with a
        /// sub-property, or in the inverse direction. Otherwise the inference would bring it back.
        /// </summary>
        internal void RemoveLinks(string? subjectIri, string prop, RdfTerm? obj)
        {
            var hierarchy = Hierarchy;
            var subject = subjectIri == null ? null : RdfTerm.Iri(subjectIri);
            var removed = new List<RdfTriple>();
            foreach (var stated in raw.Predicates())
            {
                foreach (var e in hierarchy.Entailed(stated.Value))
                {
                    if (e.Property != prop) continue;
                    if (!e.Inverse) removed.AddRange(raw.Find(subject, stated, obj));
                    else if (obj == null || !obj.IsLiteral) removed.AddRange(raw.Find(obj, stated, subject));
                }
            }
            foreach (var q in removed) raw.Remove(q);
            // nothing removed (such as clearing the source of a new transition): the inferences stay valid
            Withdrawn(removed);
        }

        internal string NewIri(string id)
        {
            var local = new StringBuilder();
            for (var i = 0; i < id.Length; i++)
            {
                var category = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(id, i);
                var pair = char.IsHighSurrogate(id[i]) && i + 1 < id.Length && char.IsLowSurrogate(id[i + 1]);
                var ok = id[i] == '_' || id[i] == '.' || id[i] == '-' || IsLetterOrNumber(category);
                if (ok) local.Append(id, i, pair ? 2 : 1);
                else local.Append('_');
                if (pair) i++;
            }
            var b = BaseIri.EndsWith("#", StringComparison.Ordinal) || BaseIri.EndsWith("/", StringComparison.Ordinal) ? BaseIri : BaseIri + "#";
            return b + local;
        }

        private static bool IsLetterOrNumber(System.Globalization.UnicodeCategory c) =>
            c == System.Globalization.UnicodeCategory.UppercaseLetter || c == System.Globalization.UnicodeCategory.LowercaseLetter
            || c == System.Globalization.UnicodeCategory.TitlecaseLetter || c == System.Globalization.UnicodeCategory.ModifierLetter
            || c == System.Globalization.UnicodeCategory.OtherLetter || c == System.Globalization.UnicodeCategory.DecimalDigitNumber
            || c == System.Globalization.UnicodeCategory.LetterNumber || c == System.Globalization.UnicodeCategory.OtherNumber;

        /// <summary><c>baseId</c> itself if no element has its IRI yet, else <c>baseId_2</c>, <c>baseId_3</c> and so on.</summary>
        internal string FreshId(string baseId)
        {
            var id = baseId;
            for (var n = 2; raw.Mentions(RdfTerm.Iri(NewIri(id))); n++) id = $"{baseId}_{n}";
            return id;
        }

        /// <summary>A new element with the given type and hasModelComponentID.</summary>
        internal PassElement CreateElement(string id, string typeIri)
        {
            var node = RdfTerm.Iri(NewIri(id));
            if (raw.CountMatches(node, null, null) > 0) throw new InvalidOperationException($"An element with IRI {node.Value} already exists");
            Add(node, Hierarchy.RdfType, RdfTerm.Iri(Owl + "NamedIndividual"));
            Add(node, Hierarchy.RdfType, RdfTerm.Iri(typeIri));
            Add(node, IdProperty.Value, RdfTerm.Literal(id));
            return View(node.Value);
        }

        /// <summary>Removes an element, the parts only it contains and its dependents, and every statement about them.</summary>
        internal void Delete(PassElement element)
        {
            var outside = new HashSet<string>(element.Ancestors().Select(e => e.Iri), StringComparer.Ordinal);
            var doomed = new Dictionary<string, PassElement>(StringComparer.Ordinal) { [element.Iri] = element };
            var order = new List<string> { element.Iri };
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (var iri in order.ToList())
                {
                    var d = doomed[iri];
                    foreach (var dependent in d.Dependents())
                    {
                        if (doomed.ContainsKey(dependent.Iri)) continue;
                        doomed[dependent.Iri] = dependent;
                        order.Add(dependent.Iri);
                        changed = true;
                    }
                    foreach (var part in d.Parts())
                    {
                        if (doomed.ContainsKey(part.Iri) || outside.Contains(part.Iri)) continue;
                        if (part.Containers.All(c => doomed.ContainsKey(c.Iri) || outside.Contains(c.Iri)))
                        {
                            doomed[part.Iri] = part;
                            order.Add(part.Iri);
                            changed = true;
                        }
                    }
                }
            }
            NoticeDirectChanges();
            var removed = new List<RdfTriple>();
            foreach (var iri in order)
            {
                var node = RdfTerm.Iri(iri);
                removed.AddRange(raw.Find(node, null, null));
                removed.AddRange(raw.Find(null, null, node));
                views.Remove(iri);
            }
            foreach (var q in removed) raw.Remove(q);
            Withdrawn(removed);
        }

        /// <summary>
        /// RDF/XML needs a namespaced root element (rdf:RDF or a typed node); a parser could otherwise read any other
        /// XML file, such as an HTML export, as an empty model.
        /// </summary>
        private static void RequireQualifiedRoot(string text)
        {
            var start = DocumentLimits.AfterProlog(text);
            var end = start < text.Length && text[start] == '<' ? text.IndexOf('>', start) : -1;
            if (end < 0) return;
            var name = start + 1;
            while (name < end && !char.IsWhiteSpace(text[name]) && text[name] != '/') name++;
            var root = text.Substring(start + 1, name - start - 1);
            if (root.Length > 0 && root.IndexOf(':') < 0 && !Regex.IsMatch(text.Substring(name, end - name), "\\sxmlns\\s*="))
            {
                throw new FormatException($"the root element <{root}> has no namespace");
            }
        }
    }
}

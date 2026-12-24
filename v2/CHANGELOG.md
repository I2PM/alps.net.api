# Changelog

## Unreleased

- New: the canonical Turtle form, `RdfFormat.CanonicalTurtle`, which every PASS library writes byte for byte the same
  for the same model: one statement per line, sorted, fixed prefixes, blank node names computed from their content;
  made for git diffs and merges (alps.conformance's FORMAT.md, `canonical.ttl`). Reading it is reading Turtle; no file
  extension selects it. New: `doc.Save(path, format, options)` saves in a named format, whatever the file name.
  New: `doc.ContentHash()`, the lowercase hexadecimal SHA-256 of the canonical form, equal for equal models in every
  library. A document whose blank nodes do not form trees, or with a language tag Turtle cannot write (such as
  `en_US`, possible from RDF/XML), is refused (`InvalidOperationException`; `Save` throws an `IOException` and leaves
  the file as it was). There is no command line in C#; the Java, Python, TypeScript and Rust
  libraries have one.
- New: `PassMerge.ThreeWay(baseDocument, ours, theirs)`, a three-way merge of PASS models (`MergeResult` with
  `Merged`, `Conflicts` and `IsClean`), with conflicts of the kinds `Value`, `Deleted` and `Invalid`
  (`MergeConflict.Text` is the line all PASS libraries write; alps.conformance's FORMAT.md, merges). There is no
  command line in C#; for git's merge driver use the `merge` command of the Java, Python, TypeScript or Rust library
  (see the README).
- New: `PassDocument.Open(location)` opens a model from where it is stored and `doc.Save()` writes it back, but never
  over a change by someone else (`ConcurrentChangeException`); `doc.MergeWithStored()` combines both versions.
  `doc.SaveAs(location)` moves the document; `doc.Location` and `doc.HasUnsavedChanges` tell where it is stored and
  whether it has changed. `IModelLocation` stands for the place: files (`ModelLocation.Of`, `ModelLocation.File`),
  servers, or own kinds of storage by implementing it.
- New: models on a server. `PassDocument.Open("https://...")` works with triple stores that speak the SPARQL 1.1 Graph
  Store Protocol (tested with Apache Jena Fuseki and Oxigraph) and with model files at any web address; `HttpLocation`
  takes `ModelCredentials` for servers with a login. No new dependencies.
- Saving in RDF/XML is refused (an error, nothing written), as in Java, if an IRI or literal has a character XML 1.0
  does not allow: U+0000-U+0008, U+000B, U+000C, U+000E-U+001F, U+FFFE, U+FFFF. Such a file could not be read back.
  The other formats still write it.
- Fix: values of `rdf:parseType="Literal"` in RDF/XML (`rdf:XMLLiteral`) are read as Jena reads them: the content as
  written, with its whitespace, without the `xmlns=""` that dotNetRDF added, namespace declarations where they are used,
  attributes sorted. dotNetRDF dropped the whitespace between elements. Found by the canonical form of
  alps.conformance's Example5.owl.
- New: [Getting started](docs/GETTING_STARTED.md), a tutorial whose program and output a test keeps up to date.
- The install instructions add the release folder as a package source, so the dependencies still come from nuget.org.
- New: `doc.ElementById<Subject>("Customer")` finds an element of a given kind by its ID, without a cast.
- New layers and behaviors get a priority number, as the PASS tools write it: layers 1, 2, ... in the order they are
  created in a process model (the highest existing number + 1), behaviors 1. Validation no longer reports
  `layer-priority` and `behavior-priority` for models built with the library. New: `Priority` can be set on behaviors
  and transitions.
- New: `AlpsTerms`, the same constants as `Alps`, for code outside the namespace `Alps.Api`, where `Alps` means the
  namespace (`Alps.hasSimpleSimDurationMeanValue` does not compile there).

## 1.1.1 (2026-12-16)

The first release of the new library, and the successor of alps.net.api 0.9.x under the same NuGet package id
(`alps.net.api`). It is a rewrite from scratch with a new API in the namespace `Alps.Api`; nothing of 0.9.x's API is
compatible, and 0.9.x stays available (folder `alps .net api` of this repository, NuGet 0.9.1.7). The version
follows alps.java.api 1.1.1, whose results it gives on the shared conformance suite,
[alps.conformance](https://github.com/I2PM/alps.conformance) (42 models and every editing scenario, byte for byte),
and on 30 real models.

- Load and save RDF/XML, JSON-LD, Turtle and N-Triples; RDF/XML and JSON-LD are told apart by content. dotNetRDF
  only parses: the library keeps its own graph, so IRIs and literals keep their exact lexical forms.
- Typed views for process models, layers, subjects, behaviors, states, transitions, conditions, message exchanges
  and message specifications, with kinds (enums) for their variants and C# names (`kind.ToConstantName()` gives the
  names of the other libraries).
- Reading through inference over the bundled Standard PASS 1.1.0 and ALPS 0.9.0 ontologies: class and property
  hierarchies and every inverse property, so links read from both ends. The inferences are kept up to date edit by
  edit (3,000 states created in about 0.4 s, 1,000 deletions in 0.2 s).
- Editing that keeps the model consistent, and cascading delete. Saving writes links in both directions by default
  (`Links.AsStated` for exact round trips).
- Tolerant loading: invalid IRIs are repaired the same way as in the other libraries and reported (or refused with
  `IriHandling.Strict`); literals that do not match their datatype are kept and reported, on the line Java names.
- Validation (`doc.Validate()`): structure (the bundled SHACL shapes), contradictions, link types, behavior and
  interaction checks, with Java's rules, severities and messages; reused while the document is unchanged
  (`Revision`, `CurrentValidation`); optionally on load or before saving.
- Snapshots (`model.Snapshot()`): immutable linked copies for fast runtime use, with timeouts read like Java's
  `Duration`.
- SiSi (`Alps.Api.Sisi`): the time, chance and cost simulation of the ALPS Visio add-in, with reports as text, CSV and
  HTML, and the add-in's model check (`ModelCheck`) with sections, advice and JSON. Java's number formatting and
  arithmetic are reproduced, so the numbers agree to the last digit.
- Logging through Microsoft.Extensions.Logging (`AlpsLogging.LoggerFactory`).
- Targets netstandard2.0 and net8.0; tested on .NET 8 and on .NET Framework 4.8.1 (64-bit and 32-bit, as in Visio
  add-ins). Number conversions are computed exactly, as .NET Framework's `double.Parse` and `"R"` format are not
  always correctly rounded or shortest.

Differences from Java that the conformance suite found while the library was written, all fixed:

- RDF/XML is decoded as Java decodes it: ISO-8859-1, US-ASCII and UTF-16 without a byte order mark (big-endian),
  and the common single-byte charsets (ISO-8859-x, windows-125x, KOI8, DOS and Mac code pages) with Java's tables,
  so unassigned bytes become U+FFFD; .NET's code pages pass them through or map some bytes differently.
- IRIs in Turtle and RDF/XML are read as written and resolved as in Jena; dotNetRDF's `System.Uri` percent-encoded
  non-ASCII characters (`#ÜberSubject`), lowercased hosts and dropped default ports.
- JSON-LD: only the default graph is read; named graphs were merged in.
- Language tags: any tag is read (dotNetRDF refused a whole RDF/XML document with a tag that is not well-formed
  BCP 47, such as `x` or `en_US`), in Jena's case (`EN-us` becomes `en-US`, `zh-hant-tw` `zh-Hant-TW`; dotNetRDF
  lowercased every tag). JSON-LD keeps exactly the values Jena keeps.
- Labels: sorted by language tag, per tag the smallest text; `Label` is the first English one, else the untagged
  one, else the first (the rule of all PASS libraries; Java's choice depended on the statement order).
- Saving as RDF/XML is refused, as in Java, when a property IRI does not end in an XML name (`…/9`) or its namespace
  is not one Jena accepts (`urn:x-props:`); the writer wrote XML that could not be read back.
- Durations as Java: Jena's limits of duration literals, and timeouts beyond the range of a Java `long` of seconds.
- Invalid literals are reported on the line Java names: in Turtle where the literal starts, in RDF/XML where its
  element ends, in repaired JSON-LD where the value is written.
- Validation: findings that tie in severity, rule and element are ordered by message; IRIs are split into
  namespace and local name as Jena does (an XML name at the end), so `…#1Subject` is not in the PASS namespace; an
  element used only as a predicate still counts as part of the document.

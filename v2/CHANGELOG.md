# Changelog

## Unreleased

Added:

- `ModelVerifier` (namespace `Alps.Api.Verification`) checks whether a model keeps the rules of the abstract model (the
  specification) it implements, with a report as text and JSON. Experimental, like the Java module alps-verification it
  follows (0.1.0-SNAPSHOT); without a command line.
- The ALPS ontology has the property `additionalGuardsAllowed` (true or false, default true) for states, behaviors and
  subjects: with false, a specification forbids an implementing model to add guards that can interrupt them. The
  constant is `Alps.additionalGuardsAllowed`.
- The bundled ALPS ontology is version 0.9.1 (so far 0.9.0): `implements` also for messages, POL states and POL
  transitions; deadline timer transitions and time values determined at runtime; `hasInactiveGuardTriggerHandling` for guards of
  individual states. The new terms are constants; there are no typed accessors for them yet.
- Validation rule `ignored-number`: a warning when a priority number, a maximum number of instances or a bound of a multi
  send or receive has a value that is not read as a number (such as `1.0` or `many`), so that it does not get lost
  unnoticed. `*` for an unlimited maximum or upper bound is fine.

Changed:

- The descriptions of the trigger transitions in the ALPS ontology no longer say that the origin must come before the
  target; that is the meaning of the precedence transitions, which are no longer called weaker than a trigger.
- The rules for reading models with mistakes are written down (FORMAT.md of alps.conformance, "Faulty elements") and hold in
  all PASS libraries now. This library already followed them:
  - An element with two unrelated types is read as the one that contains the other: process model, layer, subject, behavior,
    state, transition, condition, message exchange, message, in this order.
  - Of several values of a property only literals count, and the smallest text wins.
  - A number is an optional sign and the digits 0-9, within 32 bits.

Fixed:

- A behavior that is listed both in an extension and in the subject it extends (as the Visio add-in writes it, for tools
  that only know standard PASS) belongs to the extension. So far `behavior.Subject` gave whichever subject came first by
  IRI. The extended subject still lists the behavior; validation, `MatchingSends`/`MatchingReceives` and `SetMessage`
  accept both subjects.
- SiSi notes guard behaviors that belong to a subject directly, as in standard PASS without layers, and warns that the
  calculated times are debatable then, as it does for guard extensions.
- SiSi no longer reports a message as never sent or received in the SBD if an extension sorted after its subject, or a
  guard, a macro or a further behavior of the subject itself sends or receives it.

## 1.2.0 (2026-12-27)

Several people can work on one model now: models are opened from files or servers and saved back without overwriting
the changes of others, merged, and kept in git. Released together with the libraries for Java, Python, TypeScript and
Rust, which give the same results. No new dependencies
(only newer versions of two that dotNetRDF brings along, see Security).

New:

- `PassDocument.Open(location)` opens a model from where it is stored and `doc.Save()` writes it back, but never over a
  change by someone else (`ConcurrentChangeException`); `doc.MergeWithStored()` combines both versions.
  `doc.SaveAs(location)` moves the document; `doc.Location` and `doc.HasUnsavedChanges` tell where it is stored and
  whether it has changed. `IModelLocation` stands for the place: files (`ModelLocation.Of`, `ModelLocation.File`),
  servers, or own kinds of storage by implementing it.
- Models on a server: `PassDocument.Open("https://...")` works with triple stores that speak the SPARQL 1.1 Graph Store
  Protocol (tested with Apache Jena Fuseki and Oxigraph) and with model files at any web address. `HttpLocation` takes
  `ModelCredentials` for servers with a login.
- `PassMerge.ThreeWay(baseDocument, ours, theirs)`, a three-way merge of PASS models (`MergeResult` with `Merged`,
  `Conflicts` and `IsClean`) that reports conflicts of the kinds `Value`, `Deleted` and `Invalid`; `MergeConflict.Text`
  is the line all PASS libraries write.
- `RdfFormat.CanonicalTurtle`, a Turtle form that every PASS library writes byte for byte the same (one statement per
  line, sorted, fixed prefixes, blank node names from their content), for git; and `doc.ContentHash()`, the lowercase
  hexadecimal SHA-256 of that form, equal for equal models in every library. A document whose blank nodes do not form
  trees, or with a language tag Turtle cannot write (such as `en_US`, possible from RDF/XML), has no such form and is
  refused (`InvalidOperationException`; `Save` throws an `IOException` and leaves the file as it was).
- `doc.Save(path, format, options)` saves to a file in a named format, whatever the file name.
- `doc.ElementById<Subject>("Customer")` finds an element of a given kind by its ID, without a cast.
- `Priority` can be set on behaviors and transitions.
- `AlpsTerms`, the same constants as `Alps`, for code outside the namespace `Alps.Api`, where `Alps` means the
  namespace (`Alps.hasSimpleSimDurationMeanValue` does not compile there).
- Three tutorials: [Getting started](docs/GETTING_STARTED.md), [Working together](docs/WORKING_TOGETHER.md) and
  [Checking and simulating](docs/CHECK_AND_SIMULATE.md). Tests keep their code and output up to date.

There is no command line in C#; to convert files or as git's merge driver, use the one of the Java, Python, TypeScript
or Rust library (see the README).

Changed:

- New layers and behaviors get a priority number, as the PASS tools write it: layers 1, 2, ... in the order they are
  created in a process model (the highest existing number + 1), behaviors 1. Validation no longer reports
  `layer-priority` and `behavior-priority` for models built with the library.
- Saving in RDF/XML is refused (an error, nothing written), as in Java, if an IRI or literal has a character XML 1.0
  does not allow: U+0000-U+0008, U+000B, U+000C, U+000E-U+001F, U+FFFE, U+FFFF. Such a file could not be read back.
  The other formats still write it.
- `RdfFormat` has a new member; a `switch` over it may need a case for it.

Security (see [SECURITY.md](../SECURITY.md); the same in all PASS libraries):

- JSON-LD that refers to an external context is refused by default, because loading it contacts an address the document
  chooses. `LoadOptions.AllowRemoteContexts` allows it.
- Limits for files made to do harm: how much XML entities may add, how deep a document may be nested, and how many path
  steps SiSi calculates (`SiSiSettings.MaxPathSteps`). References to external or undefined XML entities make a document
  unreadable; they used to be left out silently.
- Fix: deeply nested documents, blank nodes nested thousands of levels deep, and subjects that extend each other in a
  circle (in SiSi) ended the whole process, because .NET cannot catch a stack overflow.
- Fix: long texts took quadratic time to load (20 seconds for 300 kB in RDF/XML, now a tenth of a second), and so did
  long chains of classes and numbers with very many digits.
- SiSi's CSV files: texts that a spreadsheet would run as a formula start with an apostrophe.
- The package names the versions of AngleSharp (1.5.0) and System.Net.Http (4.3.4) that fix known vulnerabilities, as
  dotNetRDF.Core 3.0.0 asks for older ones. It has a build for .NET Framework 4.7.2 now, so that projects there do not
  get the package System.Net.Http, which .NET Framework brings itself.

Fixed:

- RDF/XML values with a CDATA section, comment or processing instruction between other text (`a<![CDATA[b]]>c`) are
  read; dotNetRDF refused them. A document with anything after its root element is refused now, not cut off there.
- Loading documents on several threads at once is safe: they shared a cache that was not made for it.
- Values of `rdf:parseType="Literal"` in RDF/XML (`rdf:XMLLiteral`) are read as Jena reads them: the content as
  written, with its whitespace, without the `xmlns=""` that dotNetRDF added, namespace declarations where they are used,
  attributes sorted. dotNetRDF dropped the whitespace between elements. Found by the canonical form of
  alps.conformance's Example5.owl.
- The install instructions add the release folder as a package source, with its full path, so the dependencies still
  come from nuget.org and the folder is found from everywhere.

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

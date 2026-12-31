# Alps.Api (alps.net.api v2)

A C# library to load, inspect, edit, validate, simulate and save **subject-oriented process models** in the PASS
standard: the [Standard PASS ontology](https://github.com/I2PM/Standard-PASS-Ontology), extended by the
[Abstract Layered PASS ontology (ALPS_ONT)](https://github.com/MatthesElstermann/ALPS_ONT). It is the .NET
counterpart of [alps.java.api](https://github.com/I2PM/alps.java.api),
[alps.python.api](https://github.com/I2PM/alps.python.api),
[alps.typescript.api](https://github.com/I2PM/alps.typescript.api) and
[alps.rust.api](https://github.com/I2PM/alps.rust.api), built on [dotNetRDF](https://dotnetrdf.org/).

> **Version 1.2.0**. It implements Standard PASS 1.1.0 and ALPS 0.9.0 (unreleased changes: 0.9.1), and is released together with alps.java.api
> 1.2.0, whose results it gives on the shared conformance suite. See
> [CHANGELOG.md](https://github.com/I2PM/alps.net.api/blob/main/v2/CHANGELOG.md).

**New to the library?** Three short tutorials:

1. [Getting started](https://github.com/I2PM/alps.net.api/blob/main/v2/docs/GETTING_STARTED.md): build, save, open,
   check and walk through a small model (15 minutes)
2. [Working together](https://github.com/I2PM/alps.net.api/blob/main/v2/docs/WORKING_TOGETHER.md): several people
   on one model, with files, git or a server (10 minutes)
3. [Checking and simulating](https://github.com/I2PM/alps.net.api/blob/main/v2/docs/CHECK_AND_SIMULATE.md): find
   the mistakes in a model from another tool, and how long the process takes (10 minutes)

### Relation to alps.net.api 0.9.x

This library is the successor of alps.net.api 0.9.x and is published under the same NuGet package id,
`alps.net.api`, as a new major version: a rewrite from scratch with a new API in the namespace `Alps.Api` (assembly
`Alps.Api.dll`). Code written for 0.9.x (namespaces `alps.net.api.*`) does not compile against it unchanged; the
models it reads and writes are the same OWL files. 0.9.x stays available on NuGet (0.9.1.7) and in the
`alps .net api` folder of this repository; a project that is not ready to move stays on `0.9.*`.

## Installing

The package `alps.net.api.1.2.0.nupkg` is attached to the
[GitHub release v1.2.0](https://github.com/I2PM/alps.net.api/releases/tag/v1.2.0). Put it in a folder and use that
folder as a package source (its dependencies still come from nuget.org). Give the full path: NuGet does not look for
a relative path where you typed it.

```sh
dotnet nuget add source C:/full/path/to/folder --name alps-local     # once per computer
dotnet add package alps.net.api --version 1.2.0                      # in the folder of your project
```

(Once the package is on nuget.org, `dotnet add package alps.net.api --version 1.2.0` is enough.)

The package targets **net8.0**, **net472** (.NET Framework 4.7.2 and later, for example in Visio add-ins; tested on
4.8) and **netstandard2.0**. It depends on dotNetRDF.Core 3.0.0 and Microsoft.Extensions.Logging.Abstractions, and
names newer versions of two packages of dotNetRDF, AngleSharp and System.Net.Http, whose old ones have known
vulnerabilities.

## Quick start

Open a model, look around, change something and save it back to where it came from:

```csharp
using Alps.Api;

var doc = PassDocument.Open("order-process.owl");          // RDF/XML, JSON-LD, Turtle, N-Triples

foreach (var model in doc.ProcessModels)
{
    foreach (var subject in model.Subjects)
    {
        Console.WriteLine($"{subject.Label} {subject.Kind} {subject.IsStartSubject}");
        foreach (var state in subject.BaseBehavior?.States ?? Array.Empty<State>())
        {
            foreach (var t in state.OutgoingTransitions)
            {
                Console.WriteLine($"  {state.Label} {t.Kind} -> {t.Target?.Label} {t.MessageType?.Label} {t.Partner?.Label}");
            }
        }
    }
}

doc.ProcessModels[0].SetLabel("Order process", "en");
doc.Save();                                                 // never overwrites changes others made meanwhile
```

`PassDocument.Create` starts a new model, as the tutorial [Getting started](https://github.com/I2PM/alps.net.api/blob/main/v2/docs/GETTING_STARTED.md)
shows. More of what a document can do (with `using Alps.Api.Sisi;` for the simulation):

```csharp
// editing: elements are created by what contains them
var layer = doc.ProcessModels[0].CreateLayer("Extra");
var clerk = layer.CreateSubject("Clerk");
var sbd = clerk.CreateBaseBehavior("SBD_Clerk");
var work = sbd.CreateState("Work", StateKind.Do);           // the first state becomes the initial state
work.IsEndState = true;
work.SetValue(AlpsTerms.hasSimpleSimDurationMeanValue, "PT10M",
    "http://www.w3.org/2001/XMLSchema#dayTimeDuration");

// validation: the same checks, rules and messages as in the other PASS libraries
var report = doc.Validate();
foreach (var issue in report.Issues) Console.WriteLine($"{issue.Severity} {issue.Rule} {issue.Message}");
doc.ValidationOptions = ValidationOptions.Defaults().WithRejectSaveWithErrors(true).Without(Check.Interaction);

// snapshots: immutable plain objects for programs that read a model often (engines, simulators)
var snap = doc.ProcessModels[0].Snapshot();
foreach (var t in snap.Subject("Shop")?.BaseBehavior?.Transitions ?? Array.Empty<TransitionSnapshot>())
{
    Console.WriteLine($"{t.Name} {t.Source?.Name} -> {t.Target?.Name} {t.TimeoutDuration?.Milliseconds}");
}

// SiSi (SimpleSim): times, chances, costs and modelling findings, as in the Visio add-in and alps-sisi
var result = SiSi.Run(doc.ProcessModels[0]);
Console.WriteLine(result.Report());
Console.WriteLine(Reports.SubjectsCsv(result));

// the Model Check button: findings in the add-in's sections and advice; WithValidation() validates first
var check = ModelCheck.Run(doc.ProcessModels[0], ModelCheckOptions.Defaults().WithValidation());
Console.WriteLine(check);                                   // text for people
Console.WriteLine(check.ToJson());                          // the same for programs and agents

doc.Save("copy.owl");                                       // a copy; links in both directions (Links.AsStated: exactly the statements)
```

Names follow C# conventions (`subject.BaseBehavior`, `state.OutgoingTransitions`, `state.IsEndState = true`,
`StateKind.ChoiceSegmentPath`), but the concepts, kinds, rules and messages are those of the other libraries; where
they write a kind as a constant (`FULLY_SPECIFIED`, `RUNTIME_CHANCE`), `kind.ToConstantName()` gives the same text.

SiSi's `Severity` (`Note`, `Warning`, `Error`) is a different type than the validation's `Alps.Api.Severity`
(`Info`, `Warning`, `Error`); a file that imports both namespaces names them with an alias, e.g.
`using SisiSeverity = Alps.Api.Sisi.Severity;`.

## Features

- Safe with models from other people: files made to use up memory or to contact other computers are refused, see
  [SECURITY.md](https://github.com/I2PM/alps.net.api/blob/main/SECURITY.md).
- Load RDF/XML, JSON-LD, Turtle and N-Triples; RDF/XML and JSON-LD are told apart by content. Save in any of them,
  or in the canonical Turtle form shared by all PASS libraries, with a content hash (see below);
  as in Java, RDF/XML is refused (with an error, nothing written) for a property IRI that does not end in an XML name
  or whose namespace Jena does not accept (`urn:x-props:`), and for an IRI or literal with a character XML 1.0 does
  not allow (control characters other than tab, line feed and carriage return; U+FFFE, U+FFFF).
- Typed views for process models, layers, subjects, behaviors, states, transitions, conditions, message
  specifications and message exchanges, with kinds (enums) instead of a class per ontology class.
- Reading through inference over the Standard PASS 1.1.0 and ALPS 0.9.1 ontologies (class and property
  hierarchies, inverse properties), so links read from both ends.
- Editing that keeps the model consistent and writes what the PASS tools write; cascading delete.
- Tolerant loading: invalid IRIs are repaired the same way as in the other libraries and reported, or refused with
  `IriHandling.Strict`; values that do not match their datatype are kept and reported.
- Validation in five groups of checks (structure via the bundled SHACL shapes, contradictions, link types,
  behavior, interaction), with severities and stable rule names; on demand, on load or before saving.
  `doc.Validate()` reuses its last report while the document is unchanged (same checks, disabled rules and minimum
  severity); `doc.Revision` counts the changes and `doc.CurrentValidation` gives the still current report.
- Snapshots (`model.Snapshot()`): immutable copies of a model whose objects point to each other directly, without
  RDF or lookups, with matching sends and receives, and timeouts as durations read like Java's `Duration`. Safe to
  read from several threads.
- SiSi (`SiSi.Run(model or snapshot, settings)`, experimental, as in the other PASS libraries): the
  time/chance simulation of the ALPS Visio add-in: per subject the time of one run (with waiting for messages),
  waiting, billed and value stream (VSM) times, costs, element category times and the chances to end in each end
  state; reports as text, CSV and HTML (`Reports`). Java's number formatting and arithmetic are reproduced, so the
  numbers agree to the last digit whatever the machine's culture.
- The model check (`ModelCheck.Run(model, options)`), the add-in's Model Check button: SiSi with depth 2 (or 1 to 5
  with `WithDepth`), reporting only its findings, each in a `Section`: `Construction` (the structure is broken: fix
  these first), `Additional` (the communication between the subjects) and `RuntimeChance` (chances of paths and end
  states). The three checks build on each other: with `WithValidation()` the ontology validation runs first, and a
  validation made after the document's last change is reused instead of validating again (the report says so:
  `ValidationReused`); with validation errors SiSi does not run, since its results would not be meaningful, unless
  `SimulatingDespiteValidationErrors()`. The report gives advice what to do next, as text (`ToString()`) or as JSON
  (`ToJson()`, the same text as all PASS libraries write, see FORMAT.md of alps.conformance).
- Logging through Microsoft.Extensions.Logging: set `AlpsLogging.LoggerFactory` once at start-up. Loading with
  issues gives a warning; validation, its reuse, SiSi's subjects, findings and iterations are logged at Debug; a
  summary of every SiSi run and the model check's validation step at Information. Nothing is logged by default.
- `StandardPass` and `AlpsTerms`: the IRIs of all ontology terms, named as in the other libraries. (`AlpsTerms` is also
  called `Alps`, but outside the namespace `Alps.Api` that name means the namespace.)
- What the library needs from the ontologies is generated into the code (`tools/generate.mjs`), so nothing is
  parsed at startup.

## Canonical Turtle and the content hash

`RdfFormat.CanonicalTurtle` is a Turtle form that every PASS library (Java, Python, TypeScript, C#, Rust) writes byte
for byte the same for the same model, made for git: one statement per line, sorted, fixed prefixes, and blank node
names computed from their content. A change to a model is then a change of single lines, and merges rarely conflict
for no reason. The exact rules are in FORMAT.md of [alps.conformance](https://github.com/I2PM/alps.conformance).

```csharp
doc.Save("order.ttl", RdfFormat.CanonicalTurtle);           // no file extension selects it: name it
var text = doc.Serialize(RdfFormat.CanonicalTurtle);        // the same as text
var hash = doc.ContentHash();                               // lowercase hex SHA-256 of the canonical form
```

Reading the form is reading Turtle: load it like any `.ttl` file. `ContentHash()` is equal for equal models in every
library, whatever format and statement order they were loaded from, and any change of a statement changes it. A
document whose blank nodes do not form trees (a blank node that is the object of several statements, or that can
reach itself), or with a language tag that Turtle cannot write (such as `en_US`, possible in RDF/XML), has no
canonical form: `ContentHash()` and `Serialize` throw an `InvalidOperationException`, and `Save`
an `IOException`, leaving the file as it was. All models seen so far meet this.

The C# library has no command line. To convert files or print their hashes, use the command line of the Java, Python,
TypeScript or Rust library, or do it in code as above.

## Does a model implement its specification?

`ModelVerifier` (namespace `Alps.Api.Verification`) checks whether a model keeps the rules of the abstract model (the
specification) it implements. It is experimental, like the Java module alps-verification it follows (0.1.0-SNAPSHOT, not
released yet), and gives the same results and texts on the shared cases of alps.conformance.

```csharp
var specification = ModelVerifier.Choose(PassDocument.Open("specification.owl"));
var implementation = ModelVerifier.Choose(PassDocument.Open("implementation.owl"));
var report = ModelVerifier.Verify(specification, implementation);   // or with Mode.Strict
Console.WriteLine(report);                                          // or report.ToJson(), report.Result, report.Findings
```

What implements what is taken only from `abstract-pass-ont:implements` (for messages also from `rdfs:subClassOf`), never
guessed from names. Every finding names its rule (such as `B5`), the elements in both models and, for behavior, an example
run. The result is valid, not valid or not fully checked; it is never valid if something was skipped. With `Mode.OpenWorld`
(the default) unknown things give a warning, with `Mode.Strict` an error.

- If a file holds several models, `Choose(document, name)` takes the one with this IRI, ID or label.
- All extension layers apply together; `without: new[] { "layer" }` leaves layers out.
- If the specification implements another one, give both to `VerifyAll`: every pair gets its own report.

Its `Severity` is again a type of its own; see above for the alias. There is no command line for it in C#; the Java module
has one.

## Files, and other places

`PassDocument.Open` opens a model from the place where it is stored, and `Save()` writes it back there:

```csharp
var doc = PassDocument.Open("order.ttl");   // a file path or an https: address, e.g. from a configuration file
// ... edit ...
doc.Save();
```

`Save()` never overwrites the work of others. If the stored model has changed since it was opened, it writes nothing
and throws a `ConcurrentChangeException`; `MergeWithStored()` then combines both versions (see
[below](#merging-models-and-git)):

```csharp
try
{
    doc.Save();
}
catch (ConcurrentChangeException)
{
    var r = doc.MergeWithStored();          // my changes + what is stored now
    if (r.IsClean) r.Merged.Save();         // otherwise look at r.Conflicts first
}
```

Without changes (`HasUnsavedChanges`), `Save()` leaves the file alone. `.ttl` files are written in canonical Turtle,
the form made for git. `doc.SaveAs(ModelLocation.File(path))` moves a document to another place, replacing what is
there; `doc.Save(path)` writes a copy. For files, the check and the writing are two steps, so a change in the very
moment between them goes unnoticed.

### On a server

The location can also be the address of a model on a server; nothing else in the program changes:

```csharp
var doc = PassDocument.Open("https://server/dataset/data?graph=http%3A%2F%2Fexample.org%2Forder");
```

This is a named graph of a triple store that speaks the SPARQL 1.1 Graph Store Protocol, such as
[Apache Jena Fuseki](https://jena.apache.org/documentation/fuseki2/) or [Oxigraph](https://github.com/oxigraph/oxigraph)
(both are tested). `HttpLocation.Graph` builds the address, and takes a login if the server wants one:

```csharp
var order = HttpLocation.Graph("https://server/dataset/data", "http://example.org/order")
    .WithCredentials(ModelCredentials.Basic(user, password));      // or ModelCredentials.Bearer(token)
var doc = PassDocument.Open(order);
```

Any other web address of a model file works too; saving needs a server that accepts `PUT` there.

- **Changes of others** are noticed as with files: the library compares the model's content before writing. If the
  server sends an `ETag`, the write is bound to exactly that state; Fuseki and Oxigraph send none, so a change in the
  very moment between the check and the writing goes unnoticed.
- **Logins** are sent over HTTPS only, or to your own computer, and never to another address the server points to
  (`AllowPlainHttp()` permits plain HTTP). They do not belong into the address. `ModelCredentials.From(() => ...)` asks
  the user or renews a token.
- **Values** may come back written differently: Fuseki's database and Oxigraph store `007` as `7`; Oxigraph also stores
  `PT0H30M` as `PT30M` and `xsd:positiveInteger` as `xsd:integer`. The library does not take that for a change.
- **Waiting:** opening and saving block the calling thread, at most 60 seconds per request. They can be used on a UI
  thread, such as in an Office add-in, without a deadlock; the window does not react meanwhile.
- **Failures** are `IOException`s that say what is wrong; a missing model is a `FileNotFoundException`, as for files.
- On .NET Framework, TLS 1.2 is used even if the host program allows only older versions. .NET Framework cannot ask for
  a few unusual addresses, such as with `/../`, or, in a program made for a version before 4.5, `%2F` outside the query;
  the library then refuses instead of asking for another address. Graphs are not affected.

Other kinds of storage, such as a database, are added by implementing `IModelLocation`: a name, a format, and methods
that read and write a model as bytes with a revision. The rest of the program stays the same.

## Merging models, and git

`PassMerge.ThreeWay(baseDocument, ours, theirs)` combines two edits of one model: what either side added or removed
is added or removed, compared statement by statement (the direction of a link, the file format and the statement
order do not matter). Where the edits collide, it reports conflicts:

- `MergeConflictKind.Value`: both sides changed a value that can only have one, differently (a label in one language,
  a transition's target, a behavior's initial state, a duration, ...); the merged model then has both values;
- `MergeConflictKind.Deleted`: one side deleted an element the other side changed;
- `MergeConflictKind.Invalid`: the merged model has a validation error neither side had.

```csharp
var r = PassMerge.ThreeWay(baseDocument, ours, theirs);
foreach (var c in r.Conflicts) Console.WriteLine(c);  // VALUE <...#Customer> <...#hasModelComponentLabel> @en | base: ... | ours: ... | theirs: ...
r.Merged.Save("model.ttl", RdfFormat.CanonicalTurtle); // r.IsClean: no conflicts
```

A document the canonical form refuses cannot be merged (`InvalidOperationException`). The documents are not changed;
the merged one has ours' base IRI.

For git, a merge driver merges models statement by statement on `git merge` and `git pull`. The C# library has no
command line; use the `merge` command of the Java, Python, TypeScript or Rust library, which all merge alike. Keep the
models in canonical Turtle (`.ttl`) and tell git about the driver, for example with Java's:

```sh
# .gitattributes in the repository
*.ttl text eol=lf merge=pass

# once per clone (or in ~/.gitconfig)
git config merge.pass.name "PASS model merge"
git config merge.pass.driver "java -jar /path/to/alps-java-api-1.2.0-all.jar merge %O %A %B --path %P"
```

With conflicts, git marks the file as conflicted; the file holds the merged model with both values and lists the
conflicts in comments at the top. Fix it in any tool (also with this library), save, and `git add` it. Merge buttons
on GitHub or GitLab do not run merge drivers: merge such branches locally. The rules are specified in
alps.conformance's [FORMAT.md](https://github.com/I2PM/alps.conformance/blob/main/FORMAT.md), the same in every PASS
library.

## Same results as the other libraries

`tests/Alps.Api.Tests/ConformanceTests.cs` checks the library against the shared conformance suite,
[alps.conformance](https://github.com/I2PM/alps.conformance) (found next to this repository or through
`ALPS_CONFORMANCE`): for each of its 83 models how it reads, its load issues, its validation findings, its snapshot,
its SiSi reports (`subjects.csv`, `end-states.csv`, `findings.csv`) and its model check (`model-check.json`, and
`model-check-validated.json` with a reused validation), its canonical Turtle form and content hash, the
statements and the canonical form every editing scenario saves, and the result and conflicts of every merge case. Every file of
the reference must be produced and equal byte for byte. `RealModelsTests.cs` does the same for folders of real models
(see the comment in the file); on 2026-12-24 all 30 real models read, validate, snapshot, simulate and check the same
as in Java 1.2.0. The suite runs in CI (`.github/workflows/net-v2.yml`) on .NET 8 and .NET Framework 4.8.

Known differences (none of them occurs in the suite or the real models):

- Language tags are read as Jena reads them: any tag (also `x`, `en_US` or `123`, which dotNetRDF alone refuses), in
  Jena's case (`EN-us` becomes `en-US`). In JSON-LD, as in Jena, a value whose tag is not well-formed is dropped;
  only for tags used as keys of a language map (`@container: @language`) does dotNetRDF decide, which can differ.
  If one document writes the same tag in two cases that Jena keeps apart (`en_US` and `EN_us`), both are read in the
  case of the first.
- RDF/XML in UTF-8, UTF-16 and the common single-byte charsets (ISO-8859-x, windows-125x, KOI8, DOS and Mac code
  pages) is decoded exactly as Java decodes it. Other charsets that a file may declare (such as Shift_JIS or GBK) are
  decoded by .NET, which can differ from Java in rarely used bytes.
- dotNetRDF normalizes IRIs in Turtle and RDF/XML through `System.Uri` (non-ASCII characters percent-encoded, host
  lowercased, ...); the library maps them back to the IRIs as written, resolved as in Jena. Only if one document
  writes two IRIs that differ just in such a normalization (`http://X.org/a` and `http://x.org/a`, or `#%C3%9C` and
  `#Ü`) can they be read in dotNetRDF's form, where Jena keeps them apart.
- In RDF/XML, dotNetRDF reads a value of nothing but white space as empty (except from a CDATA section); Jena keeps it.

## Development

```sh
dotnet build                     # netstandard2.0, net472 and net8.0, no warnings
dotnet test                      # unit tests and the conformance suite, on .NET 8 and (on Windows) .NET Framework 4.8
dotnet test -f net48 -- RunConfiguration.TargetPlatform=x86   # .NET Framework in a 32-bit process, as in 32-bit Office
ALPS_COMPARE="<models>=<expected>;..." dotnet test --filter RealModels   # real models, see RealModelsTests.cs
ALPS_SERVERS="<graph store address>;<address>|<user>|<password>" dotnet test --filter RealServers   # test servers, see RealServersTests.cs
node tools/generate.mjs          # after replacing an ontology or the shapes in resources/
java tools/JavaCharsets.java     # Java's tables of single-byte charsets (Generated/JavaCharsets.cs)
dotnet pack -c Release src/Alps.Api   # the NuGet package
```

Requires the .NET 8 SDK; the .NET Framework 4.8 tests need Windows with the .NET Framework 4.8 targeting pack
(installed with Visual Studio or the .NET Framework 4.8 Developer Pack). The library targets **netstandard2.0**,
**net472** and **net8.0**, so it can be used from .NET 8 and later as well as from .NET Framework 4.7.2 and later (for
example in Visio add-ins). On 2026-12-24 all tests and the 30 real models passed on .NET 8 and on .NET Framework 4.8.1, with results
identical to Java (32-bit .NET Framework was last checked on 2026-12-10). The conversions between numbers and text that SiSi needs Java-identical are
computed exactly, as .NET Framework's own (`double.Parse`, the `"R"` format) are not always exact.

## Related projects

- [alps.java.api](https://github.com/I2PM/alps.java.api), the reference implementation, with alps-sisi
- [alps.python.api](https://github.com/I2PM/alps.python.api),
  [alps.typescript.api](https://github.com/I2PM/alps.typescript.api) and
  [alps.rust.api](https://github.com/I2PM/alps.rust.api), the Python, TypeScript and Rust counterparts, all version 1.2.0
- [alps.conformance](https://github.com/I2PM/alps.conformance), the shared conformance suite
- [Standard PASS ontology](https://github.com/I2PM/Standard-PASS-Ontology),
  [ALPS_ONT](https://github.com/MatthesElstermann/ALPS_ONT)

## License

MIT, see [LICENSE](https://github.com/I2PM/alps.net.api/blob/main/LICENSE).

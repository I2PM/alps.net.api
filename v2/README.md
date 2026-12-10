# Alps.Api (alps.net.api v2)

A C# library to load, inspect, edit, validate, simulate and save **subject-oriented process models** in the PASS
standard: the [Standard PASS ontology](https://github.com/I2PM/Standard-PASS-Ontology), extended by the
[Abstract Layered PASS ontology (ALPS_ONT)](https://github.com/MatthesElstermann/ALPS_ONT). It is the .NET
counterpart of [alps.java.api](https://github.com/I2PM/alps.java.api),
[alps.python.api](https://github.com/I2PM/alps.python.api) and
[alps.typescript.api](https://github.com/I2PM/alps.typescript.api), built on
[dotNetRDF](https://dotnetrdf.org/).

This is a new major version, written from scratch alongside alps.net.api 0.9.x (the `alps .net api` folder of this
repository and the package on NuGet). 0.9.x stays as it is; v2 has its own namespace (`Alps.Api`) and assembly
(`Alps.Api.dll`), so both can be used side by side while moving over.

> **Status: in development (0.1.0-dev), not released.** Loading, inference, the typed views, editing, saving,
> validation, snapshots, SiSi and the model check work, and give exactly the results of the reference on the shared
> conformance suite and on 30 real models. The API may still change.

## Quick start

```csharp
using Alps.Api;
using Alps.Api.Sisi;

var doc = PassDocument.Load("order-process.owl");          // RDF/XML, JSON-LD, Turtle, N-Triples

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

// editing: elements are created by what contains them
var layer = doc.ProcessModels[0].CreateLayer("Extra");
var clerk = layer.CreateSubject("Clerk");
var sbd = clerk.CreateBaseBehavior("SBD_Clerk");
var work = sbd.CreateState("Work", StateKind.Do);           // the first state becomes the initial state
work.IsEndState = true;
work.SetValue("http://www.imi.kit.edu/abstract-pass-ont#hasSimpleSimDurationMeanValue", "PT10M",
    "http://www.w3.org/2001/XMLSchema#dayTimeDuration");

// validation: the same checks, rules and messages as in Java, Python and TypeScript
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

doc.Save("out.owl");                                        // links in both directions; Links.AsStated for exactly the statements
```

Names follow C# conventions (`subject.BaseBehavior`, `state.OutgoingTransitions`, `state.IsEndState = true`,
`StateKind.ChoiceSegmentPath`), but the concepts, kinds, rules and messages are those of the other libraries; where
they write a kind as a constant (`FULLY_SPECIFIED`, `RUNTIME_CHANCE`), `kind.ToConstantName()` gives the same text.

SiSi's `Severity` (`Note`, `Warning`, `Error`) is a different type than the validation's `Alps.Api.Severity`
(`Info`, `Warning`, `Error`); a file that imports both namespaces names them with an alias, e.g.
`using SisiSeverity = Alps.Api.Sisi.Severity;`.

## Features

- Load RDF/XML, JSON-LD, Turtle and N-Triples; RDF/XML and JSON-LD are told apart by content. Save in any of them.
- Typed views for process models, layers, subjects, behaviors, states, transitions, conditions, message
  specifications and message exchanges, with kinds (enums) instead of a class per ontology class.
- Reading through inference over the Standard PASS 1.1.0 and ALPS 0.9.0 ontologies (class and property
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
- SiSi (`SiSi.Run(model or snapshot, settings)`, experimental like its Java, Python and TypeScript ports): the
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
- `StandardPass` and `Alps`: the IRIs of all ontology terms, named as in the other libraries.
- What the library needs from the ontologies is generated into the code (`tools/generate.mjs`), so nothing is
  parsed at startup.

## Same results as the other libraries

`tests/Alps.Api.Tests/ConformanceTests.cs` checks the library against the shared conformance suite,
[alps.conformance](https://github.com/I2PM/alps.conformance) (found next to this repository or through
`ALPS_CONFORMANCE`): for each of its 28 models how it reads, its load issues, its validation findings, its snapshot,
its SiSi reports (`subjects.csv`, `end-states.csv`, `findings.csv`) and its model check (`model-check.json`, and
`model-check-validated.json` with a reused validation), and the statements every editing scenario saves. Every file of
the reference must be produced and equal byte for byte. `RealModelsTests.cs` does the same for folders of real models
(see the comment in the file); on 2026-12-10 all 30 real models read, validate, snapshot, simulate and check the same
as in Java.

Known difference: dotNetRDF lowercases language tags (`@de-DE` becomes `@de-de`), also in Turtle, so a saved file
can differ from what the other libraries write in the case of its language tags. Language tags are case-insensitive in
RDF, so the statements mean the same.

## Development

```sh
dotnet build                     # netstandard2.0 and net8.0, no warnings
dotnet test                      # unit tests and the conformance suite, on .NET 8 and (on Windows) .NET Framework 4.8
dotnet test -f net48 -- RunConfiguration.TargetPlatform=x86   # .NET Framework in a 32-bit process, as in 32-bit Office
ALPS_COMPARE="<models>=<expected>;..." dotnet test --filter RealModels   # real models, see RealModelsTests.cs
node tools/generate.mjs          # after replacing an ontology or the shapes in resources/
```

Requires the .NET 8 SDK; the .NET Framework 4.8 tests need Windows with the .NET Framework 4.8 targeting pack
(installed with Visual Studio or the .NET Framework 4.8 Developer Pack). The library targets **netstandard2.0** and
**net8.0**, so it can be used from .NET 8 and later as well as from .NET Framework 4.8 (for example in Visio
add-ins). On 2026-12-10 all tests and the 30 real models passed on .NET 8, on .NET Framework 4.8.1 in 64-bit and in
32-bit, with results identical to Java. The conversions between numbers and text that SiSi needs Java-identical are
computed exactly, as .NET Framework's own (`double.Parse`, the `"R"` format) are not always exact.

## Related projects

- [alps.java.api](https://github.com/I2PM/alps.java.api), the reference implementation, with alps-sisi
- [alps.python.api](https://github.com/I2PM/alps.python.api) and
  [alps.typescript.api](https://github.com/I2PM/alps.typescript.api), the Python and TypeScript counterparts
- [alps.conformance](https://github.com/I2PM/alps.conformance), the shared conformance suite
- [Standard PASS ontology](https://github.com/I2PM/Standard-PASS-Ontology),
  [ALPS_ONT](https://github.com/MatthesElstermann/ALPS_ONT)

## License

MIT, see [LICENSE](../LICENSE).

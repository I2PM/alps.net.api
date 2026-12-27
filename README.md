# alps.net.api

C# libraries to load, inspect, edit, validate, simulate and save **subject-oriented process models** in the PASS
standard: the [Standard PASS ontology](https://github.com/I2PM/Standard-PASS-Ontology), extended by the
[Abstract Layered PASS ontology (ALPS_ONT)](https://github.com/MatthesElstermann/ALPS_ONT).

This repository holds two libraries:

| Folder | Library | State |
|---|---|---|
| [`v2/`](v2/README.md) | **Alps.Api 1.2.0** (package `alps.net.api` 1.2.0, namespace `Alps.Api`) | current; netstandard2.0 and net8.0, tested on .NET Framework 4.8 |
| [`alps .net api/`](alps%20.net%20api) | alps.net.api 0.9.x (namespace `alps.net.api`) | the earlier library, no longer developed |

## The current library: v2

**[v2/README.md](v2/README.md)** describes it: installation, a quick start, the API, validation, snapshots, SiSi and
the model check. It is the .NET counterpart of [alps.java.api](https://github.com/I2PM/alps.java.api),
[alps.python.api](https://github.com/I2PM/alps.python.api),
[alps.typescript.api](https://github.com/I2PM/alps.typescript.api) and
[alps.rust.api](https://github.com/I2PM/alps.rust.api): all of them give exactly the same results on the shared
conformance suite, [alps.conformance](https://github.com/I2PM/alps.conformance), which the CI checks on every push.
New to it? Three tutorials show it step by step: [Getting started](v2/docs/GETTING_STARTED.md),
[Working together on a model](v2/docs/WORKING_TOGETHER.md) and
[Checking and simulating a model](v2/docs/CHECK_AND_SIMULATE.md).

Version 1.2.0 is on the [releases page](https://github.com/I2PM/alps.net.api/releases/tag/v1.2.0), with the NuGet
package `alps.net.api.1.2.0.nupkg` (see [Installing](v2/README.md#installing)).

Files made to use up memory or to contact other computers are refused: see [SECURITY.md](SECURITY.md).

## The earlier library: 0.9.x

alps.net.api 0.9.x (by Lukas Gnad, Tom Skirde and others; NuGet `alps.net.api` 0.9.1.7) provided in-memory PASS process
models that could be imported from OWL/RDF or created from scratch, with dynamic import of own ontology classes and C#
class extensions, editing through the underlying triple store graph, and export to OWL/RDF. It targeted .NET Core 3.1
and .NET Framework 4.8; the [wiki](https://github.com/I2PM/alps.net.api/wiki) describes it.

Its code stays in the folder `alps .net api/` and on the branch [`0.9.x`](https://github.com/I2PM/alps.net.api/tree/0.9.x),
with the releases [v0.9.1.7](https://github.com/I2PM/alps.net.api/releases/tag/v0.9.1.7) and earlier. The new library
is a separate API (namespace `Alps.Api` instead of `alps.net.api`): both can be used side by side while moving over.
The package id stays `alps.net.api`; version 1.x is the new library.

## License

MIT, see [LICENSE](LICENSE).

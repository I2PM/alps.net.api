# Security

Models often come from other people: by e-mail, from a repository, or uploaded to a server. This page says what the
library (`v2/`, version 1.x) protects against, what is left to your program, and how to report a problem.

## What the library does

- **Reading a model runs nothing and opens nothing.** External XML entities and DTDs, `owl:imports` and external
  JSON-LD contexts are not loaded. JSON-LD that needs an external context is refused, unless the program allows it with
  `new LoadOptions { AllowRemoteContexts = true }`: the document then decides which addresses this computer contacts, so
  allow it only for documents from people you trust.
- **Small files cannot grow into huge ones.** XML entities may add 10 million characters to a document, or ten times its
  length if that is more.
- **Deep nesting is refused** before it can use up the stack: more than 100 levels in RDF/XML, Turtle and N-Triples, 60
  in JSON-LD. Real models need about 6.
- **The simulation has a limit.** The number of paths can double with every choice. SiSi stops after 200,000 steps
  in total or 500 on one path, and reports the behavior instead of simulating it
  (`SiSiSettings.Defaults().WithMaxPathSteps(...)` changes the total).
- **Reports are safe to open.** Texts from the model are escaped in the HTML report. In CSV files, texts that a
  spreadsheet would run as a formula start with an apostrophe.
- **Passwords stay out of messages.** A login for a server is sent only to that server, never after a redirect, and does
  not appear in error messages.

A document beyond a limit gives the same error as any other unreadable document (an `UnreadableDocumentException`).
The limits are specified in
[alps.conformance](https://github.com/I2PM/alps.conformance/blob/main/FORMAT.md#limits), with test files that every PASS
library must refuse.

## What your program should do

If you accept models from people you do not know, for example on a web platform:

- Limit the size of uploads. Very large models are read as they are, and some checks take much longer for them. So does
  reading JSON-LD with a list of tens of thousands of links in one place.
- Run loading, validation and simulation with a time limit and a memory limit, best in a process of its own.
- Escape texts from the model when you show them in a web page of your own.
- Do not let users choose the address or file name for `PassDocument.Open`: it opens whatever it is given, also inside
  your network.

## Supported versions

Fixes are made in the newest version. The limits above exist since 1.2.0; the earlier library 0.9.x
(`alps .net api/`) does not have them.

## Reporting a problem

Please do not describe a security problem in a public issue. Use **Report a vulnerability** on the repository's
*Security* tab; if it is not offered there, open an issue that only asks for a contact.

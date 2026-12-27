# Working together on a model

This tutorial shows how several people, or several programs, work on one PASS model without losing each other's
changes: with files, with git, and with a model on a server. It takes about 10 minutes and builds on
[Getting started](GETTING_STARTED.md). The complete program is
[WorkingTogether.cs](../tests/Alps.Api.Tests/Examples/WorkingTogether.cs); a test runs it on every build.

The same tutorial exists for the other PASS libraries, with the same model and the same output:
[Java](https://github.com/I2PM/alps.java.api/blob/master/docs/WORKING_TOGETHER.md),
[Python](https://github.com/I2PM/alps.python.api/blob/main/docs/WORKING_TOGETHER.md),
[TypeScript](https://github.com/I2PM/alps.typescript.api/blob/main/docs/WORKING_TOGETHER.md) and
[Rust](https://github.com/I2PM/alps.rust.api/blob/main/docs/WORKING_TOGETHER.md).

To run it, make a console project as in [step 1 of Getting started](GETTING_STARTED.md#1-get-the-library):

```sh
dotnet new console -o WorkingTogether
cd WorkingTogether
dotnet add package alps.net.api --version 1.2.0
```

Delete `Program.cs`, save the program as `WorkingTogether.cs` in this folder, and start it with `dotnet run`. It writes
its files to the same folder.

## 1. A model to share

A customer sends an order and is done. `SaveAs` stores the document at a **location**, here a file (`file` is the path
of `order-process.ttl`):

<!-- snippet: setup -->
```csharp
var doc = PassDocument.Create("http://example.org/order");
var layer = doc.CreateProcessModel("OrderProcess").CreateLayer("BaseLayer");
var customer = layer.CreateSubject("Customer");
customer.SetLabel("Customer", "en");
var behavior = customer.CreateBaseBehavior("SBD_Customer");
var sendOrder = behavior.CreateState("SendOrder", StateKind.Send);
var done = behavior.CreateState("Done", StateKind.Do);
done.IsEndState = true;
behavior.CreateTransition("OrderSent", sendOrder, done)
    .SetMessage(layer.CreateSubject("Shop"), layer.CreateMessageSpecification("Order"));
doc.SaveAs(ModelLocation.File(file));
```

A `.ttl` file is written in *canonical Turtle*: one statement per line, sorted. Every PASS library writes exactly the
same text for the same model, so changes stay small and easy to compare.

## 2. Two people open it

Anna and Ben open the same file. Ben adds a German label and saves; `Save()` writes the model back to where it was
opened:

<!-- snippet: open -->
```csharp
var anna = PassDocument.Open(file);
var ben = PassDocument.Open(file);

ben.ElementById<Subject>("Customer")!.SetLabel("Kunde", "de");
ben.Save();
Console.WriteLine("Ben: saved");
```

```text
Ben: saved
```

## 3. Nobody's work is overwritten

Anna doesn't know about Ben's change. She adds a state *Pay* between sending the order and the end, and saves too:

<!-- snippet: conflict -->
```csharp
var annasBehavior = anna.ElementById<SubjectBehavior>("SBD_Customer")!;
var pay = annasBehavior.CreateState("Pay", StateKind.Do);
var orderSent = anna.ElementById<Transition>("OrderSent")!;
var end = orderSent.Target!;
orderSent.Target = pay;
annasBehavior.CreateTransition("Paid", pay, end);
try
{
    anna.Save();
}
catch (ConcurrentChangeException)
{
    Console.WriteLine("Anna: not saved, someone else was faster");
}
```

```text
Anna: not saved, someone else was faster
```

`Save()` noticed that the file is no longer the one Anna opened. It wrote nothing, and Anna's document still has her
changes.

## 4. Merge both changes

`MergeWithStored()` combines Anna's changes with what is stored now. What either of them added or removed is added or
removed. There is no conflict, because they changed different things, so Anna can save the merged document:

<!-- snippet: merge -->
```csharp
var merge = anna.MergeWithStored();
Console.WriteLine($"Anna: merged, conflicts: {merge.Conflicts.Count}");
anna = merge.Merged;
anna.Save();

var now = PassDocument.Open(file);
var labels = now.ElementById<Subject>("Customer")!.Labels.Values;
Console.WriteLine($"labels: [{string.Join(", ", labels)}]");
var states = now.ElementById<SubjectBehavior>("SBD_Customer")!.States.Select(s => s.Id);
Console.WriteLine($"states: [{string.Join(", ", states)}]");
```

```text
Anna: merged, conflicts: 0
labels: [Kunde, Customer]
states: [Done, Pay, SendOrder]
```

Continue with the merged document afterwards: it knows the state that is stored now.

## 5. When both change the same thing

Now both change the English label, each in their own way. That needs a decision:

<!-- snippet: collision -->
```csharp
ben = PassDocument.Open(file);
ben.ElementById<Subject>("Customer")!.SetLabel("Buyer", "en");
ben.Save();
anna.ElementById<Subject>("Customer")!.SetLabel("Client", "en");

merge = anna.MergeWithStored();
foreach (var conflict in merge.Conflicts)
{
    var values = conflict.Text.Substring(conflict.Text.IndexOf("base", StringComparison.Ordinal));
    Console.WriteLine($"{conflict.Kind.ToConstantName()}: {values}");
}
anna = merge.Merged;
anna.ElementById<Subject>("Customer")!.SetLabel("Client", "en");    // Anna decides
anna.Save();
Console.WriteLine($"now: {PassDocument.Open(file).ElementById<Subject>("Customer")!.Label}");
```

```text
VALUE: base: "Customer"@en | ours: "Client"@en | theirs: "Buyer"@en
now: Client
```

The conflict shows what the label was before (`base`), what Anna made of it (`ours`) and what is stored (`theirs`).
The merged document holds both labels until someone decides; setting the label replaces them.

There are three kinds of conflicts:

- `Value` (`VALUE`): both changed something that can only have one value: a label in one language, the target of a
  transition, the initial state of a behavior, a duration.
- `Deleted` (`DELETED`): one deleted an element that the other changed.
- `Invalid` (`INVALID`): the merged model breaks a rule of PASS that neither version broke.

## 6. The same model in another format

A model keeps its **content hash**, whatever format it is saved in. Two files with the same hash hold the same model:

<!-- snippet: hash -->
```csharp
var owlFile = Path.ChangeExtension(file, ".owl");
anna.Save(owlFile);
var copy = PassDocument.Load(owlFile);
Console.WriteLine($"same content: {(copy.ContentHash() == anna.ContentHash() ? "true" : "false")}");
```

```text
same content: true
```

## 7. With git

Keep the model as a `.ttl` file in a git repository: then you have its whole history, and every change is a few
readable lines.

Git can also merge PASS models as in steps 4 and 5, with a *merge driver*. The C# library has no command line, so use
the one of the Java, Python, TypeScript or Rust library: all of them merge exactly alike. With Java 21 or later, for
example, download `alps-java-api-1.2.0-all.jar` from the
[release of the Java library](https://github.com/I2PM/alps.java.api/releases/tag/v1.2.0); there is nothing to install.
Add this line to the file `.gitattributes` in the repository:

```text
*.ttl text eol=lf merge=pass
```

and tell git once, on each computer, how to merge:

```sh
git config --global merge.pass.driver "java -jar /path/to/alps-java-api-1.2.0-all.jar merge %O %A %B --path %P"
```

From then on, `git merge` and `git pull` merge models this way. If there is a conflict, git marks the file as usual; the conflicts are listed in comments at its top. Fix the model in any tool, save it, and `git add` it. The
merge button on GitHub or GitLab does not use merge drivers, so merge such branches on your computer.

A model that is not in Turtle yet is converted with two lines of C#:

```csharp
var model = PassDocument.Load("model.owl");
model.Save("model.ttl", RdfFormat.CanonicalTurtle);
```

## 8. On a server

A model can also live on a server that everyone works with: a *triple store* such as
[Apache Jena Fuseki](https://jena.apache.org/documentation/fuseki2/) or
[Oxigraph](https://github.com/oxigraph/oxigraph). Only the location changes; opening, saving, noticing changes and
merging work as with the file above:

<!-- snippet: server -->
```csharp
var location = HttpLocation.Graph("https://example.org/models/data", "http://example.org/order")
    .WithCredentials(ModelCredentials.Basic(user, password));
doc.SaveAs(location);                          // put the model there
var shared = PassDocument.Open(location);      // and from now on work as with a file
shared.Save();
```

Without a login, the address alone is enough, for example from a configuration file:
`PassDocument.Open("https://example.org/models/data?graph=http%3A%2F%2Fexample.org%2Forder")`. To try it on your own
computer, start Oxigraph with `oxigraph serve` and use `http://localhost:7878/store`.

## The complete output

<!-- output -->
```text
Ben: saved
Anna: not saved, someone else was faster
Anna: merged, conflicts: 0
labels: [Kunde, Customer]
states: [Done, Pay, SendOrder]
VALUE: base: "Customer"@en | ours: "Client"@en | theirs: "Buyer"@en
now: Client
same content: true
```

## Where to go next

- [Checking and simulating a model](CHECK_AND_SIMULATE.md): find the mistakes in a model from another tool, and how long
  the process takes.
- The README on [files and servers](../README.md#files-and-other-places) and on
  [merging](../README.md#merging-models-and-git).

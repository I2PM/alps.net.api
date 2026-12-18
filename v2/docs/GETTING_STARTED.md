# Getting started with Alps.Api (alps.net.api)

This tutorial builds a small PASS process model in code, saves it, loads it again, reads and changes it, checks it
for mistakes and walks through it the way a workflow engine would. It takes about 15 minutes. The complete program
is [GettingStarted.cs](../tests/Alps.Api.Tests/Examples/GettingStarted.cs). A test runs it on every build, so the
code and the output shown here are always up to date.

The same tutorial exists for the other PASS libraries, with the same model and the same output:
[Java](https://github.com/I2PM/alps.java.api/blob/master/docs/GETTING_STARTED.md),
[Python](https://github.com/I2PM/alps.python.api/blob/main/docs/GETTING_STARTED.md),
[TypeScript](https://github.com/I2PM/alps.typescript.api/blob/main/docs/GETTING_STARTED.md) and
[Rust](https://github.com/I2PM/alps.rust.api/blob/main/docs/GETTING_STARTED.md).

## 1. Get the library

You need the .NET 8 SDK or later. Download `alps.net.api.1.1.1.nupkg` from the
[release](https://github.com/I2PM/alps.net.api/releases/tag/v1.1.1) and put it in a folder. Add that folder as a
package source, then make a console project with the package:

```sh
dotnet nuget add source path/to/folder --name alps-local
dotnet new console -o GettingStarted
cd GettingStarted
dotnet add package alps.net.api --version 1.1.1
```

Replace `Program.cs` with the program, saved as `GettingStarted.cs`, and run it with `dotnet run`. The package also
works on .NET Framework 4.8, see [Installing](../README.md#installing). Everything below is in the namespace
`Alps.Api`.

## 2. The parts of a PASS model

A PASS model describes a process as **subjects** (the actors, such as a customer and a shop) that exchange
**messages**. Each subject has a **behavior**: **states** connected by **transitions**. There are three main kinds of
states: in a *send* state the subject sends a message, in a *receive* state it waits for one, and in a *do* state it
does something on its own.

In the library, these parts contain each other:

```
PassDocument                  a file
└─ ProcessModel               a process
   └─ ModelLayer              a layer of the model (ALPS); simple models have one
      ├─ Subject              an actor
      │  └─ SubjectBehavior   what the subject does
      │     ├─ State
      │     └─ Transition     from one state to another
      ├─ MessageSpecification a kind of message
      └─ MessageExchange      who sends which message to whom
```

Every element is created by the element that contains it, and every element has an ID (`hasModelComponentID`, the
property `Id`) that you choose when you create it.

## 3. Create a model

A customer orders something from a shop, and the shop delivers it. First the document, the model, its layer, the two
subjects and the two kinds of message:

<!-- snippet: create -->
```csharp
var doc = PassDocument.Create("http://example.org/order");
var model = doc.CreateProcessModel("OrderProcess");
var layer = model.CreateLayer("BaseLayer");
layer.Priority = 1;

var customer = layer.CreateSubject("Customer");
customer.SetLabel("Customer", "en");
customer.SetLabel("Kunde", "de");
customer.IsStartSubject = true;
var shop = layer.CreateSubject("Shop");
shop.SetLabel("Shop", "en");

var order = layer.CreateMessageSpecification("Order");
order.SetLabel("Order", "en");
var delivery = layer.CreateMessageSpecification("Delivery");
delivery.SetLabel("Delivery", "en");
```

The base IRI (`http://example.org/order`) names the model on the web; each element gets an IRI made of it and the ID.
Labels are the names that people see, in as many languages as you like. The start subject is the one that begins
the process.

Then the behaviors. The customer sends the order, waits for the delivery and is done; the shop waits for an order,
sends the delivery and is done:

<!-- snippet: behaviors -->
```csharp
var customerBehavior = customer.CreateBaseBehavior("SBD_Customer");
var sendOrder = customerBehavior.CreateState("SendOrder", StateKind.Send);    // the first state is the initial state
var awaitDelivery = customerBehavior.CreateState("AwaitDelivery", StateKind.Receive);
var enjoy = customerBehavior.CreateState("Enjoy", StateKind.Do);
enjoy.IsEndState = true;
customerBehavior.CreateTransition("OrderSent", sendOrder, awaitDelivery).SetMessage(shop, order);
customerBehavior.CreateTransition("DeliveryReceived", awaitDelivery, enjoy).SetMessage(shop, delivery);

var shopBehavior = shop.CreateBaseBehavior("SBD_Shop");
var awaitOrder = shopBehavior.CreateState("AwaitOrder", StateKind.Receive);
var sendDelivery = shopBehavior.CreateState("SendDelivery", StateKind.Send);
var done = shopBehavior.CreateState("Done", StateKind.Do);
done.IsEndState = true;
shopBehavior.CreateTransition("OrderReceived", awaitOrder, sendDelivery).SetMessage(customer, order);
shopBehavior.CreateTransition("DeliverySent", sendDelivery, done).SetMessage(customer, delivery);
```

A transition gets its kind from its source state: leaving a send state, it is a send transition.
`SetMessage(partner, message)` says what is sent or received and with whom. It also creates the matching message
exchange (such as "Customer sends Order to Shop"), so you never write those by hand.

## 4. Save it

<!-- snippet: save -->
```csharp
doc.Save(Path.Combine(folder, "order-process.owl"));      // RDF/XML, as the PASS tools write it
doc.Save(Path.Combine(folder, "order-process.ttl"));      // the same model in Turtle
```

The format is taken from the file extension: `.owl`, `.rdf` and `.xml` for RDF/XML, `.ttl` for Turtle, `.jsonld` and
`.json` for JSON-LD and `.nt` for N-Triples. The `.owl` file opens in the other PASS tools, such as the
[Visio add-in](https://github.com/I2PM/ALPS-Visio-Add-In).

## 5. Load a model and read it

Loading works the same for any of the formats. This walks through every subject, its states and their transitions:

<!-- snippet: read -->
```csharp
var loaded = PassDocument.Load(Path.Combine(folder, "order-process.owl"));
foreach (var m in loaded.ProcessModels)
{
    foreach (var subject in m.Subjects)
    {
        Console.WriteLine($"Subject {subject.Label ?? "?"}{(subject.IsStartSubject ? " (start subject)" : "")}");
        foreach (var state in subject.BaseBehavior!.States)
        {
            Console.WriteLine($"  {state.Kind.ToConstantName()} state {state.Id ?? "?"}"
                + (state.IsInitialState ? " [initial]" : "")
                + (state.IsEndState ? " [end]" : ""));
            foreach (var t in state.OutgoingTransitions)
            {
                var line = $"    {t.Kind.ToConstantName()} -> {t.Target?.Id ?? "?"}";
                if (t.MessageType?.Label is string message) line += $", message {message}";
                if (t.Partner?.Label is string partner) line += $", partner {partner}";
                Console.WriteLine(line);
            }
        }
    }
}
```

```text
Subject Customer (start subject)
  RECEIVE state AwaitDelivery
    RECEIVE -> Enjoy, message Delivery, partner Shop
  DO state Enjoy [end]
  SEND state SendOrder [initial]
    SEND -> AwaitDelivery, message Order, partner Shop
Subject Shop
  ...
```

Values that a model may lack are `null`: a subject without a label, a transition without a target. `?.` and `??`
deal with them, and `!` says "this is there" where you know it is (each subject here has a base behavior).
`Label` gives the English label if there is one, else the label without a language, else the first one.
`ToConstantName()` writes a kind the way all PASS libraries write it: `StateKind.Send` as `SEND`.

Lists of elements are sorted by IRI, here by ID: the same order every time and in every PASS library, but not the
order of the process. Sort them yourself if you need another order, for example by label. To follow the process,
start at the initial state and follow the transitions, as in step 9.

## 6. Find elements

Every element can be found by its ID. A cast gives it the type you expect:

<!-- snippet: find -->
```csharp
var found = (Subject)loaded.ElementById("Customer")!;
foreach (var label in found.Labels)
{
    Console.WriteLine($"{label.Key}: {label.Value}");
}
foreach (var exchange in loaded.ProcessModels[0].MessageExchanges)
{
    Console.WriteLine($"{exchange.MessageType?.Label ?? "?"} from {exchange.Sender?.Label ?? "?"}"
        + $" to {exchange.Receiver?.Label ?? "?"}");
}
```

```text
de: Kunde
en: Customer
Delivery from Shop to Customer
Order from Customer to Shop
```

`ElementById` returns a `PassElement?`: null if there is no element with that ID. The element already comes as the
C# type that fits its class in the model (here a `Subject`), so the cast only tells the compiler what you know; it throws if the
element is of another type, while `as Subject` gives null instead. `Labels` gives the labels by language, sorted by
language tag.

The two message exchanges were created by `SetMessage` in step 3. `loaded.Elements<Subject>()` lists all elements of
one kind.

## 7. Check the model for mistakes

Suppose the shop should check its stock before it delivers. Add the new state, but don't connect it yet, and
validate the model:

<!-- snippet: validate -->
```csharp
var shopSbd = (SubjectBehavior)loaded.ElementById("SBD_Shop")!;
var checkStock = shopSbd.CreateState("CheckStock", StateKind.Do);   // not connected yet
var report = loaded.Validate();
Console.WriteLine($"conforms: {(report.Conforms ? "true" : "false")}");
foreach (var issue in report.Issues)
{
    Console.WriteLine($"{issue.Severity.ToConstantName()} {issue.Rule}: {issue.Message}");
}
```

```text
conforms: true
WARNING state-dead-end: State 'CheckStock': has no outgoing transition and is not an end state
WARNING state-unreachable: State 'CheckStock': cannot be reached from the initial state of its behavior
INFO behavior-priority: SubjectBehavior 'SBD_Customer': A behavior should have exactly one priority number
INFO behavior-priority: SubjectBehavior 'SBD_Shop': A behavior should have exactly one priority number
```

C# writes a `bool` as `True` or `False`; the program writes `true` and `false` so that it prints exactly what the
programs in the other languages print.

Each finding has a severity, a rule name and a message:

- `Error` (`ERROR`): the model breaks a rule of PASS, for example a state that is both a send state and an end state.
  A model *conforms* if it has no errors.
- `Warning` (`WARNING`): probably a mistake, or something unfinished, like the new state here.
- `Info` (`INFO`): unusual, but it may be intended. Here: the behaviors have no priority number, which only matters
  for models with several behaviors per subject.

Validation only reads the model; it never changes it. `ValidationOptions` chooses checks (`Only`, `Without`),
switches rules off (`Disable`), and validates automatically on loading or saving (`WithValidateOnLoad`,
`WithValidateOnSave`); the [quick start](../README.md#quick-start) shows an example.

## 8. Change the model

Now connect the new state: the transition `OrderReceived` leads to it instead, and a new transition leads on to
sending the delivery. Then validate again and save:

<!-- snippet: fix -->
```csharp
var orderReceived = (Transition)loaded.ElementById("OrderReceived")!;
var sendDeliveryState = orderReceived.Target!;
orderReceived.Target = checkStock;
shopSbd.CreateTransition("StockChecked", checkStock, sendDeliveryState);
report = loaded.Validate();
Console.WriteLine($"conforms: {(report.Conforms ? "true" : "false")}, issues: {report.Issues.Count}");
loaded.Save(Path.Combine(folder, "order-process.owl"));
```

```text
conforms: true, issues: 2
```

The two warnings are gone; the two `INFO` findings remain. Changes keep the model consistent: setting `Target`
replaces the old target in every form the file states it, and `element.Delete()` removes an element with everything
that only exists for it (a deleted state takes its transitions along, a deleted subject its behaviors and message
exchanges).

## 9. Walk through the process

A program that reads a model many times, such as a workflow engine or a simulator, takes a **snapshot**: an
immutable copy of the model as plain C# objects that point to each other directly. This starts each subject at its
initial state and follows the transitions to the end. For each message sent on the way, it also finds where the
message is received:

<!-- snippet: snapshot -->
```csharp
var snapshot = loaded.ProcessModels[0].Snapshot();
foreach (var subject in snapshot.Subjects)
{
    var state = subject.BaseBehavior!.InitialState!;
    var path = new StringBuilder($"{subject.Name}: {state.Name}");
    while (!state.IsEndState)
    {
        var t = state.OutgoingTransitions[0];
        if (t.IsSend)
        {
            foreach (var receive in snapshot.MatchingReceives(t))
            {
                Console.WriteLine($"{t.MessageType!.Name} is received by {receive.Behavior!.Subject!.Name}"
                    + $" in {receive.Source!.Name}");
            }
        }
        state = t.Target!;
        path.Append(" -> ").Append(state.Name);
    }
    Console.WriteLine(path);
}
```

```text
Order is received by Shop in AwaitOrder
Customer: SendOrder -> AwaitDelivery -> Enjoy
Delivery is received by Customer in AwaitDelivery
Shop: AwaitOrder -> CheckStock -> SendDelivery -> Done
```

`Name` is the element's ID. Here every state has one way out, so the walk takes the first transition; a real engine
would choose among them. A snapshot does not follow later changes to the document: take a new one after editing.

## The complete output

<!-- output -->
```text
Subject Customer (start subject)
  RECEIVE state AwaitDelivery
    RECEIVE -> Enjoy, message Delivery, partner Shop
  DO state Enjoy [end]
  SEND state SendOrder [initial]
    SEND -> AwaitDelivery, message Order, partner Shop
Subject Shop
  RECEIVE state AwaitOrder [initial]
    RECEIVE -> SendDelivery, message Order, partner Customer
  DO state Done [end]
  SEND state SendDelivery
    SEND -> Done, message Delivery, partner Customer
de: Kunde
en: Customer
Delivery from Shop to Customer
Order from Customer to Shop
conforms: true
WARNING state-dead-end: State 'CheckStock': has no outgoing transition and is not an end state
WARNING state-unreachable: State 'CheckStock': cannot be reached from the initial state of its behavior
INFO behavior-priority: SubjectBehavior 'SBD_Customer': A behavior should have exactly one priority number
INFO behavior-priority: SubjectBehavior 'SBD_Shop': A behavior should have exactly one priority number
conforms: true, issues: 2
Order is received by Shop in AwaitOrder
Customer: SendOrder -> AwaitDelivery -> Enjoy
Delivery is received by Customer in AwaitDelivery
Shop: AwaitOrder -> CheckStock -> SendDelivery -> Done
```

## Where to go next

- **Your own models.** Load a model from the Visio add-in or another PASS tool with `PassDocument.Load(path)` and
  print it as in step 5. Models with several layers, extensions and interface subjects are described in the
  [README](../README.md#features).
- **Everything else in a model.** Properties without a typed member, such as SimpleSim values or the 2D layout, are
  read and written by IRI: `state.Value(Alps.Api.Alps.hasSimpleSimDurationMeanValue)`, `state.SetValue(...)`,
  `subject.Related(...)`. The class `Alps` (and `StandardPass`) has the IRIs of all ontology terms; outside the
  namespace `Alps.Api`, write `Alps.Api.Alps`, because `Alps` alone is the namespace. See the
  [quick start](../README.md#quick-start).
- **Simulation and the model check.** `SiSi.Run(model)` (namespace `Alps.Api.Sisi`) computes times, chances and
  costs (SimpleSim), and `ModelCheck.Run(model, options)` runs the model check of the Visio add-in. See the
  [quick start](../README.md#quick-start) and [Features](../README.md#features).
- **Files from other tools.** Invalid IRIs and values are repaired or kept and reported in `doc.LoadIssues`, see
  [Features](../README.md#features).

using System;
using System.IO;
using System.Text;
using Alps.Api;

namespace Alps.Api.Examples;

/// <summary>
/// The program of docs/GETTING_STARTED.md, complete. Run it with a folder for its files (default: the current folder).
/// The parts between the "// [name]" and "// [/name]" lines are shown in the tutorial; a test checks that they match.
/// </summary>
public static class GettingStarted
{
    public static void Main(string[] args)
    {
        var folder = args.Length > 0 ? args[0] : ".";

        // [create]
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
        // [/create]

        // [behaviors]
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
        // [/behaviors]

        // [save]
        doc.Save(Path.Combine(folder, "order-process.owl"));      // RDF/XML, as the PASS tools write it
        doc.Save(Path.Combine(folder, "order-process.ttl"));      // the same model in Turtle
        // [/save]

        // [read]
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
        // [/read]

        // [find]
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
        // [/find]

        // [validate]
        var shopSbd = (SubjectBehavior)loaded.ElementById("SBD_Shop")!;
        var checkStock = shopSbd.CreateState("CheckStock", StateKind.Do);   // not connected yet
        var report = loaded.Validate();
        Console.WriteLine($"conforms: {(report.Conforms ? "true" : "false")}");
        foreach (var issue in report.Issues)
        {
            Console.WriteLine($"{issue.Severity.ToConstantName()} {issue.Rule}: {issue.Message}");
        }
        // [/validate]

        // [fix]
        var orderReceived = (Transition)loaded.ElementById("OrderReceived")!;
        var sendDeliveryState = orderReceived.Target!;
        orderReceived.Target = checkStock;
        shopSbd.CreateTransition("StockChecked", checkStock, sendDeliveryState);
        report = loaded.Validate();
        Console.WriteLine($"conforms: {(report.Conforms ? "true" : "false")}, issues: {report.Issues.Count}");
        loaded.Save(Path.Combine(folder, "order-process.owl"));
        // [/fix]

        // [snapshot]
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
        // [/snapshot]
    }
}

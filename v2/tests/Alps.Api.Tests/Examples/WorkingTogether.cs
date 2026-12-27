using System;
using System.IO;
using System.Linq;
using Alps.Api;

namespace Alps.Api.Examples;

/// <summary>
/// The program of docs/WORKING_TOGETHER.md, complete. Run it with a folder for its files (default: the current folder).
/// The parts between the "// [name]" and "// [/name]" lines are shown in the tutorial; a test checks that they match.
/// </summary>
public static class WorkingTogether
{
    public static void Main(string[] args)
    {
        var file = Path.Combine(args.Length > 0 ? args[0] : ".", "order-process.ttl");

        // [setup]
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
        // [/setup]

        // [open]
        var anna = PassDocument.Open(file);
        var ben = PassDocument.Open(file);

        ben.ElementById<Subject>("Customer")!.SetLabel("Kunde", "de");
        ben.Save();
        Console.WriteLine("Ben: saved");
        // [/open]

        // [conflict]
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
        // [/conflict]

        // [merge]
        var merge = anna.MergeWithStored();
        Console.WriteLine($"Anna: merged, conflicts: {merge.Conflicts.Count}");
        anna = merge.Merged;
        anna.Save();

        var now = PassDocument.Open(file);
        var labels = now.ElementById<Subject>("Customer")!.Labels.Values;
        Console.WriteLine($"labels: [{string.Join(", ", labels)}]");
        var states = now.ElementById<SubjectBehavior>("SBD_Customer")!.States.Select(s => s.Id);
        Console.WriteLine($"states: [{string.Join(", ", states)}]");
        // [/merge]

        // [collision]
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
        // [/collision]

        // [hash]
        var owlFile = Path.ChangeExtension(file, ".owl");
        anna.Save(owlFile);
        var copy = PassDocument.Load(owlFile);
        Console.WriteLine($"same content: {(copy.ContentHash() == anna.ContentHash() ? "true" : "false")}");
        // [/hash]
    }

    /// <summary>Shown in the tutorial, but not run: it needs a server.</summary>
    internal static void OnAServer(PassDocument doc, string user, string password)
    {
        // [server]
        var location = HttpLocation.Graph("https://example.org/models/data", "http://example.org/order")
            .WithCredentials(ModelCredentials.Basic(user, password));
        doc.SaveAs(location);                          // put the model there
        var shared = PassDocument.Open(location);      // and from now on work as with a file
        shared.Save();
        // [/server]
    }
}

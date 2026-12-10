// Editing keeps the inferences up to date incrementally: they must equal a full recomputation, and editing stays fast.

using System.Diagnostics;
using System.Linq;
using Alps.Api.Internal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class IncrementalInferenceTests
{
    [TestMethod]
    public void IncrementalInferencesEqualAFullRecomputationAndEditingStaysFast()
    {
        var doc = PassDocument.Create("http://example.org/incremental");
        var layer = doc.CreateProcessModel("M").CreateLayer("L", LayerKind.Base);
        var shop = layer.CreateSubject("Shop");
        var clerk = layer.CreateSubject("Clerk");
        var order = layer.CreateMessageSpecification("Order");
        var sbd = shop.CreateBaseBehavior("SBD");
        var watch = Stopwatch.StartNew();
        State? prev = null;
        for (var i = 0; i < 500; i++)
        {
            var s = sbd.CreateState("S" + i, i % 3 == 0 ? StateKind.Send : StateKind.Do);
            if (prev != null)
            {
                var t = sbd.CreateTransition("T" + i, prev, s);
                if (prev.Kind == StateKind.Send) t.SetMessage(clerk, order);
            }
            prev = s;
            _ = sbd.States; // read between edits, as building code does
        }
        prev!.IsEndState = true;
        // removals, each checked against a full recomputation below
        var states = sbd.States;
        foreach (var t in sbd.Transitions.Take(50)) t.Target = states[0]; // re-linking: a removal and an addition
        states[2].IsInitialState = true; // the old initial state loses its type, but stays a state
        for (var i = 3; i < 200; i += 3) states[i].Delete(); // cascading deletes
        prev.IsEndState = false;
        sbd.CreateState("After", StateKind.Do);
        Assert.IsTrue(states[0].HasType(StandardPass.State));
        Assert.IsTrue(watch.ElapsedMilliseconds < 10_000, $"took {watch.ElapsedMilliseconds} ms");

        var fresh = Hierarchy.Materialize(doc.RawGraph, Hierarchy.For(doc.RawGraph));
        var actual = doc.Graph.Triples.Select(q => q.ToString()).ToHashSet();
        var expected = fresh.Triples.Select(q => q.ToString()).ToHashSet();
        CollectionAssert.AreEquivalent(expected.ToList(), actual.ToList());
    }

    [TestMethod]
    public void DirectEditsOfTheRawGraphAreStillNoticed()
    {
        var doc = PassDocument.Create("http://example.org/direct");
        var sbd = doc.CreateProcessModel("M").CreateLayer("L", LayerKind.Base).CreateSubject("S").CreateBaseBehavior("B");
        var a = sbd.CreateState("A", StateKind.Do);
        _ = doc.Graph;
        doc.RawGraph.Add(RdfTerm.Iri(a.Iri), RdfTerm.Iri(StandardPass.NS + "isEndStateOf"), RdfTerm.Iri(sbd.Iri));
        Assert.IsTrue(sbd.EndStates.Any(s => s.Iri == a.Iri), "the inverse link of a direct edit is inferred");
    }
}

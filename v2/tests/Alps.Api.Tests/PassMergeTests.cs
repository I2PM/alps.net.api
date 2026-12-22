// The three-way merge (alps.conformance FORMAT.md, merges); a port of alps.java.api's PassMergeTest.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class PassMergeTests
{
    private const string M = "http://example.org/merge#";
    private string baseText = "";

    /// <summary>A customer who sends an order and is done.</summary>
    [TestInitialize]
    public void Base()
    {
        var doc = PassDocument.Create("http://example.org/merge");
        var layer = doc.CreateProcessModel("Model").CreateLayer("Layer");
        var customer = layer.CreateSubject("Customer");
        customer.SetLabel("Customer", "en");
        var shop = layer.CreateSubject("Shop");
        var order = layer.CreateMessageSpecification("Order");
        var sbd = customer.CreateBaseBehavior("SBD");
        var send = sbd.CreateState("Send", StateKind.Send);
        var done = sbd.CreateState("Done", StateKind.Do);
        done.IsEndState = true;
        sbd.CreateTransition("T", send, done).SetMessage(shop, order);
        baseText = Canonical(doc);
    }

    private PassDocument Copy() =>
        PassDocument.Parse(baseText, new ParseOptions { Format = RdfFormat.Turtle, BaseIri = "http://example.org/merge" });

    private static string Canonical(PassDocument doc) => doc.Serialize(RdfFormat.CanonicalTurtle);

    private static T Get<T>(PassDocument doc, string id) where T : PassElement =>
        doc.ElementById<T>(id) ?? throw new InvalidOperationException("no " + id);

    private static List<string> Texts(MergeResult r) => r.Conflicts.Select(c => c.Text).ToList();

    [TestMethod]
    public void IndependentChangesMergeCleanly()
    {
        var ours = Copy();
        Get<Subject>(ours, "Customer").SetLabel("Client", "en");
        var theirs = Copy();
        var sbd = Get<SubjectBehavior>(theirs, "SBD");
        var check = sbd.CreateState("Check", StateKind.Do);
        var t = Get<Transition>(theirs, "T");
        var done = t.Target!;
        t.Target = check;
        sbd.CreateTransition("T2", check, done);

        var r = PassMerge.ThreeWay(Copy(), ours, theirs);
        Assert.IsTrue(r.IsClean, string.Join("\n", Texts(r)));
        Assert.AreEqual("Client", Get<Subject>(r.Merged, "Customer").Label);
        Assert.AreEqual("Check", Get<Transition>(r.Merged, "T").Target!.Id);
        Assert.IsTrue(r.Merged.Validate().Conforms);
        // Merging is symmetric in its result
        Assert.AreEqual(Canonical(r.Merged), Canonical(PassMerge.ThreeWay(Copy(), theirs, ours).Merged));
        // The documents are not changed
        Assert.AreEqual("Client", Get<Subject>(ours, "Customer").Label);
        Assert.AreEqual(baseText, Canonical(Copy()));
    }

    [TestMethod]
    public void BothChangingOneValueConflicts()
    {
        var ours = Copy();
        Get<Subject>(ours, "Customer").SetLabel("Client", "en");
        var theirs = Copy();
        Get<Subject>(theirs, "Customer").SetLabel("Buyer", "en");
        Get<Subject>(theirs, "Customer").SetLabel("Kunde", "de"); // a different key: no conflict

        var r = PassMerge.ThreeWay(Copy(), ours, theirs);
        CollectionAssert.AreEqual(new[] { "VALUE <" + M + "Customer> <http://www.i2pm.net/standard-pass-ont#hasModelComponentLabel> @en"
            + " | base: \"Customer\"@en | ours: \"Client\"@en | theirs: \"Buyer\"@en" }, Texts(r));
        Assert.AreEqual(MergeConflictKind.Value, r.Conflicts[0].Kind);
        Assert.AreEqual(r.Conflicts[0].Text, r.Conflicts[0].ToString());
        Assert.IsFalse(r.IsClean);
        // both values are kept; of two English labels, Labels shows the smaller
        var labels = Get<Subject>(r.Merged, "Customer").Labels;
        CollectionAssert.AreEquivalent(new[] { "de=Kunde", "en=Buyer" }, labels.Select(l => l.Key + "=" + l.Value).ToList());
    }

    [TestMethod]
    public void BothRetargetingATransitionConflicts()
    {
        var ours = Copy();
        Get<Transition>(ours, "T").Target = Get<SubjectBehavior>(ours, "SBD").CreateState("A", StateKind.Do);
        var theirs = Copy();
        Get<Transition>(theirs, "T").Target = Get<SubjectBehavior>(theirs, "SBD").CreateState("B", StateKind.Do);

        var conflicts = Texts(PassMerge.ThreeWay(Copy(), ours, theirs));
        CollectionAssert.Contains(conflicts, "VALUE <" + M + "T> <http://www.i2pm.net/standard-pass-ont#hasTargetState>"
            + " | base: <" + M + "Done> | ours: <" + M + "A> | theirs: <" + M + "B>", string.Join("\n", conflicts));
    }

    [TestMethod]
    public void DeletingWhatTheOtherSideChangedConflicts()
    {
        var ours = Copy();
        Get<State>(ours, "Done").Delete();
        var theirs = Copy();
        Get<State>(theirs, "Done").SetLabel("Finished", "en");

        var conflicts = Texts(PassMerge.ThreeWay(Copy(), ours, theirs));
        CollectionAssert.Contains(conflicts, "DELETED <" + M + "Done> | deleted in ours, changed in theirs", string.Join("\n", conflicts));
        // The other way round
        var reverse = Texts(PassMerge.ThreeWay(Copy(), theirs, ours));
        CollectionAssert.Contains(reverse, "DELETED <" + M + "Done> | deleted in theirs, changed in ours", string.Join("\n", reverse));
    }

    [TestMethod]
    public void NewValidationErrorsConflict()
    {
        // Both retarget T: the merged transition has two targets, which neither side had
        var ours = Copy();
        Get<Transition>(ours, "T").Target = Get<SubjectBehavior>(ours, "SBD").CreateState("A", StateKind.Do);
        var theirs = Copy();
        Get<Transition>(theirs, "T").Target = Get<SubjectBehavior>(theirs, "SBD").CreateState("B", StateKind.Do);
        Assert.IsTrue(ours.Validate().Conforms);
        Assert.IsTrue(theirs.Validate().Conforms);

        var r = PassMerge.ThreeWay(Copy(), ours, theirs);
        var invalid = r.Conflicts.Where(c => c.Kind == MergeConflictKind.Invalid).Select(c => c.Text).ToList();
        Assert.IsTrue(invalid.Count > 0, string.Join("\n", Texts(r)));
        foreach (var line in invalid) Assert.IsTrue(line.StartsWith("INVALID ", StringComparison.Ordinal) && line.Contains(" | "), line);
        Assert.AreEqual(r.Merged.Validate().Errors.Count, invalid.Count, "every error of the merge is new here");
        CollectionAssert.AreEqual(Texts(r).OrderBy(c => c, StringComparer.Ordinal).ToList(), Texts(r), "sorted by text");
    }

    [TestMethod]
    public void TheDirectionOfALinkDoesNotMatter()
    {
        // ours is the same model written with links as stated: no change, so theirs' edit is the result
        var asStated = Copy().Serialize(RdfFormat.NTriples, Links.AsStated);
        var ours = PassDocument.Parse(asStated, new ParseOptions { Format = RdfFormat.NTriples, BaseIri = "http://example.org/merge" });
        var theirs = Copy();
        Get<Subject>(theirs, "Shop").SetLabel("Shop", "en");
        var r = PassMerge.ThreeWay(Copy(), ours, theirs);
        Assert.IsTrue(r.IsClean, string.Join("\n", Texts(r)));
        Assert.AreEqual(Canonical(theirs), Canonical(r.Merged));
    }

    [TestMethod]
    public void AddedOnBothSidesFromNothing()
    {
        var empty = PassDocument.Create("http://example.org/merge");
        var r = PassMerge.ThreeWay(empty, Copy(), Copy());
        Assert.IsTrue(r.IsClean, string.Join("\n", Texts(r)));
        Assert.AreEqual(baseText, Canonical(r.Merged));
    }

    [TestMethod]
    public void RefusedDocumentsCannotBeMerged()
    {
        var shared = PassDocument.Parse("_:x a <http://www.w3.org/2002/07/owl#Restriction> .\n"
            + "<http://example.org/A> <http://www.w3.org/2000/01/rdf-schema#subClassOf> _:x .\n"
            + "<http://example.org/B> <http://www.w3.org/2000/01/rdf-schema#subClassOf> _:x .\n",
            new ParseOptions { Format = RdfFormat.Turtle });
        Assert.ThrowsException<InvalidOperationException>(() => PassMerge.ThreeWay(Copy(), shared, Copy()));
    }
}

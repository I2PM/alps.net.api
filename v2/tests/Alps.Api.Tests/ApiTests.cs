// The API as an application uses it (a port of the reading and editing part of alps.typescript.api's test/api.test.ts).
// That the results equal the other libraries' is checked by ConformanceTests.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class ApiTests
{
    internal const string Ttl = @"
@prefix pass: <http://www.i2pm.net/standard-pass-ont#> .
<http://example.org/m#M> a pass:PASSProcessModel ; pass:contains <http://example.org/m#S> .
<http://example.org/m#S> a pass:FullySpecifiedSubject ; pass:hasModelComponentID ""S"" ;
    pass:containsBaseBehavior <http://example.org/m#B> .
<http://example.org/m#B> a pass:SubjectBaseBehavior ; pass:contains <http://example.org/m#A>, <http://example.org/m#E> .
<http://example.org/m#A> a pass:DoState ; pass:hasModelComponentID ""A"" .
<http://example.org/m#E> a pass:DoState, pass:EndState ; pass:hasModelComponentID ""E"" .
<http://example.org/m#T> a pass:DoTransition ; pass:hasSourceState <http://example.org/m#A> ;
    pass:hasTargetState <http://example.org/m#E> ; pass:belongsTo <http://example.org/m#B> .
";

    internal static PassDocument ParseTtl() => PassDocument.Parse(Ttl, new ParseOptions { Format = RdfFormat.Turtle });

    [TestMethod]
    public void ParsesTextAndReadsLinksFromBothEnds()
    {
        var doc = ParseTtl();
        Assert.IsInstanceOfType(doc.ElementById("S"), typeof(Subject));
        var a = (State)doc.ElementById("A")!;
        CollectionAssert.AreEqual(new[] { "http://example.org/m#T" }, a.OutgoingTransitions.Select(t => t.Iri).ToArray());
        Assert.AreEqual(StateKind.Do, a.Kind);
        Assert.AreEqual("DO", a.Kind.ToConstantName());
        Assert.IsTrue(((State)doc.ElementById("E")!).IsEndState);
        Assert.IsTrue(a.HasType(StandardPass.State));
        var t = (Transition)doc.Element("http://example.org/m#T")!;
        Assert.AreEqual(a, t.Source);
        Assert.AreEqual("http://example.org/m#B", t.Behavior?.Iri);
        Assert.AreEqual("http://example.org/m#S", t.Behavior?.Subject?.Iri);
        Assert.AreEqual(1, doc.ProcessModels.Count);
        Assert.AreEqual(BehaviorKind.Base, doc.ProcessModels[0].Subjects[0].BaseBehavior?.Kind);
    }

    [TestMethod]
    public void RefusesInvalidIrisInStrictModeAndRepairsThemOtherwise()
    {
        var xml = @"<?xml version=""1.0""?><rdf:RDF xmlns:rdf=""http://www.w3.org/1999/02/22-rdf-syntax-ns#""
      xmlns:pass=""http://www.i2pm.net/standard-pass-ont#""><pass:PASSProcessModel rdf:about=""http://example.org/SID 1#M""/></rdf:RDF>";
        var e = Assert.ThrowsException<InvalidIriException>(() => PassDocument.Parse(xml, new ParseOptions { IriHandling = IriHandling.Strict }));
        Assert.AreEqual(1, e.Issues.Count);
        Assert.AreEqual(LoadIssueKind.IriInvalid, e.Issues[0].Kind);
        var reported = new List<LoadIssue>();
        var doc = PassDocument.Parse(xml, new ParseOptions { OnIssue = reported.Add });
        CollectionAssert.AreEqual(new[] { "http://example.org/SID%201#M" }, doc.ProcessModels.Select(m => m.Iri).ToArray());
        Assert.AreEqual(1, doc.LoadIssues.Count);
        Assert.AreEqual(1, reported.Count);
        Assert.AreEqual("IRI_REPAIRED: line 2: invalid IRI <http://example.org/SID 1#M> repaired to <http://example.org/SID%201#M>",
            doc.LoadIssues[0].ToString());
    }

    [TestMethod]
    public void RejectsFilesThatAreNoRdf()
    {
        Assert.ThrowsException<UnreadableDocumentException>(() => PassDocument.Parse("<html><body/></html>", new ParseOptions { Name = "page.xml" }));
        Assert.ThrowsException<UnreadableDocumentException>(() => PassDocument.Parse("{ not json", new ParseOptions { Name = "x.jsonld" }));
        Assert.ThrowsException<UnreadableDocumentException>(() => PassDocument.Parse("this is no turtle", new ParseOptions { Name = "x.ttl" }));
        Assert.ThrowsException<UnreadableDocumentException>(() => PassDocument.Parse("plain text", new ParseOptions { Name = "x.txt" }));
    }

    [TestMethod]
    public void CreatesEditsAndSavesInEveryFormat()
    {
        var doc = PassDocument.Create("http://example.org/new");
        var layer = doc.CreateProcessModel("Model").CreateLayer("Base", LayerKind.Base);
        var shop = layer.CreateSubject("Shop");
        var sbd = shop.CreateBaseBehavior("SBD");
        var a = sbd.CreateState("A", StateKind.Do);
        var b = sbd.CreateState("B", StateKind.Do);
        b.IsEndState = true;
        sbd.CreateTransition("AB", a, b);
        Assert.AreEqual(a, sbd.InitialState);
        a.SetLabel("Anfang \"A\"\nzwei Zeilen", "de");
        a.SetValue(Alps.NS + "hasSimpleSimDurationMeanValue", "PT10M", "http://www.w3.org/2001/XMLSchema#dayTimeDuration");
        foreach (var format in new[] { RdfFormat.Turtle, RdfFormat.NTriples, RdfFormat.RdfXml, RdfFormat.JsonLd })
        {
            var text = doc.Serialize(format, Links.AsStated);
            var again = PassDocument.Parse(text, new ParseOptions { Format = format, BaseIri = "http://example.org/new" });
            Assert.AreEqual(doc.RawGraph.Count, again.RawGraph.Count, format.ToString());
            Assert.AreEqual(1, ((State)again.ElementById("A")!).OutgoingTransitions.Count, format.ToString());
            Assert.AreEqual("Anfang \"A\"\nzwei Zeilen", again.ElementById("A")!.Labels["de"], format.ToString());
            Assert.AreEqual("PT10M", again.ElementById("A")!.Value(Alps.NS + "hasSimpleSimDurationMeanValue"), format.ToString());
            foreach (var t in doc.RawGraph.Triples) Assert.IsTrue(again.RawGraph.Contains(t), $"{format}: {t}");
        }
        var both = PassDocument.Parse(doc.Serialize(RdfFormat.Turtle), new ParseOptions { Format = RdfFormat.Turtle });
        Assert.IsTrue(both.RawGraph.Count > doc.RawGraph.Count, "both directions add the reverse links");
    }

    [TestMethod]
    public void NewLayersAndBehaviorsGetPriorities()
    {
        // As the PASS tools write it: layers numbered in creation order, behaviors 1
        var doc = PassDocument.Create("http://example.org/new");
        var model = doc.CreateProcessModel("Model");
        var layer = model.CreateLayer("Base", LayerKind.Base);
        Assert.AreEqual(1, layer.Priority);
        Assert.AreEqual(2, model.CreateLayer("Extension", LayerKind.Extension).Priority);
        layer.Priority = 7;
        Assert.AreEqual(8, model.CreateLayer("Third").Priority);
        var sbd = layer.CreateSubject("Customer").CreateBaseBehavior("SBD_Customer");
        Assert.AreEqual(1, sbd.Priority);
        Assert.AreEqual(1, layer.CreateSubject("Shop").CreateBehavior("Macro", BehaviorKind.Macro).Priority);
        sbd.Priority = 3;
        Assert.AreEqual(3, sbd.Priority);
        var a = sbd.CreateState("A", StateKind.Do);
        var b = sbd.CreateState("B", StateKind.Do);
        b.IsEndState = true;
        var sent = sbd.CreateTransition("AB", a, b);
        sent.Priority = 2;
        Assert.AreEqual(2, sent.Priority);
        Assert.AreEqual(1, doc.RawGraph.Triples.Count(t => t.Subject.Value == sent.Iri
            && t.Predicate.Value == StandardPass.hasPriorityNumber), "replaces the old value");
        Assert.AreEqual(0, doc.Validate().OfRule("behavior-priority").Count);
        Assert.AreEqual(0, doc.Validate().OfRule("layer-priority").Count);
    }

    [TestMethod]
    public void ElementByIdWithKind()
    {
        var doc = PassDocument.Create("http://example.org/new");
        var layer = doc.CreateProcessModel("Model").CreateLayer("Base");
        var customer = layer.CreateSubject("Customer");
        var sbd = customer.CreateBaseBehavior("SBD_Customer");
        Assert.AreEqual(customer, doc.ElementById<Subject>("Customer"));
        Assert.AreEqual(sbd, doc.ElementById<SubjectBehavior>("SBD_Customer"));
        Assert.IsNull(doc.ElementById<State>("Customer"), "not of that kind");
        Assert.IsNull(doc.ElementById<Subject>("Nobody"));
        Assert.AreEqual(customer, doc.ElementById<PassElement>("Customer"));
        // Several elements with one ID: of those of the kind, the one with the smallest IRI
        var dup = sbd.CreateState("Dup", StateKind.Do);
        dup.Id = "Customer";
        Assert.AreEqual(customer, doc.ElementById<Subject>("Customer"));
        Assert.AreEqual(dup, doc.ElementById<State>("Customer"));
        Assert.AreEqual(customer, doc.ElementById("Customer"), "#Customer < #Dup");
    }

    [TestMethod]
    public void SavesAndLoadsFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "alps-api-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var doc = PassDocument.Create("http://example.org/file");
            doc.CreateProcessModel("Model").CreateSubject("Clerk").SetLabel("Clerk", "en");
            foreach (var name in new[] { "m.owl", "m.ttl", "m.nt", "m.jsonld" })
            {
                var path = Path.Combine(dir, name);
                doc.Save(path);
                var loaded = PassDocument.Load(path);
                Assert.AreEqual("http://example.org/file", loaded.BaseIri, name);
                Assert.AreEqual("Clerk", loaded.ProcessModels.Single().Subjects.Single().Label, name);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void DeletesWithEverythingThatGoesWithIt()
    {
        var doc = ParseTtl();
        var revision = doc.Revision;
        doc.ElementById("S")!.Delete();
        Assert.IsTrue(doc.Revision > revision);
        Assert.IsNull(doc.ElementById("A"));
        Assert.IsNull(doc.Element("http://example.org/m#T"));
        Assert.AreEqual(0, doc.ProcessModels[0].Subjects.Count);
    }

    [TestMethod]
    public void NoticesDirectEditsOfTheRawGraph()
    {
        var doc = ParseTtl();
        var a = (State)doc.ElementById("A")!;
        Assert.AreEqual(StateKind.Do, a.Kind);
        var revision = doc.Revision;
        doc.RawGraph.Remove(a.Node, RdfTerm.Iri("http://www.w3.org/1999/02/22-rdf-syntax-ns#type"), RdfTerm.Iri(StandardPass.DoState));
        doc.RawGraph.Add(a.Node, RdfTerm.Iri("http://www.w3.org/1999/02/22-rdf-syntax-ns#type"), RdfTerm.Iri(StandardPass.SendState));
        Assert.IsTrue(doc.Revision > revision);
        Assert.AreEqual(StateKind.Send, ((State)doc.ElementById("A")!).Kind);
        Assert.IsTrue(doc.Graph.IsReadOnly);
        Assert.ThrowsException<InvalidOperationException>(() => doc.Graph.Add(a.Node, a.Node, a.Node));
    }

    [TestMethod]
    public void KindsHaveTheNamesOfTheOtherLibraries()
    {
        Assert.AreEqual("FULLY_SPECIFIED", SubjectKind.FullySpecified.ToConstantName());
        Assert.AreEqual("CHOICE_SEGMENT_PATH", StateKind.ChoiceSegmentPath.ToConstantName());
        Assert.AreEqual("STAND_ALONE_MACRO", SubjectKind.StandAloneMacro.ToConstantName());
        Assert.AreEqual("IRI_REPAIRED", LoadIssueKind.IriRepaired.ToConstantName());
        Assert.AreEqual("FLOW_RESTRICTOR", AlpsTransitionType.FlowRestrictor.ToConstantName());
        Assert.AreEqual(StateKind.ReturnToOrigin, KindNames.Parse<StateKind>("RETURN_TO_ORIGIN"));
    }

    [TestMethod]
    public void LogsLoadIssuesAsWarnings()
    {
        var logger = new ListLogger();
        var previous = AlpsLogging.LoggerFactory;
        AlpsLogging.LoggerFactory = new ListLoggerFactory(logger);
        try
        {
            PassDocument.Parse(@"<?xml version=""1.0""?><rdf:RDF xmlns:rdf=""http://www.w3.org/1999/02/22-rdf-syntax-ns#""><rdf:Description rdf:about=""http://x/a b""/></rdf:RDF>",
                new ParseOptions { Name = "a.owl" });
        }
        finally
        {
            AlpsLogging.LoggerFactory = previous;
        }
        Assert.AreEqual(1, logger.Messages.Count);
        StringAssert.StartsWith(logger.Messages[0], "Warning Loaded a.owl with 1 issue(s); first: line 1: invalid IRI <http://x/a b>");
    }

    internal sealed class ListLoggerFactory : ILoggerFactory
    {
        private readonly ListLogger logger;

        public ListLoggerFactory(ListLogger logger) => this.logger = logger;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => logger;

        public void Dispose()
        {
        }
    }

    internal sealed class ListLogger : ILogger
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add($"{logLevel} {formatter(state, exception)}");
    }
}

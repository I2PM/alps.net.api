// Validation as an application uses it (a port of the validation part of alps.typescript.api's test/api.test.ts and of
// alps.java.api's ValidationTest.anUnchangedDocumentReusesItsValidation). That the findings equal the other libraries'
// is checked by ConformanceTests (validation.txt).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class ValidationTests
{
    [TestMethod]
    public void ReportsAndFilters()
    {
        var doc = ApiTests.ParseTtl();
        var report = doc.Validate();
        Assert.IsTrue(report.Issues.Count > 0);
        Assert.IsTrue(report.Issues.All(i => i.ToString().Contains(i.Rule)));
        Assert.AreEqual(0, doc.Validate(ValidationOptions.Off()).Issues.Count);
        var onlyBehavior = doc.Validate(ValidationOptions.Defaults().Only(Check.Behavior));
        Assert.IsTrue(onlyBehavior.Issues.All(i => i.Check == Check.Behavior));
        var errorsOnly = doc.Validate(ValidationOptions.Defaults().WithMinimumSeverity(Severity.Error));
        Assert.IsTrue(errorsOnly.Issues.All(i => i.Severity == Severity.Error));
        var rule = report.Issues[0].Rule;
        Assert.AreEqual(0, doc.Validate(ValidationOptions.Defaults().Disable(rule)).OfRule(rule).Count);

        // the report's views
        Assert.AreEqual(report.Issues.Count, report.CountByRule().Values.Sum());
        CollectionAssert.AreEqual(report.CountByRule().Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(), report.CountByRule().Keys.ToList());
        Assert.AreEqual(report.Errors.Count == 0, report.Conforms);
        var first = report.Issues[0];
        Assert.AreEqual(first.ElementIri, first.Element(doc)?.Iri);
        CollectionAssert.Contains(report.About(first.Element(doc)!).ToList(), first);
        Assert.AreEqual("INFO", Severity.Info.ToConstantName());
        Assert.AreEqual("LINK_TYPES", Check.LinkTypes.ToConstantName());
    }

    [TestMethod]
    public void FindsErrorsInABrokenModel()
    {
        var doc = ApiTests.ParseTtl();
        // a send state that is also an end state: types the ontology declares disjoint
        var behavior = (SubjectBehavior)doc.Element("http://example.org/m#B")!;
        behavior.CreateState("SendAndEnd", StateKind.Send).IsEndState = true;
        var report = doc.Validate();
        Assert.IsFalse(report.Conforms, report.ToString());
        var disjoint = report.OfRule("disjoint-types").Single();
        Assert.AreEqual(Severity.Error, disjoint.Severity);
        Assert.AreEqual(Check.Contradictions, disjoint.Check);
        Assert.AreEqual("State 'SendAndEnd': is both EndState and SendState, which the ontology declares disjoint", disjoint.Message);
        Assert.AreEqual(Severity.Error, report.Issues[0].Severity, "errors come first");
        StringAssert.StartsWith(report.ToString(), $"{report.Issues.Count} finding(s): {report.Errors.Count} error(s)");
    }

    [TestMethod]
    public void ReusesTheValidationOfAnUnchangedDocument()
    {
        var doc = ApiTests.ParseTtl();
        Assert.IsNull(doc.CurrentValidation, "never validated");
        var first = doc.Validate();
        Assert.AreSame(first, doc.CurrentValidation);
        Assert.AreSame(first, doc.Validate(), "validating the unchanged document again gives the same report");
        Assert.AreSame(first, doc.Validate(ValidationOptions.Defaults().WithValidateOnLoad(true)), "options with the same checks");
        Assert.AreNotSame(first, doc.Validate(ValidationOptions.Defaults().Without(Check.Interaction)), "other checks: validated anew");

        var revision = doc.Revision;
        ((Subject)doc.Element("http://example.org/m#S")!).SetLabel("Kunde", "de");
        Assert.IsTrue(doc.Revision > revision, "a change through the API counts");
        Assert.IsNull(doc.CurrentValidation, "after a change the validation is no longer current");
        Assert.AreNotSame(first, doc.Validate());

        doc.Validate();
        doc.RawGraph.Add(RdfTerm.Iri("http://example.org/x"), RdfTerm.Iri("http://example.org/p"), RdfTerm.Literal("direct"));
        Assert.IsNull(doc.CurrentValidation, "a change made directly in the raw graph counts too");
    }

    [TestMethod]
    public void LogsValidationAndItsReuse()
    {
        var logger = new ApiTests.ListLogger();
        var previous = AlpsLogging.LoggerFactory;
        AlpsLogging.LoggerFactory = new ApiTests.ListLoggerFactory(logger);
        try
        {
            var doc = ApiTests.ParseTtl();
            doc.Validate();
            doc.Validate();
        }
        finally
        {
            AlpsLogging.LoggerFactory = previous;
        }
        Assert.AreEqual(2, logger.Messages.Count, string.Join("\n", logger.Messages));
        StringAssert.StartsWith(logger.Messages[0], "Debug Validated in ");
        StringAssert.Contains(logger.Messages[0], " finding(s) in all");
        Assert.AreEqual("Debug Validation reused: the document has not changed since it was validated with these checks", logger.Messages[1]);
    }

    [TestMethod]
    public void ValidatesOnLoad()
    {
        var reports = new List<ValidationReport>();
        var options = ValidationOptions.Defaults().WithValidateOnLoad(true).WithOnReport(reports.Add);
        var doc = PassDocument.Parse(TtlText(), new ParseOptions { Format = RdfFormat.Turtle, Validation = options });
        Assert.AreSame(options, doc.ValidationOptions);
        Assert.AreEqual(1, reports.Count);
        Assert.AreSame(reports[0], doc.CurrentValidation);

        reports.Clear();
        PassDocument.Parse(TtlText(), new ParseOptions { Format = RdfFormat.Turtle, Validation = options.WithChecks(Array.Empty<Check>()) });
        PassDocument.Parse(TtlText(), new ParseOptions { Format = RdfFormat.Turtle, Validation = ValidationOptions.Defaults().WithOnReport(reports.Add) });
        Assert.AreEqual(0, reports.Count, "not with validation off, nor without ValidateOnLoad");
    }

    [TestMethod]
    public void RefusesToSaveWithErrors()
    {
        var dir = Path.Combine(Path.GetTempPath(), "alps-net-api-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var doc = ApiTests.ParseTtl();
            ((State)doc.Element("http://example.org/m#A")!).IsInitialState = true; // the one error of the example
            var reports = new List<ValidationReport>();
            doc.ValidationOptions = ValidationOptions.Defaults().WithRejectSaveWithErrors(true).WithOnReport(reports.Add);
            Assert.IsTrue(doc.ValidationOptions.ValidateOnSave, "rejecting implies validating");
            var path = Path.Combine(dir, "model.ttl");
            doc.Save(path);
            Assert.AreEqual(1, reports.Count);
            Assert.IsTrue(reports[0].Conforms, reports[0].ToString());
            Assert.IsTrue(File.Exists(path));

            ((SubjectBehavior)doc.Element("http://example.org/m#B")!).CreateState("SendAndEnd", StateKind.Send).IsEndState = true;
            var broken = Path.Combine(dir, "broken.ttl");
            var e = Assert.ThrowsException<IOException>(() => doc.Save(broken));
            StringAssert.StartsWith(e.Message, $"Not saved: validation found {reports[1].Errors.Count} error(s)\n{reports[1]}");
            StringAssert.Contains(e.Message, "disjoint-types");
            Assert.IsFalse(File.Exists(broken));
            Assert.AreEqual(2, reports.Count);

            doc.ValidationOptions = ValidationOptions.Defaults().WithValidateOnSave(true);
            doc.Save(broken);
            Assert.IsTrue(File.Exists(broken), "only validated, not refused");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void OptionsAreImmutable()
    {
        var defaults = ValidationOptions.Defaults();
        var changed = defaults.Without(Check.Interaction, Check.Behavior).Disable("a", "b").WithMinimumSeverity(Severity.Warning);
        Assert.AreEqual(5, defaults.Checks.Count);
        Assert.AreEqual(0, defaults.DisabledRules.Count);
        Assert.AreEqual(Severity.Info, defaults.MinimumSeverity);
        CollectionAssert.AreEqual(new[] { Check.Structure, Check.Contradictions, Check.LinkTypes }, changed.Checks.ToList());
        CollectionAssert.AreEqual(new[] { "a", "b" }, changed.DisabledRules.ToList());
        Assert.AreEqual(Severity.Warning, changed.MinimumSeverity);
        Assert.IsFalse(ValidationOptions.Off().Enabled);
        Assert.IsTrue(changed.Only(Check.Behavior).Runs(Check.Behavior));
        Assert.ThrowsException<ArgumentNullException>(() => ApiTests.ParseTtl().ValidationOptions = null!);
    }

    [TestMethod]
    public void ElementsInAnyPositionOfTheDocumentAreChecked()
    {
        // an IRI the document uses only as a predicate is part of it too (Java's containsResource), here with a type
        // that only the graph with inferences holds
        var doc = PassDocument.Parse(ApiTests.Ttl + "<http://example.org/m#A> <http://example.org/m#Linked> <http://example.org/m#E> .",
            new ParseOptions { Format = RdfFormat.Turtle });
        var graph = doc.Graph;
        typeof(PassGraph).GetField("readOnly", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(graph, false);
        graph.Add(RdfTerm.Iri("http://example.org/m#Linked"), RdfTerm.Iri("http://www.w3.org/1999/02/22-rdf-syntax-ns#type"),
            RdfTerm.Iri(StandardPass.Transition));
        var rules = doc.Validate().Issues.Where(i => i.ElementIri == "http://example.org/m#Linked").Select(i => i.Rule).ToList();
        CollectionAssert.Contains(rules, "transition-source");
    }

    [TestMethod]
    public void IrisAreSplitAsJenaDoes()
    {
        Assert.AreEqual("FullySpecifiedSubject", Internal.Text.JenaLocalName(StandardPass.NS + "FullySpecifiedSubject"));
        Assert.AreEqual(StandardPass.NS + "1", Internal.Text.JenaNamespace(StandardPass.NS + "1Subject"));
        Assert.AreEqual("Subject", Internal.Text.JenaLocalName(StandardPass.NS + "1Subject"));
        Assert.AreEqual("Specified", Internal.Text.JenaLocalName(StandardPass.NS + "Fully%20Specified"));
        Assert.AreEqual("Sub-ject.v2", Internal.Text.JenaLocalName(StandardPass.NS + "Sub-ject.v2"));
        Assert.AreEqual("_9", Internal.Text.JenaLocalName(StandardPass.NS + "_9"));
        Assert.AreEqual((char)0xDC + "ber", Internal.Text.JenaLocalName("http://x/ns#" + (char)0xDC + "ber"));
        Assert.AreEqual("bc", Internal.Text.JenaLocalName("http://example.org/a/%41bc"));
        Assert.AreEqual("", Internal.Text.JenaLocalName("http://example.org/x%2"));
        Assert.AreEqual("", Internal.Text.JenaLocalName("http://example.org/9"));
        Assert.AreEqual("urn:x:1", Internal.Text.JenaNamespace("urn:x:1"));
        Assert.AreEqual("e", Internal.Text.JenaLocalName("mailto:me"));
    }

    [TestMethod]
    public void TiesAreOrderedByMessageInUtf16CodeUnits()
    {
        var issues = ApiTests.ParseTtl().Validate().Issues;
        for (var i = 1; i < issues.Count; i++)
        {
            var (a, b) = (issues[i - 1], issues[i]);
            if (a.Severity == b.Severity && a.Rule == b.Rule && a.ElementIri == b.ElementIri)
            {
                Assert.IsTrue(string.CompareOrdinal(a.Message, b.Message) <= 0, $"{a.Message} before {b.Message}");
            }
        }
    }

    private static string TtlText() => ApiTests.Ttl;
}

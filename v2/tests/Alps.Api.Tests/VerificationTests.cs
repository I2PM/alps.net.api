// How the verification is called: choosing models, layers left out, wrong arguments, and the forms of the report. What it
// finds is tested with the shared cases (VerificationCasesTests).

using System;
using System.Linq;
using Alps.Api.Verification;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using VerificationSeverity = Alps.Api.Verification.Severity;

namespace Alps.Api.Tests;

[TestClass]
public class VerificationTests
{
    private const string Prefixes =
        "@prefix s: <http://www.i2pm.net/standard-pass-ont#> .\n@prefix a: <http://www.imi.kit.edu/abstract-pass-ont#> .\n"
        + "@prefix x: <http://example.org/x#> .\n@prefix y: <http://example.org/y#> .\n";

    private const string Specification = "x:X a s:PASSProcessModel ; s:contains x:P ; s:hasModelComponentLabel \"The \\\"plan\\\"\" .\n"
        + "x:P a s:FullySpecifiedSubject .\n";

    private const string Implementation = "y:Y a s:PASSProcessModel ; s:hasModelComponentID \"Y\" ; s:contains y:P , y:L .\n"
        + "y:P a s:FullySpecifiedSubject ; a:implements x:P , x:Missing .\n"
        + "y:L a a:BaseLayer ; s:hasModelComponentLabel \"Extra\" ; s:contains y:Q .\ny:Q a s:FullySpecifiedSubject .\n";

    private static PassDocument Load(string turtle) =>
        PassDocument.Parse(Prefixes + turtle, new ParseOptions { Format = RdfFormat.Turtle, BaseIri = "http://example.org/base" });

    private static ProcessModel X => ModelVerifier.Choose(Load(Specification));

    private static ProcessModel Y => ModelVerifier.Choose(Load(Implementation));

    [TestMethod]
    public void ChooseTakesTheOnlyModelOrTheNamedOne()
    {
        var both = Load(Specification + Implementation);
        Assert.AreEqual("http://example.org/x#X", ModelVerifier.Choose(both, "http://example.org/x#X").Iri);
        Assert.AreEqual("http://example.org/x#X", ModelVerifier.Choose(both, "The \"plan\"").Iri);
        Assert.AreEqual("http://example.org/y#Y", ModelVerifier.Choose(both, "Y").Iri);
        const string holds = "; the file holds: [\"The \"plan\"\" <http://example.org/x#X>, \"Y\" <http://example.org/y#Y>]";
        Assert.AreEqual("Several process models, name one" + holds,
            Assert.ThrowsException<ArgumentException>(() => ModelVerifier.Choose(both)).Message);
        Assert.AreEqual("No such process model" + holds,
            Assert.ThrowsException<ArgumentException>(() => ModelVerifier.Choose(both, "nothing")).Message);
    }

    [TestMethod]
    public void WrongArgumentsAreRefused()
    {
        var x = X;
        var y = Y;
        Assert.AreEqual("No such layer: nothing",
            Assert.ThrowsException<ArgumentException>(() => ModelVerifier.Verify(x, y, without: new[] { "nothing" })).Message);
        Assert.AreEqual("The same model is given twice: http://example.org/x#X",
            Assert.ThrowsException<ArgumentException>(() => ModelVerifier.Verify(x, x)).Message);
        Assert.ThrowsException<ArgumentException>(() => ModelVerifier.VerifyAll(new[] { x, x }, y));
        Assert.AreEqual("No specification is given",
            Assert.ThrowsException<ArgumentException>(() => ModelVerifier.VerifyAll(Array.Empty<ProcessModel>(), y)).Message);
    }

    [TestMethod]
    public void LayersAreLeftOutByLabelAndNothingIsChanged()
    {
        var y = Y;
        var before = y.Document.ContentHash();
        Assert.AreEqual(VerificationResult.Valid, ModelVerifier.Verify(X, y, without: new[] { "Extra" }).Result);
        Assert.AreEqual(before, y.Document.ContentHash());
    }

    [TestMethod]
    public void BothModelsCanBeInOneDocument()
    {
        var both = Load(Specification + Implementation);
        var x = ModelVerifier.Choose(both, "http://example.org/x#X");
        var y = ModelVerifier.Choose(both, "Y");
        Assert.AreEqual(VerificationResult.Valid, ModelVerifier.Verify(x, y).Result);
        Assert.AreEqual("M1", ModelVerifier.Verify(y, x).FindingsOf(VerificationSeverity.Error).Single().Rule);
    }

    [TestMethod]
    public void TheReportIsTextAndJson()
    {
        var open = ModelVerifier.Verify(X, Y);
        const string message = "\"P\" implements <http://example.org/x#Missing>, which does not exist in the specification.";
        Assert.AreEqual("\"Y\" implements \"The \"plan\"\": valid (open world)\n  warning [M5] " + message + "\n", open.ToString());
        Assert.AreEqual("{\n  \"specification\": {\"name\": \"The \\\"plan\\\"\", \"iri\": \"http://example.org/x#X\"},\n"
            + "  \"implementation\": {\"name\": \"Y\", \"iri\": \"http://example.org/y#Y\"},\n"
            + "  \"mode\": \"open world\",\n  \"result\": \"valid\",\n  \"findings\": [\n"
            + "    {\"rule\": \"M5\", \"severity\": \"warning\", \"inSpecification\": null, "
            + "\"inImplementation\": {\"name\": \"P\", \"iri\": \"http://example.org/y#P\"}, "
            + "\"message\": \"" + message.Replace("\"", "\\\"") + "\", \"path\": []}\n  ]\n}\n", open.ToJson());

        var strict = JObject.Parse(ModelVerifier.Verify(X, Y, Mode.Strict).ToJson());
        Assert.AreEqual("strict", (string?)strict["mode"]);
        Assert.AreEqual("not valid", (string?)strict["result"]);
        Assert.AreEqual("error", (string?)strict["findings"]![0]!["severity"]);
    }
}

// The canonical Turtle form and the content hash (alps.conformance FORMAT.md, canonical.ttl); a port of
// alps.java.api's CanonicalTurtleTest.

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Alps.Api.Internal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class CanonicalTurtleTests
{
    // Verbatim strings take the line endings of this file, which git may check out as CRLF on Windows; the canonical
    // form always uses LF.
    private static string Lf(string text) => text.Replace("\r\n", "\n");

    private static readonly string Prefixes = Lf(@"@prefix alps: <http://www.imi.kit.edu/abstract-pass-ont#> .
@prefix owl: <http://www.w3.org/2002/07/owl#> .
@prefix pass: <http://www.i2pm.net/standard-pass-ont#> .
@prefix rdf: <http://www.w3.org/1999/02/22-rdf-syntax-ns#> .
@prefix rdfs: <http://www.w3.org/2000/01/rdf-schema#> .
@prefix xsd: <http://www.w3.org/2001/XMLSchema#> .
");

    private static PassDocument Turtle(string text) =>
        PassDocument.Parse(text, new ParseOptions { Format = RdfFormat.Turtle, BaseIri = "http://example.org/" });

    private static string Canonical(PassDocument doc) => doc.Serialize(RdfFormat.CanonicalTurtle);

    private static string NewDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "alps-api-canonical-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public void LayoutPrefixesAndEscaping()
    {
        var doc = Turtle(Prefixes + @"@prefix : <http://example.org/m#> .
:Model a pass:PASSProcessModel ; pass:hasModelComponentLabel ""Order"", ""Bestellung""@de .
:S pass:hasModelComponentComment ""tab\there \""quoted\"" back\\slash\nline\u0001end"" .
:S <http://example.org/other#p> ""1.0""^^xsd:decimal , ""x""^^<http://example.org/dt> .
:S pass:hasModelComponentID ""a.b"" ; rdfs:seeAlso <http://example.org/m#a.b> .
");
        Assert.AreEqual("@prefix : <http://example.org/m#> .\n" + Prefixes + Lf(@"
:Model pass:hasModelComponentLabel ""Bestellung""@de .
:Model pass:hasModelComponentLabel ""Order"" .
:Model a pass:PASSProcessModel .

:S <http://example.org/other#p> ""1.0""^^xsd:decimal .
:S <http://example.org/other#p> ""x""^^<http://example.org/dt> .
:S pass:hasModelComponentComment ""tab\there \""quoted\"" back\\slash\nline\u0001end"" .
:S pass:hasModelComponentID ""a.b"" .
:S rdfs:seeAlso <http://example.org/m#a.b> .
"), Canonical(doc));
    }

    [TestMethod]
    public void NoDefaultPrefixWhenModelsDiffer()
    {
        var doc = Turtle(Prefixes + @"<http://example.org/a#M> a pass:PASSProcessModel .
<http://example.org/b/M> a pass:PASSProcessModel .
");
        StringAssert.StartsWith(Canonical(doc), Prefixes + "\n<http://example.org/a#M> a pass:PASSProcessModel .\n");
    }

    [TestMethod]
    public void StableAcrossFormatsAndReloads()
    {
        var doc = Turtle(Prefixes + @"<http://example.org/m#M> a pass:PASSProcessModel ; pass:contains <http://example.org/m#S> .
<http://example.org/m#S> a pass:FullySpecifiedSubject ; pass:hasModelComponentLabel ""Kunde""@de, ""Customer""@en .
<http://example.org/m#C> rdfs:subClassOf [ a owl:Restriction ; owl:onProperty <http://example.org/m#p> ;
        owl:someValuesFrom [ a owl:Class ; owl:oneOf ( ""a"" ""b"" ) ] ] .
");
        var text = Canonical(doc);
        var hash = doc.ContentHash();
        Assert.AreEqual(CanonicalTurtle.Sha256(text), hash);
        var dir = NewDirectory();
        try
        {
            foreach (var name in new[] { "m.ttl", "m.nt", "m.jsonld", "m.owl" })
            {
                var path = Path.Combine(dir, name);
                doc.Save(path);
                var again = PassDocument.Load(path);
                Assert.AreEqual(text, Canonical(again), name);
                Assert.AreEqual(hash, again.ContentHash(), name);
            }
            var c = Path.Combine(dir, "c.ttl");
            doc.Save(c, RdfFormat.CanonicalTurtle);
            CollectionAssert.AreEqual(new UTF8Encoding(false).GetBytes(text), File.ReadAllBytes(c), "UTF-8 without a byte order mark");
            Assert.AreEqual(text, Canonical(PassDocument.Load(c)), "loading the canonical form changes nothing");
            // a file name that suggests another format does not matter; SaveOptions.Format names it too
            var other = Path.Combine(dir, "c.owl");
            doc.Save(other, RdfFormat.CanonicalTurtle);
            Assert.AreEqual(text, File.ReadAllText(other));
            doc.Save(Path.Combine(dir, "d.txt"), new SaveOptions { Format = RdfFormat.CanonicalTurtle });
            Assert.AreEqual(text, File.ReadAllText(Path.Combine(dir, "d.txt")));
            // reading it, named, is reading Turtle
            var named = PassDocument.Parse(text, new ParseOptions { Format = RdfFormat.CanonicalTurtle });
            Assert.AreEqual(text, Canonical(named));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void BlankNodesGetNamesFromTheirContent()
    {
        // Two identical restrictions on one class, each with a nested list: names must be distinct and consistent
        var text = Prefixes + @"<http://example.org/m#M> a pass:PASSProcessModel .
<http://example.org/m#C> rdfs:subClassOf [ a owl:Restriction ; owl:onProperty <http://example.org/m#p> ;
        owl:someValuesFrom [ a owl:Class ; owl:oneOf ( ""a"" ""b"" ) ] ] ,
    [ a owl:Restriction ; owl:onProperty <http://example.org/m#p> ;
        owl:someValuesFrom [ a owl:Class ; owl:oneOf ( ""a"" ""b"" ) ] ] ,
    [ a owl:Restriction ; owl:onProperty <http://example.org/m#q> ] .
";
        var first = Canonical(Turtle(text));
        Assert.AreEqual(first, Canonical(Turtle(first)), "the canonical form of the canonical form is itself");
        var lines = first.Split('\n');
        Assert.IsTrue(lines.Any(l => Regex.IsMatch(l, "^:C rdfs:subClassOf _:b[0-9a-f]{16}_2 \\.$")), first);
        // Each blank node has exactly one name and appears as subject in one group
        var subjects = lines.Where(l => l.StartsWith("_:", StringComparison.Ordinal)).Select(l => l.Substring(0, l.IndexOf(' '))).Distinct().Count();
        Assert.AreEqual(3 + 2 + 2 * 2, subjects, first); // 3 restrictions, 2 classes, 2 lists of 2 cells
        // Statement order in the input does not matter
        var reordered = Prefixes + @"<http://example.org/m#C> rdfs:subClassOf [ a owl:Restriction ; owl:onProperty <http://example.org/m#q> ] ,
    [ owl:someValuesFrom [ owl:oneOf ( ""a"" ""b"" ) ; a owl:Class ] ; owl:onProperty <http://example.org/m#p> ; a owl:Restriction ] ,
    [ a owl:Restriction ; owl:onProperty <http://example.org/m#p> ;
        owl:someValuesFrom [ a owl:Class ; owl:oneOf ( ""a"" ""b"" ) ] ] .
<http://example.org/m#M> a pass:PASSProcessModel .
";
        Assert.AreEqual(first, Canonical(Turtle(reordered)));
    }

    [TestMethod]
    public void SharedBlankNodesAreRefused()
    {
        var doc = Turtle(Prefixes + @"_:x a owl:Restriction .
<http://example.org/A> rdfs:subClassOf _:x .
<http://example.org/B> rdfs:subClassOf _:x .
");
        Assert.ThrowsException<InvalidOperationException>(() => doc.ContentHash());
        var e = Assert.ThrowsException<InvalidOperationException>(() => Canonical(doc));
        StringAssert.Contains(e.Message, "several statements");
        var dir = NewDirectory();
        try
        {
            var path = Path.Combine(dir, "refused.ttl");
            File.WriteAllText(path, "before");
            var io = Assert.ThrowsException<IOException>(() => doc.Save(path, RdfFormat.CanonicalTurtle));
            StringAssert.Contains(io.Message, "several statements");
            Assert.AreEqual("before", File.ReadAllText(path), "a refused save leaves the file as it was");
            // Other formats still work
            doc.Save(Path.Combine(dir, "ok.ttl"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public void BlankNodesThatReachThemselvesAreRefused()
    {
        var doc = Turtle(Prefixes + @"_:x rdfs:subClassOf _:y .
_:y rdfs:subClassOf _:x .
");
        var e = Assert.ThrowsException<InvalidOperationException>(() => doc.ContentHash());
        StringAssert.Contains(e.Message, "reach themselves");
    }

    [TestMethod]
    public void LanguageTagsTurtleCannotWriteAreRefused()
    {
        // en_US is possible in RDF/XML (and read as Jena reads it), but Turtle's LANGTAG cannot write it
        var doc = PassDocument.Parse(@"<?xml version=""1.0""?>
<rdf:RDF xmlns:rdf=""http://www.w3.org/1999/02/22-rdf-syntax-ns#"" xmlns:pass=""http://www.i2pm.net/standard-pass-ont#"">
  <pass:PASSProcessModel rdf:about=""http://example.org/m#M"">
    <pass:hasModelComponentLabel xml:lang=""en_US"">Order</pass:hasModelComponentLabel>
  </pass:PASSProcessModel>
</rdf:RDF>
", new ParseOptions { Format = RdfFormat.RdfXml });
        var e = Assert.ThrowsException<InvalidOperationException>(() => doc.ContentHash());
        Assert.AreEqual("Cannot write canonical Turtle: the language tag \"en_US\" cannot be written in Turtle", e.Message);
        Assert.ThrowsException<InvalidOperationException>(() => Canonical(doc));
        // tags Turtle can write: letters, then groups of letters and digits
        var ok = Turtle(Prefixes + "<http://example.org/m#M> a pass:PASSProcessModel ; pass:hasModelComponentLabel \"a\"@de-CH-1996, \"b\"@x-private1 .\n");
        StringAssert.Contains(Canonical(ok), "\"a\"@de-CH-1996");
    }

    [TestMethod]
    public void AnyChangeChangesTheHash()
    {
        var doc = Turtle(Prefixes + "<http://example.org/m#M> a pass:PASSProcessModel .\n");
        var before = doc.ContentHash();
        doc.ProcessModels[0].SetLabel("x", "en");
        Assert.AreNotEqual(before, doc.ContentHash());
        doc.ProcessModels[0].SetLabel(null, "en");
        Assert.AreEqual(before, doc.ContentHash());
    }

    [TestMethod]
    public void UnpairedSurrogatesAreWrittenAsReplacementCharacters()
    {
        var doc = PassDocument.Create("http://example.org/m");
        doc.RawGraph.Add(RdfTerm.Iri("http://example.org/m#S\uDC00"), RdfTerm.Iri("http://example.org/m#p"),
            RdfTerm.Literal("a\uD800b \U0001F600"));
        StringAssert.Contains(Canonical(doc), "<http://example.org/m#S\uFFFD> <http://example.org/m#p> \"a\uFFFDb \U0001F600\" .\n");
        var model = doc.CreateProcessModel("M");
        model.Comment = "pair \U0001F600 lone \uD800 end \uDC00";
        StringAssert.Contains(Canonical(doc), "\"pair \U0001F600 lone \uFFFD end \uFFFD\"");
        Assert.AreEqual(CanonicalTurtle.Sha256(Canonical(doc)), doc.ContentHash());
    }

    [TestMethod]
    public void Sha256OfTheStandardLibrary()
    {
        Assert.AreEqual("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", CanonicalTurtle.Sha256(""));
        Assert.AreEqual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", CanonicalTurtle.Sha256("abc"));
        // of the UTF-8 bytes (a code point outside the BMP is four bytes, not two UTF-16 code units)
        Assert.AreEqual("480eec2ac90675fd48de4593b4677e063d4fb9e17cbc335cadfc758f3d3d60ac", CanonicalTurtle.Sha256("\u00FC\U0001F600"));
    }
}

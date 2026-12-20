// Reading as Java (Jena) reads: IRIs as written, RDF/XML in single-byte charsets with Java's tables, the lines of
// invalid literals next to a DTD. That whole models read the same is checked by ConformanceTests.

using System.Linq;
using System.Text;
using Alps.Api.Internal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class ReadingTests
{
    private const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    private static readonly string U = ((char)0xDC).ToString();   // U with diaeresis
    private static readonly string Ae = ((char)0xE4).ToString();  // a with diaeresis

    [TestMethod]
    public void TurtleIrisAreReadAsWritten()
    {
        // System.Uri would percent-encode non-ASCII characters, lowercase the host, drop the default port and decode
        // %7e; Jena only resolves (removing dot segments)
        var ttl = $"@prefix a: <http://x/{Ae}#> .\n"
            + $"<http://X.org/a/../b> <http://x.org:80/p> <HTTP://x/%7e%41> .\n"
            + $"<http://x/s#{U}1> a <http://x/ns#{U}2> .\n"
            + $"<urn:a:{U}> <http://x/p> <rel/../x#{Ae}> .\n"
            + $"a:b a:c \"x\"^^<http://x/dt#{Ae}> .\n"
            + "<http://x/s#\\u00DC3> <http://x/p> <http://x/s#%C3%9C4> .";
        var triples = RdfParsers.Parse(ttl, RdfFormat.Turtle, "http://base/dir/");
        string[] Row(int i) => new[] { triples[i].Subject.Value, triples[i].Predicate.Value, triples[i].Object.Value };
        CollectionAssert.AreEqual(new[] { "http://X.org/b", "http://x.org:80/p", "HTTP://x/%7e%41" }, Row(0));
        CollectionAssert.AreEqual(new[] { $"http://x/s#{U}1", Rdf + "type", $"http://x/ns#{U}2" }, Row(1));
        CollectionAssert.AreEqual(new[] { $"urn:a:{U}", "http://x/p", $"http://base/dir/x#{Ae}" }, Row(2));
        CollectionAssert.AreEqual(new[] { $"http://x/{Ae}#b", $"http://x/{Ae}#c", "x" }, Row(3));
        Assert.AreEqual($"http://x/dt#{Ae}", triples[3].Object.Datatype);
        CollectionAssert.AreEqual(new[] { $"http://x/s#{U}3", "http://x/p", "http://x/s#%C3%9C4" }, Row(4));
    }

    [TestMethod]
    public void RdfXmlIrisAreReadAsWritten()
    {
        var xml = "<?xml version='1.0'?><rdf:RDF xmlns:rdf='" + Rdf + "' xmlns:a='http://x/ns#' xmlns:b='http://x/" + Ae + "#'>"
            + $"<rdf:Description rdf:about='http://x/s#{U}1'><a:p rdf:resource='{Ae}/rel'/><b:q rdf:resource='http://X.org/a/../b'/>"
            + $"<a:r rdf:resource='&#xDC;x'/></rdf:Description><a:T rdf:ID='{U}lf'/></rdf:RDF>";
        var triples = RdfParsers.Parse(xml, RdfFormat.RdfXml, "http://base/dir/");
        string Find(string predicate) => triples.Single(t => t.Predicate.Value == predicate).Object.Value;
        Assert.IsTrue(triples.Take(3).All(t => t.Subject.Value == $"http://x/s#{U}1"));
        Assert.AreEqual($"http://base/dir/{Ae}/rel", Find("http://x/ns#p"));
        Assert.AreEqual("http://X.org/b", Find($"http://x/{Ae}#q"));
        Assert.AreEqual($"http://base/dir/{U}x", Find("http://x/ns#r"));
        Assert.AreEqual($"http://base/dir/#{U}lf", triples.Single(t => t.Object.Value == "http://x/ns#T").Subject.Value);
    }

    [TestMethod]
    public void IrisAreResolvedAsRfc3986()
    {
        Assert.AreEqual("http://a/b/c/g", RawIris.Resolve("http://a/b/c/d;p?q", "g"));
        Assert.AreEqual("http://a/g", RawIris.Resolve("http://a/b/c/d;p?q", "../../../g"));
        Assert.AreEqual("http://a/b/c/d;p?y", RawIris.Resolve("http://a/b/c/d;p?q", "?y"));
        Assert.AreEqual("http://a/b/c/d;p?q#s", RawIris.Resolve("http://a/b/c/d;p?q", "#s"));
        Assert.AreEqual("http://g", RawIris.Resolve("http://a/b/c/d;p?q", "//g"));
        Assert.AreEqual("http://a/b/c/g/", RawIris.Resolve("http://a/b/c/d;p?q", "./g/."));
        Assert.AreEqual("http://a/mid/6", RawIris.Resolve("http://a/b/c/d;p?q", "/./../mid/content=5/../6"));
    }

    private static byte[] Labelled(string encoding, params byte[] label)
    {
        var head = Encoding.ASCII.GetBytes($"<?xml version=\"1.0\" encoding=\"{encoding}\"?>\n<rdf:RDF xmlns:rdf=\"{Rdf}\" "
            + "xmlns:pass=\"http://www.i2pm.net/standard-pass-ont#\">\n<pass:PASSProcessModel rdf:about=\"http://x/m#M\">"
            + "<pass:hasModelComponentLabel>");
        var tail = Encoding.ASCII.GetBytes("</pass:hasModelComponentLabel></pass:PASSProcessModel>\n</rdf:RDF>\n");
        return head.Concat(label).Concat(tail).ToArray();
    }

    private static string LabelOf(byte[] data) => PassDocument.Parse(data).ProcessModels.Single().Label!;

    [TestMethod]
    public void SingleByteCharsetsAreDecodedAsJava()
    {
        // windows-1250: 0x8A is S with caron, 0x81 is unassigned (U+FFFD, where .NET gives U+0081)
        Assert.AreEqual(new string(new[] { (char)0x160, (char)0xFFFD, (char)0x20AC }), LabelOf(Labelled("windows-1250", 0x8A, 0x81, 0x80)));
        Assert.AreEqual(LabelOf(Labelled("windows-1250", 0x8A, 0x81)), LabelOf(Labelled("CP1250", 0x8A, 0x81)));
        // ISO-8859-15 (latin9): 0xA4 is the euro sign
        Assert.AreEqual(((char)0x20AC).ToString(), LabelOf(Labelled("latin9", 0xA4)));
        // ISO-8859-7: 0xA1 is a left single quotation mark in Java (U+02BD in .NET), 0xAE unassigned
        Assert.AreEqual(new string(new[] { (char)0x2018, (char)0xFFFD }), LabelOf(Labelled("ISO-8859-7", 0xA1, 0xAE)));
        // IBM437 (a DOS code page): 0x80 is C with cedilla
        Assert.AreEqual(((char)0xC7).ToString(), LabelOf(Labelled("IBM437", 0x80)));
        // US-ASCII: bytes above 0x7F are U+FFFD
        Assert.AreEqual(((char)0xFFFD).ToString(), LabelOf(Labelled("US-ASCII", 0xE4)));
        // a name Java does not know: UTF-8
        Assert.AreEqual(Ae, LabelOf(Labelled("no-such-charset", 0xC3, 0xA4)));
    }

    [TestMethod]
    public void InvalidLiteralsAfterAnEntityWithLineBreaksKeepTheirLines()
    {
        // lines as alps.java.api 1.1.1 gives them (the line break in the entity value is repaired to %0A)
        var xml = "<?xml version=\"1.0\"?>\n<!DOCTYPE rdf:RDF [\n  <!ENTITY xsd \"http://www.w3.org/2001/XMLSchema#\">\n"
            + "<!ENTITY two \"x\ny\">\n]>\n<rdf:RDF xmlns:rdf=\"" + Rdf + "\"\n         xmlns:pass=\"http://www.i2pm.net/standard-pass-ont#\">\n"
            + "  <pass:PASSProcessModel rdf:about=\"http://example.org/m#Model\">\n"
            + "    <pass:hasModelComponentLabel>&two;</pass:hasModelComponentLabel><pass:hasPriorityNumber rdf:datatype=\"&xsd;positiveInteger\">0</pass:hasPriorityNumber>\n"
            + "    <pass:hasModelComponentID>Model</pass:hasModelComponentID>\n"
            + "    <pass:hasPriorityNumber rdf:datatype=\"http://www.w3.org/2001/XMLSchema#positiveInteger\">-5</pass:hasPriorityNumber>\n"
            + "  </pass:PASSProcessModel>\n</rdf:RDF>\n";
        var issues = PassDocument.Parse(xml).LoadIssues;
        CollectionAssert.AreEqual(new[] { "IRI_REPAIRED 4", "LITERAL_INVALID 9", "LITERAL_INVALID 11" },
            issues.Select(i => $"{i.Kind.ToConstantName()} {i.Line}").ToList());
    }

    [TestMethod]
    public void LanguageTagsAreFormattedAsJena()
    {
        // as Jena's LangTagX.formatLanguageTag gives them (checked against Jena on about 20,000 tags)
        var cases = new[]
        {
            ("x", "x"), ("en_US", "en_US"), ("123", "123"), ("EN-us", "en-US"), ("de-DE-1996", "de-DE-1996"),
            ("zh-hant-tw", "zh-Hant-TW"), ("x-private", "x-private"), ("i-KLINGON", "i-klingon"), ("ZH-min-NAN", "zh-min-nan"),
            ("toolongprimarysubtag", "toolongprimarysubtag"), ("en-a-bbb-x-a-ccc", "en-a-bbb-x-a-ccc"), ("EN-latn-US", "en-Latn-US"),
            ("sgn-be-fr", "sgn-BE-FR"), ("ZZ", "zz"), ("DE-A-XYZ", "de-a-xyz"), ("de-at", "de-AT"), ("en-US-x-Foo-BAR", "en-US-x-foo-bar"),
            ("EN-419", "en-419"), ("ab-cdef-gh", "ab-Cdef-GH"), ("en-us-tOOlongsubtag", "en-US-toolongsubtag"),
            ("ab-cde-fgh-ijk-LMNO", "ab-cde-fgh-ijk-Lmno"), ("en-a-bb-a-cc", "en-a-bb-a-cc"), ("0-x99x", "0-X99x"),
            ("1-Bz", "1-BZ"), ("-ab", "-AB"), ("ab-", "ab-"), ("de-DE.utf8", "de-DE.utf8"), ("BE-a-abcdefghi-abcdefghi-latn",
            "be-a-abcdefghi-abcdefghi-latn"), ("Latn-zh-ab1c", "latn-ZH-ab1c"), ("abcd-efg", "abcd-efg"),
        };
        foreach (var (tag, jena) in cases) Assert.AreEqual(jena, LanguageTags.Format(tag), tag);
        // JSON-LD (Titanium) keeps only RFC 5646 well-formed tags, without the grandfathered ones
        foreach (var kept in new[] { "en-US", "x-private", "en-a-bbb-x-a-ccc", "de-DE-1996", "en-a-bb-a-cc" })
        {
            Assert.IsTrue(LanguageTags.IsWellFormedForJsonLd(kept), kept);
        }
        foreach (var dropped in new[] { "x", "en_US", "123", "i-klingon", "sgn-BE-FR", "toolongprimarysubtag", "en-hant-latn", "en-ab1c" })
        {
            Assert.IsFalse(LanguageTags.IsWellFormedForJsonLd(dropped), dropped);
        }
    }

    [TestMethod]
    public void AnyLanguageTagIsReadInJenasCase()
    {
        string Tags(PassDocument doc) => string.Join(" ", doc.RawGraph.Triples.Where(t => t.Object.Language.Length > 0)
            .OrderBy(t => t.Object.Value, System.StringComparer.Ordinal).Select(t => t.Object.Language));
        var xml = "<?xml version='1.0'?><rdf:RDF xmlns:rdf='" + Rdf + "' xmlns:p='http://x/'><rdf:Description rdf:about='http://x/s'>"
            + "<p:l xml:lang='x'>0</p:l><p:l xml:lang='en_US'>1</p:l><p:l xml:lang='EN-us'>2</p:l><p:l xml:lang='zh-hant-tw'>3</p:l>"
            + "<p:l xml:lang='DE-A-XYZ'>4</p:l><p:l xml:lang='123'>5</p:l></rdf:Description></rdf:RDF>";
        Assert.AreEqual("x en_US en-US zh-Hant-TW de-a-xyz 123", Tags(PassDocument.Parse(xml)));
        var ttl = "<http://x/s> <http://x/p> \"0\"@x , \"1\"@toolongprimarysubtag , \"2\"@EN-us , \"3\"@i-KLINGON .";
        Assert.AreEqual("x toolongprimarysubtag en-US i-klingon", Tags(PassDocument.Parse(ttl, new ParseOptions { Format = RdfFormat.Turtle })));
        var nt = "<http://x/s> <http://x/p> \"0\"@DE-A-XYZ .\n<http://x/s> <http://x/p> \"1\"@x .\n";
        Assert.AreEqual("de-a-xyz x", Tags(PassDocument.Parse(nt, new ParseOptions { Format = RdfFormat.NTriples })));
        // JSON-LD: values with tags that are not well-formed are dropped, as in Jena (Titanium)
        var json = "{\"@id\": \"http://x/s\", \"http://x/p\": [{\"@value\": \"0\", \"@language\": \"x\"},"
            + " {\"@value\": \"1\", \"@language\": \"EN-us\"}, {\"@value\": \"2\", \"@language\": \"x-private\"},"
            + " {\"@value\": \"3\", \"@language\": \"i-klingon\"}, {\"@value\": \"4\", \"@language\": \"en-a-bbb-x-a-ccc\"}]}";
        Assert.AreEqual("en-US x-private en-a-bbb-x-a-ccc", Tags(PassDocument.Parse(json, new ParseOptions { Format = RdfFormat.JsonLd })));
    }

    [TestMethod]
    public void RdfXmlIsRefusedForPropertiesWithoutAnXmlName()
    {
        // as Java: the namespaces are checked first ("Not an RDF IRI"), then the local names
        var ttl = "<http://x/s> <http://example.org/props#1value> \"1\" ; <http://example.org/props/weight.v2> \"2\" .";
        var ok = PassDocument.Parse(ttl, new ParseOptions { Format = RdfFormat.Turtle });
        StringAssert.Contains(ok.Serialize(RdfFormat.RdfXml), "<ns");
        var noName = PassDocument.Parse(ttl + " <http://x/s> <http://example.org/props/9> \"3\" .", new ParseOptions { Format = RdfFormat.Turtle });
        var e = Assert.ThrowsException<System.InvalidOperationException>(() => noName.Serialize(RdfFormat.RdfXml));
        StringAssert.Contains(e.Message, "<http://example.org/props/9>");
        var urn = PassDocument.Parse(ttl + " <http://x/s> <http://example.org/props/9> \"3\" ; <urn:x-props:limit-5> \"4\" .",
            new ParseOptions { Format = RdfFormat.Turtle });
        e = Assert.ThrowsException<System.InvalidOperationException>(() => urn.Serialize(RdfFormat.RdfXml));
        Assert.AreEqual("Could not write the document as RDF_XML: Not an RDF IRI: <urn:x-props:>", e.Message);
        foreach (var format in new[] { RdfFormat.Turtle, RdfFormat.NTriples, RdfFormat.JsonLd }) Assert.IsTrue(urn.Serialize(format).Length > 0);
        var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.Guid.NewGuid() + ".owl");
        Assert.ThrowsException<System.IO.IOException>(() => urn.Save(path));
        Assert.IsFalse(System.IO.File.Exists(path), "nothing written");
    }

    [TestMethod]
    public void RdfXmlIsRefusedForCharactersXmlDoesNotAllow()
    {
        // as Java (Jena): such a file could not be read back; tab, line feed and carriage return are fine
        var ok = PassDocument.Parse("<http://x/s> <http://x/p#v> \"tab\\t lf\\n cr\\r \\u00FC\" .", new ParseOptions { Format = RdfFormat.Turtle });
        StringAssert.Contains(ok.Serialize(RdfFormat.RdfXml), "tab\t lf\n cr");
        foreach (var bad in new[] { "\\u0001", "\\u0008", "\\u000B", "\\u000C", "\\u000E", "\\u001F", "\\uFFFE", "\\uFFFF" })
        {
            var doc = PassDocument.Parse($"<http://x/s> <http://x/p#v> \"a{bad}b\" .", new ParseOptions { Format = RdfFormat.Turtle });
            var e = Assert.ThrowsException<System.InvalidOperationException>(() => doc.Serialize(RdfFormat.RdfXml), bad);
            StringAssert.StartsWith(e.Message, "Could not write the document as RDF_XML: cannot encode (char) ");
            foreach (var format in new[] { RdfFormat.Turtle, RdfFormat.NTriples, RdfFormat.JsonLd }) Assert.IsTrue(doc.Serialize(format).Length > 0);
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), System.Guid.NewGuid() + ".owl");
            Assert.ThrowsException<System.IO.IOException>(() => doc.Save(path));
            Assert.IsFalse(System.IO.File.Exists(path), "nothing written");
        }
        // in an IRI too
        var iri = PassDocument.Create("http://x/m");
        iri.RawGraph.Add(RdfTerm.Iri("http://x/s\u0001"), RdfTerm.Iri("http://x/p#v"), RdfTerm.Literal("x"));
        Assert.ThrowsException<System.InvalidOperationException>(() => iri.Serialize(RdfFormat.RdfXml));
    }

    [TestMethod]
    public void NamespacesAreCheckedAsJena()
    {
        // what Jena's RDF/XML writer accepts as the namespace of a property (alps.java.api 1.1.1, Jena 6.3)
        foreach (var ns in new[] { "http://x/", "urn:ab:c:", "urn:xy-ab:c:", "urn:ab:c?=x:", "urn:ab::", "urn:12:c:", "tag:x,2000:",
            "file:///", "file:a/", "FTP:a/", "FOO:a/", "x:", "mailto:m", "uuid:1234-", "http://x/a?", "https://x.org:8080/", "http://[::1]/" })
        {
            Assert.IsTrue(RdfWriters.IsRdfNamespace(ns), ns);
        }
        foreach (var ns in new[] { "urn:x-props:", "urn:a:", "urn:", "urn:a/", "urn:a:b:", "urn:x-y:a:", "URN:ab:c:", "Urn:ab:c:",
            "urn:-ab:c:", "urn:ab-:c:", "urn:ab:c?", "urn:ab:c?-x:", "http:", "https:", "http:///", "HTTP://x/", "Https://x/",
            "File:a/", "http://x@/", "http://:80/", "http://x:abc/", "urn:abcdefghijklmnopqrstuvwxyz0123456789:c:" })
        {
            Assert.IsFalse(RdfWriters.IsRdfNamespace(ns), ns);
        }
    }
}

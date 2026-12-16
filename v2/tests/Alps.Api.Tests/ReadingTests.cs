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
}

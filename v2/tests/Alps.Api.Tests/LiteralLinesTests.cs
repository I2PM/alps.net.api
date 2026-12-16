// The scans that place invalid literals on the line the reference (alps.java.api) names.

using System.Linq;
using Alps.Api.Internal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class LiteralLinesTests
{
    private const string Xsd = "http://www.w3.org/2001/XMLSchema#";

    [TestMethod]
    public void TurtleScanFindsStringsWithTheirLines()
    {
        var text = "# \"no\" in a comment\n<http://x/a\"b> <p> \"x\"^^<d> ;\n <q> \"\"\"multi\nline\"\"\" , 'a\\u00e4\\tb' .\n<r> <s> '''it's'''^^<d> .";
        var tokens = TurtleScan.Scan(text)!;
        Assert.AreEqual(4, tokens.Count);
        Assert.AreEqual((2, "x", true), (tokens[0].Line, tokens[0].Value, tokens[0].Typed));
        Assert.AreEqual((3, "multi\nline", false), (tokens[1].Line, tokens[1].Value, tokens[1].Typed));
        Assert.AreEqual("a" + (char)0xE4 + "\tb", tokens[2].Value);
        Assert.AreEqual(4, tokens[2].Line);
        Assert.AreEqual((5, "it's", true), (tokens[3].Line, tokens[3].Value, tokens[3].Typed));
    }

    [TestMethod]
    public void TurtleScanResolvesEscapes()
    {
        var tokens = TurtleScan.Scan("<a> <p> \"\\u0074wo\\U0001F600\\\"\\\\\\n\"^^<d> .")!;
        Assert.AreEqual("two" + char.ConvertFromUtf32(0x1F600) + "\"\\\n", tokens.Single().Value);
        Assert.IsTrue(tokens.Single().Typed);
    }

    [TestMethod]
    public void TurtleScanGivesUpOnWhatItCannotRead()
    {
        Assert.IsNull(TurtleScan.Scan("<a> <p> \"unterminated ."));
        Assert.IsNull(TurtleScan.Scan("<a> <p> \"line\nbreak\" ."));
        Assert.IsNull(TurtleScan.Scan("<a> <p> <unterminated"));
        Assert.IsNotNull(TurtleScan.Scan("<a> <p> <<( <a> <b> <c> )>> ."));
    }

    [TestMethod]
    public void TurtleLinesAreWhereTheLiteralStarts()
    {
        var ttl = "@prefix xsd: <" + Xsd + "> .\n"
            + "# P9X in a comment\n"
            + "<http://x/P8X> <http://x/c> \"an aP7Xb comment\" .\n"
            + "<http://x/s> <http://x/d> \"P8X\"^^xsd:dayTimeDuration ;\n"
            + "  <http://x/e> \"P7X\"^^xsd:dayTimeDuration ;\n"
            + "  <http://x/f> \"P9X\"^^xsd:dayTimeDuration ;\n"
            + "  <http://x/g> \"\\u0074wo\"^^xsd:int .\n";
        var doc = PassDocument.Parse(ttl, new ParseOptions { Format = RdfFormat.Turtle });
        var lines = doc.LoadIssues.ToDictionary(i => i.Original, i => i.Line);
        Assert.AreEqual(4, lines["P8X"]);
        Assert.AreEqual(5, lines["P7X"]);
        Assert.AreEqual(6, lines["P9X"]);
        Assert.AreEqual(7, lines["two"]);
    }

    [TestMethod]
    public void RdfXmlScanFindsTypedElementsAndTheirEndTags()
    {
        var xml = "<?xml version=\"1.0\"?>\n"
            + "<!DOCTYPE rdf:RDF [ <!ENTITY e \"x\"> ]>\n"
            + "<!-- <r:p r:datatype=\"d\">no</r:p> -->\n"
            + "<r:RDF xmlns:r=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\" xmlns:p=\"http://x/\">\n"
            + "  <r:Description r:about=\"http://x/s\" p:a=\"P2X\">\n"
            + "    <p:b r:datatype=\"http://x/d&amp;\">&#x73;i&lt;<!-- c -->x\n"
            + "    </p:b>\n"
            + "    <p:c r:datatype=\"d\"><![CDATA[se<ven]]></p:c\n"
            + "    >\n"
            + "    <p:d r:datatype=\"d\"/>\n"
            + "    <p:e xml:lang=\"en\">plain</p:e>\n"
            + "  </r:Description>\n"
            + "</r:RDF>\n";
        var literals = RdfXmlScan.Scan(xml)!;
        Assert.AreEqual(3, literals.Count);
        Assert.AreEqual((7, "si<x\n    ", "http://x/d&"), (literals[0].Line, literals[0].Value, literals[0].Datatype));
        Assert.AreEqual((9, "se<ven", "d"), (literals[1].Line, literals[1].Value, literals[1].Datatype));
        Assert.AreEqual((10, "", "d"), (literals[2].Line, literals[2].Value, literals[2].Datatype));
    }

    [TestMethod]
    public void RdfXmlScanGivesUpOnWhatItCannotRead()
    {
        Assert.IsNull(RdfXmlScan.Scan("<a><b>text</a>"));
        Assert.IsNull(RdfXmlScan.Scan("<a b=\"unterminated>"));
        Assert.IsNull(RdfXmlScan.Scan("<!-- unterminated"));
    }

    [TestMethod]
    public void RdfXmlLinesAreWhereTheElementIsClosed()
    {
        var xml = "<?xml version=\"1.0\"?>\n"
            + "<!-- P1X in a comment -->\n"
            + "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\" xmlns:p=\"http://x/\">\n"
            + "  <rdf:Description rdf:about=\"http://x/s\" p:a=\"P2X\">\n"
            + "    <p:b rdf:datatype=\"" + Xsd + "dayTimeDuration\">P1X\n"
            + "</p:b>\n"
            + "    <p:c rdf:datatype=\"" + Xsd + "dayTimeDuration\"\n"
            + "      >P2X</p:c>\n"
            + "  </rdf:Description>\n"
            + "</rdf:RDF>\n";
        var doc = PassDocument.Parse(xml, new ParseOptions { Format = RdfFormat.RdfXml });
        var lines = doc.LoadIssues.ToDictionary(i => i.Original, i => i.Line);
        Assert.AreEqual(6, lines["P1X\n"]);
        Assert.AreEqual(8, lines["P2X"]);
    }

    [TestMethod]
    public void UnreadableScanFallsBackToTheTextSearch()
    {
        // a raw line break in an IRI: the scan gives up, the parser still reads it, the value is searched in the text
        var ttl = "<http://x/s> <http://x/p> <http://x/o> .\n<http://x/s> <http://x/d> \"P1X\"^^<" + Xsd + "dayTimeDuration> .\n";
        var lines = LiteralLines.Find(RdfFormat.Turtle, "<a\nb>" + ttl, PassDocument.Parse(ttl, new ParseOptions { Format = RdfFormat.Turtle }).RawGraph.Triples);
        Assert.AreEqual(0, lines.Count);
        var doc = PassDocument.Parse(ttl, new ParseOptions { Format = RdfFormat.Turtle });
        Assert.AreEqual(2, doc.LoadIssues.Single().Line);
    }
}

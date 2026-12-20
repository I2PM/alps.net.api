// rdf:parseType="Literal" in RDF/XML: the values (rdf:XMLLiteral) are the reference's. The expected values are what
// Jena 6.3 (alps.java.api 1.1.1) reads from the same text.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class XmlLiteralTests
{
    private const string Document =
        "<?xml version=\"1.0\"?>\n"
        + "<!DOCTYPE rdf:RDF [ <!ENTITY e \"ent&amp;ity\"> ]>\n"
        + "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\" xmlns:x=\"http://x/#\" xmlns:y=\"http://y/#\" xmlns:a=\"http://z/#\" xmlns:z=\"http://a/#\" xmlns=\"http://d/#\">\n"
        + " <rdf:Description rdf:about=\"http://s\">\n"
        + "  <x:p01 rdf:parseType=\"Literal\">\n"
        + "\t\t\t<responseObjects xmlns=\"\">\n"
        + "\t\t\t\t<a/>\n"
        + "\t\t\t</responseObjects>\n"
        + "\t\t</x:p01>\n"
        + "  <x:p02 rdf:parseType=\"Literal\"><b z=\"1\" a=\"2\" y:c=\"3\" x:d=\"4\">t &amp; &lt; &gt; \" ' &#13; &#9; &e; <![CDATA[<cd>&]]></b></x:p02>\n"
        + "  <x:p03 rdf:parseType=\"Literal\"><!-- comment --><?pi data?>text<y:q/></x:p03>\n"
        + "  <x:p04 rdf:parseType=\"Literal\"><c attr=\"a&quot;b&lt;c&#9;d&#10;e&gt;\"/></x:p04>\n"
        + "  <x:p05 rdf:parseType=\"Literal\">plain only</x:p05>\n"
        + "  <x:p06 rdf:parseType=\"Literal\"><d xmlns:u=\"http://u/#\" xmlns:v=\"http://v/#\" u:a=\"1\"><v:e/></d></x:p06>\n"
        + "  <x:p07 rdf:parseType=\"Literal\"></x:p07>\n"
        + "  <x:p08 rdf:parseType=\"Literal\"><e xml:lang=\"en\">x</e></x:p08>\n"
        + "  <x:p09 rdf:parseType=\"Literal\"/>\n"
        + "  <x:q01 rdf:parseType=\"Literal\"><b z:k=\"1\" a:k=\"2\" m=\"3\" a:b=\"4\"/></x:q01>\n"
        + "  <x:q02 rdf:parseType=\"Literal\"><p><c xmlns=\"\"><d/></c><e/></p></x:q02>\n"
        + "  <x:q03 rdf:parseType=\"Literal\"><p xmlns:y=\"http://y/#\" y:z=\"1\" xml:space=\"preserve\" a:w=\"1\"><y:c xml:lang=\"en\"/></p></x:q03>\n"
        + "  <x:q04 rdf:parseType=\"Literal\"><?pi?><?pj   data  x ?><f>&#x1F600;\u00E9&#xA0;&#x85;&#x7F;]]&gt;</f></x:q04>\n"
        + "  <x:q05 rdf:parseType=\"Literal\"><a:g><a:h a:i=\"1\"/><z:j/></a:g></x:q05>\n"
        + "  <x:q06 rdf:parseType=\"Literal\"><g xmlns=\"http://d/#\"><h xmlns=\"http://e/#\"/></g></x:q06>\n"
        + "  <x:q07 rdf:parseType=\"Literal\">  <h xmlns=\"\" a=\"x\ty\n"
        + "z\"/>   </x:q07>\n"
        + "  <x:q08 rdf:parseType=\"Literal\"><x:own/></x:q08>\n"
        + "  <x:s01 rdf:parseType=\"Literal\"><f a=\"&#13;&amp;'&#x85;\u00E9&gt;\" b='\"'/><!--  c &amp; < --></x:s01>\n"
        + "  <x:s02 rdf:parseType=\"Literal\"><x:f x:a=\"1\" xmlns:x=\"http://other/#\"/></x:s02>\n"
        + "  <x:s03 rdf:parseType=\"Literal\"><e xmlns:k=\"http://k/#\"><k:f xmlns:k=\"http://k2/#\"><k:g/></k:f></e></x:s03>\n"
        + "  <x:u01 rdf:parseType=\"Literal\"><p xmlns=\"http://d/#\"><c xmlns=\"\"><d xmlns=\"http://d/#\"/></c></p></x:u01>\n"
        + "  <x:u02 rdf:parseType=\"Literal\"><x:p x:a=\"1\" a=\"&lt;&#9;\"/></x:u02>\n"
        + "  <x:u03 rdf:parseType=\"Literal\"><a xmlns=\"http://a&amp;&quot;b/#\"/></x:u03>\n"
        + "  <x:u04 rdf:parseType=\"Literal\"><n><x:m rdf:parseType=\"Literal\"><o/></x:m></n></x:u04>\n"
        + "  <x:u05 rdf:datatype=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#XMLLiteral\">&lt;not parsed/&gt;</x:u05>\n"
        + " </rdf:Description>\n"
        + "</rdf:RDF>\n";

    private static readonly Dictionary<string, string> Jena = new()
    {
        ["p01"] = "\u000A\u0009\u0009\u0009<responseObjects>\u000A\u0009\u0009\u0009\u0009<a></a>\u000A\u0009\u0009\u0009</responseObjects>\u000A\u0009\u0009",
        ["p02"] = "<b xmlns=\"http://d/#\" xmlns:x=\"http://x/#\" xmlns:y=\"http://y/#\" a=\"2\" x:d=\"4\" y:c=\"3\" z=\"1\">t &amp; &lt; &gt; \" ' \u000D \u0009 ent&amp;ity &lt;cd&gt;&amp;</b>",
        ["p03"] = "<!-- comment --><?pi data?>text<y:q xmlns:y=\"http://y/#\"></y:q>",
        ["p04"] = "<c xmlns=\"http://d/#\" attr=\"a&quot;b&lt;c\u0009d\u000Ae>\"></c>",
        ["p05"] = "plain only",
        ["p06"] = "<d xmlns=\"http://d/#\" xmlns:u=\"http://u/#\" u:a=\"1\"><v:e xmlns:v=\"http://v/#\"></v:e></d>",
        ["p07"] = "",
        ["p08"] = "<e xmlns=\"http://d/#\" xmlns:xml=\"http://www.w3.org/XML/1998/namespace\" xml:lang=\"en\">x</e>",
        ["p09"] = "",
        ["q01"] = "<b xmlns=\"http://d/#\" xmlns:a=\"http://z/#\" xmlns:z=\"http://a/#\" a:b=\"4\" a:k=\"2\" m=\"3\" z:k=\"1\"></b>",
        ["q02"] = "<p xmlns=\"http://d/#\"><c><d></d></c><e></e></p>",
        ["q03"] = "<p xmlns=\"http://d/#\" xmlns:a=\"http://z/#\" xmlns:xml=\"http://www.w3.org/XML/1998/namespace\" xmlns:y=\"http://y/#\" a:w=\"1\" xml:space=\"preserve\" y:z=\"1\"><y:c xml:lang=\"en\"></y:c></p>",
        ["q04"] = "<?pi ?><?pj data  x ?><f xmlns=\"http://d/#\">\uD83D\uDE00\u00E9\u00A0\u0085\u007F]]&gt;</f>",
        ["q05"] = "<a:g xmlns:a=\"http://z/#\"><a:h a:i=\"1\"></a:h><z:j xmlns:z=\"http://a/#\"></z:j></a:g>",
        ["q06"] = "<g xmlns=\"http://d/#\"><h xmlns=\"http://e/#\"></h></g>",
        ["q07"] = "  <h a=\"x y z\"></h>   ",
        ["q08"] = "<x:own xmlns:x=\"http://x/#\"></x:own>",
        ["s01"] = "<f xmlns=\"http://d/#\" a=\"\u000D&amp;'\u0085\u00E9>\" b=\"&quot;\"></f><!--  c &amp; < -->",
        ["s02"] = "<x:f xmlns:x=\"http://other/#\" x:a=\"1\"></x:f>",
        ["s03"] = "<e xmlns=\"http://d/#\"><k:f xmlns:k=\"http://k2/#\"><k:g></k:g></k:f></e>",
        ["u01"] = "<p xmlns=\"http://d/#\"><c><d xmlns=\"http://d/#\"></d></c></p>",
        ["u02"] = "<x:p xmlns:x=\"http://x/#\" a=\"&lt;\u0009\" x:a=\"1\"></x:p>",
        ["u03"] = "<a xmlns=\"http://a&\"b/#\"></a>",
        ["u04"] = "<n xmlns=\"http://d/#\"><x:m xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\" xmlns:x=\"http://x/#\" rdf:parseType=\"Literal\"><o></o></x:m></n>",
        ["u05"] = "<not parsed/>",
    };

    [TestMethod]
    public void ValuesAreJenas()
    {
        var doc = PassDocument.Parse(Document, new ParseOptions { Format = RdfFormat.RdfXml, BaseIri = "http://s" });
        var values = doc.RawGraph.Triples.Where(t => t.Object.IsLiteral)
            .ToDictionary(t => t.Predicate.Value.Substring("http://x/#".Length), t => t.Object);
        CollectionAssert.AreEquivalent(Jena.Keys.ToList(), values.Keys.ToList());
        foreach (var e in Jena)
        {
            Assert.AreEqual(e.Value, values[e.Key].Value, e.Key);
            Assert.AreEqual("http://www.w3.org/1999/02/22-rdf-syntax-ns#XMLLiteral", values[e.Key].Datatype, e.Key);
        }
    }

    [TestMethod]
    public void LineNumbersAfterLiteralsStay()
    {
        // an invalid literal after an XML literal of several lines is reported on its own line
        var doc = PassDocument.Parse("<?xml version=\"1.0\"?>\n"
            + "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\" xmlns:x=\"http://x/#\">\n"
            + " <rdf:Description rdf:about=\"http://s\">\n"
            + "  <x:a rdf:parseType=\"Literal\">\n<b/>\n<c/>\n</x:a>\n"
            + "  <x:n rdf:datatype=\"http://www.w3.org/2001/XMLSchema#integer\">one</x:n>\n"
            + " </rdf:Description>\n</rdf:RDF>\n", new ParseOptions { Format = RdfFormat.RdfXml });
        Assert.AreEqual(1, doc.LoadIssues.Count);
        Assert.AreEqual(8, doc.LoadIssues[0].Line);
    }
}

// Files made to do harm are refused quickly and clearly (a port of alps.java.api's HostileFilesTest); the conformance
// suite's models/hostile has more of them.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Alps.Api.Internal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class HostileFilesTests
{
    private const string Root = "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\""
        + " xmlns:rdfs=\"http://www.w3.org/2000/01/rdf-schema#\" xml:base=\"http://x/m\">";

    private readonly Stopwatch watch = Stopwatch.StartNew();

    [TestCleanup]
    public void NothingTakesLong() => Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());

    private static PassDocument Load(string text, RdfFormat format, bool remoteContexts = false) => PassDocument.Parse(text,
        new ParseOptions { Format = format, BaseIri = "http://x/m", AllowRemoteContexts = remoteContexts });

    private static void Refused(string reason, string text, RdfFormat format)
    {
        var e = Assert.ThrowsException<UnreadableDocumentException>(() => Load(text, format));
        StringAssert.StartsWith(e.Message, $"Not a readable {format.ToConstantName()} document: ");
        StringAssert.Contains(e.Message, reason);
    }

    private static string Repeat(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    private static string Label(string dtd, string label) =>
        dtd + Root + "<rdf:Description rdf:about=\"#A\"><rdfs:label>" + label + "</rdfs:label></rdf:Description></rdf:RDF>";

    [TestMethod]
    public void EntitiesCannotMakeADocumentHuge()
    {
        var dtd = "<!DOCTYPE rdf:RDF [<!ENTITY a0 \"lol\">"
            + string.Concat(Enumerable.Range(1, 15).Select(i => $"<!ENTITY a{i} \"{Repeat($"&a{i - 1};", 10)}\">")) + "]>";
        Refused("too large", Label(dtd, "&a15;"), RdfFormat.RdfXml);
        Refused("contains itself", Label("<!DOCTYPE rdf:RDF [<!ENTITY a \"&a;\">]>", "&a;"), RdfFormat.RdfXml);
        Refused("not defined", Label("<!DOCTYPE rdf:RDF [<!ENTITY a SYSTEM \"http://x/a\">]>", "&a;"), RdfFormat.RdfXml);
    }

    [TestMethod]
    public void EntitiesThatDoubleWithoutTextAreHarmless()
    {
        var dtd = "<!DOCTYPE rdf:RDF [<!ENTITY a0 \"\">"
            + string.Concat(Enumerable.Range(1, 15).Select(i => $"<!ENTITY a{i} \"{Repeat($"&a{i - 1};", 100)}\">")) + "]>";
        Load(Label(dtd, "x&a15;"), RdfFormat.RdfXml);
    }

    [TestMethod]
    public void BrokenEntityDefinitionsDoNotSlowDownLoading()
    {
        Refused("", "<!DOCTYPE rdf:RDF [" + Repeat("<!ENTITY a \"x\" ", 100_000) + "]>" + Root + "</rdf:RDF>", RdfFormat.RdfXml);
        Refused("does not end", "<!DOCTYPE rdf:RDF [" + Repeat("<!ENTITY a \"x\">", 1000) + Root + "</rdf:RDF>", RdfFormat.RdfXml);
        Refused("", Root + "<rdf:Description rdf:about=\"" + new string('&', 1_000_000) + "\"/></rdf:RDF>", RdfFormat.RdfXml);
    }

    [TestMethod]
    public void DeepNestingIsRefused()
    {
        const int n = 100_000;
        Refused("levels deep", Root + Repeat("<rdf:Description><rdfs:seeAlso>", n), RdfFormat.RdfXml);
        Refused("levels deep", "<http://x/a> <http://x/p> " + new string('(', n), RdfFormat.Turtle);
        Refused("levels deep", new string('[', n), RdfFormat.JsonLd);
    }

    [TestMethod]
    public void DeeplyNestedBlankNodesHaveACanonicalForm()
    {
        var hash = Chain(30_000).ContentHash();
        Assert.AreEqual(64, hash.Length);
        // this library writes blank nodes side by side, so they can be nested as deep as they want
        var doc = Chain(1000);
        foreach (var format in new[] { RdfFormat.Turtle, RdfFormat.NTriples, RdfFormat.RdfXml, RdfFormat.JsonLd })
        {
            Assert.AreEqual(doc.ContentHash(), Load(doc.Serialize(format), format).ContentHash());
        }

        static PassDocument Chain(int n)
        {
            var chain = new StringBuilder("<http://x/a> <http://x/p> _:b0 .\n");
            for (var i = 0; i < n; i++) chain.Append($"_:b{i} <http://x/p> _:b{i + 1} .\n");
            return Load(chain.ToString(), RdfFormat.NTriples);
        }
    }

    [TestMethod]
    public void NestingWithinTheLimitsFitsASmallStack()
    {
        // 256 kB, as threads of IIS have; a stack overflow would end the test run
        const string p = "\"http://x/p\":";
        var texts = new[]
        {
            (RdfFormat.Turtle, "<http://x/a> <http://x/p> " + Repeat("[ <http://x/p> ", 100) + "1" + Repeat(" ]", 100) + " ."),
            (RdfFormat.Turtle, "<http://x/a> <http://x/p> " + Repeat("( ", 100) + Repeat(" )", 100) + " ."),
            (RdfFormat.JsonLd, Repeat("{" + p, 60) + "1" + Repeat("}", 60)),
            (RdfFormat.JsonLd, "{" + p + Repeat("[", 59) + "1" + Repeat("]", 59) + "}"),
            (RdfFormat.RdfXml, Root + Repeat("<rdf:Description><rdfs:seeAlso>", 49) + "<rdf:Description/>" + Repeat("</rdfs:seeAlso></rdf:Description>", 49) + "</rdf:RDF>"),
            (RdfFormat.RdfXml, Label("", "").Replace("<rdfs:label>", "<rdfs:label rdf:parseType=\"Literal\">" + Repeat("<b>", 97) + Repeat("</b>", 97))),
        };
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var (format, text) in texts) Load(text, format).ContentHash();
            }
            catch (Exception e)
            {
                failure = e;
            }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.IsNull(failure, failure?.ToString());
    }

    [TestMethod]
    public void DocumentsCanBeReadOnSeveralThreads()
    {
        Parallel.For(0, 200, i =>
        {
            var doc = Load($"<http://x/s{i}> a <http://www.i2pm.net/standard-pass-ont#DoState>; <http://www.i2pm.net/standard-pass-ont#belongsTo> <http://x/b> .",
                RdfFormat.Turtle);
            Assert.AreEqual(1, doc.Elements<State>().Count);
            doc.Validate();
        });
    }

    [TestMethod]
    public void LongTextsLoadInLinearTime()
    {
        var text = new string('b', 3_000_000);
        Assert.AreEqual(3_000_000, Load(Label("", text), RdfFormat.RdfXml).RawGraph.Triples.Single().Object.Value.Length);
        Load($"<http://x/a> <http://x/p> \"{text}\" .", RdfFormat.Turtle);
        Load($"{{\"@id\":\"http://x/a\",\"http://x/p\":\"{text}\"}}", RdfFormat.JsonLd);
        // comments before the root element, and many bases for many relative IRIs
        Load(Repeat("<!-- -->", 100_000) + Label("", "x"), RdfFormat.RdfXml);
        Load(string.Concat(Enumerable.Range(0, 5000).Select(i => $"@base <http://x/{i}/> . <#a> <#b> <#c{i}> .\n")), RdfFormat.Turtle);
    }

    [TestMethod]
    public void IrisAreResolvedAgainstTheBaseInForce()
    {
        var turtle = Load("@base <http://X/a/> . <#Ü> <#p> \"@base <http://y/> .\" . # @base <http://z/> .\n"
            + "<#Ä> <#p> <//X/ö> . BASE <b/> <#Ü> <#p> 1 .", RdfFormat.Turtle);
        CollectionAssert.AreEquivalent(new[] { "http://X/a/#Ü", "http://X/a/#Ä", "http://X/a/b/#Ü" },
            turtle.RawGraph.Triples.Select(t => t.Subject.Value).ToList());
        var xml = Load(Root.Replace("http://x/m", "http://X/a/") + "<rdf:Description rdf:about=\"#Ü\"><rdfs:seeAlso>"
            + "<rdf:Description xml:base=\"http://Y/b\" rdf:about=\"#Ü\"><rdfs:label>x</rdfs:label></rdf:Description></rdfs:seeAlso>"
            + "<rdfs:seeAlso rdf:resource=\"#Ä\"/></rdf:Description></rdf:RDF>", RdfFormat.RdfXml);
        CollectionAssert.AreEquivalent(new[] { "http://X/a/#Ü", "http://X/a/#Ü", "http://Y/b#Ü" },
            xml.RawGraph.Triples.Select(t => t.Subject.Value).ToList());
        Assert.IsTrue(xml.RawGraph.Triples.Any(t => t.Object.Value == "http://X/a/#Ä"));
    }

    [TestMethod]
    public void DotSegmentsAreRemovedAsRfc3986Says()
    {
        foreach (var (reference, resolved) in new[]
                 {
                     ("g", "http://a/b/c/g"), ("./g", "http://a/b/c/g"), ("g/", "http://a/b/c/g/"), (".", "http://a/b/c/"), ("./", "http://a/b/c/"),
                     ("..", "http://a/b/"), ("../", "http://a/b/"), ("../g", "http://a/b/g"), ("../..", "http://a/"), ("../../g", "http://a/g"),
                     ("../../../g", "http://a/g"), ("/./g", "http://a/g"), ("/../g", "http://a/g"), ("g.", "http://a/b/c/g."), (".g", "http://a/b/c/.g"),
                     ("..g", "http://a/b/c/..g"), ("./../g", "http://a/b/g"), ("./g/.", "http://a/b/c/g/"), ("g/./h", "http://a/b/c/g/h"),
                     ("g/../h", "http://a/b/c/h"), ("g;x=1/../y", "http://a/b/c/y"), ("g?y/./x", "http://a/b/c/g?y/./x"),
                 })
        {
            Assert.AreEqual(resolved, RawIris.Resolve("http://a/b/c/d;p?q", reference), reference);
        }
        Assert.AreEqual("http://a/b/c/x", RawIris.Resolve("http://a/b/c/d", Repeat("a/", 500_000) + Repeat("../", 500_000) + "x"));
    }

    [TestMethod]
    public void ExternalContextsAreOnlyLoadedWhenAllowed()
    {
        using var server = new ContextServer();
        var json = $"{{\"@context\":\"{server.Address}\",\"@id\":\"http://x/a\",\"p\":\"v\"}}";
        Refused($"external context <{server.Address}>", json, RdfFormat.JsonLd);
        Refused("external context", $"{{\"@context\":{{\"@import\":\"{server.Address}\"}},\"@id\":\"http://x/a\",\"p\":\"v\"}}", RdfFormat.JsonLd);
        Assert.AreEqual(0, server.Requests);
        var doc = Load(json, RdfFormat.JsonLd, true);
        Assert.AreEqual(1, server.Requests);
        StringAssert.Contains(doc.Serialize(RdfFormat.NTriples), "<http://x/p> \"v\"");

        // the same for a document on a server
        server.Model = json;
        var remote = ModelLocation.Of(server.Address + "/model");
        var e = Assert.ThrowsException<UnreadableDocumentException>(() => PassDocument.Open(remote));
        StringAssert.Contains(e.Message, "external context");
        Assert.AreEqual(1, server.Requests);
        var opened = PassDocument.Open(remote, new LoadOptions { AllowRemoteContexts = true });
        Assert.AreEqual(doc.ContentHash(), opened.ContentHash());

        // the choice also holds when the stored state is read again for a merge
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, json);
            var location = ModelLocation.File(file, RdfFormat.JsonLd);
            Assert.ThrowsException<UnreadableDocumentException>(() => PassDocument.Open(location));
            Assert.IsTrue(PassDocument.Open(location, new LoadOptions { AllowRemoteContexts = true }).MergeWithStored().IsClean);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [TestMethod]
    public void IncompleteDocumentsAreRefused()
    {
        var whole = Label("", "one");
        foreach (var cut in new[] { whole.Replace("</rdf:RDF>", ""), whole.Substring(0, whole.Length - 5), whole + "<rdf:RDF/>", whole + "x", Label("", "one & two") })
        {
            Refused("", cut, RdfFormat.RdfXml);
        }
        Refused("", "{\"@id\":\"http://x/a\",\"http://x/p\":\"v\"", RdfFormat.JsonLd);
        Refused("", "<http://x/a> <http://x/p> \"one\" .\n<http://x/b> <http://x/p>", RdfFormat.Turtle);
    }

    [TestMethod]
    public void ValuesMayConsistOfSeveralParts()
    {
        foreach (var (written, value) in new[]
                 {
                     ("1<![CDATA[x & <y>]]>2<!-- c -->3", "1x & <y>23"), ("<![CDATA[ ]]>", " "), ("a <?p x\n?> b", "a  b"),
                     ("<![CDATA[]]>", ""), ("<!-- c --> <![CDATA[a\n\n b]]]]><![CDATA[>]]>", " a\n\n b]]>"), ("a\n<!--\n\n-->", "a\n"),
                 })
        {
            Assert.AreEqual(value, Load(Label("", written), RdfFormat.RdfXml).RawGraph.Triples.Single().Object.Value, written);
        }
        // the line numbers of errors stay
        Refused("Line 6 ", Label("", "a<!--\n\n-->b\n").Replace("</rdf:RDF>", "\n\n<rdf:li/></rdf:RDF>"), RdfFormat.RdfXml);
    }

    /// <summary>Answers requests for /c with a context that defines the term p, and for /c/model with <see cref="Model"/>.</summary>
    private sealed class ContextServer : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback, 0);
        private int requests;

        public ContextServer()
        {
            listener.Start();
            Address = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/c";
            new Thread(Answer) { IsBackground = true }.Start();
        }

        public string Address { get; }

        /// <summary>The number of requests for the context.</summary>
        public int Requests => requests;

        public string Model { get; set; } = "";

        public void Dispose() => listener.Stop();

        private void Answer()
        {
            try
            {
                while (true)
                {
                    using var client = listener.AcceptTcpClient();
                    using var stream = client.GetStream();
                    var reader = new StreamReader(stream);
                    var isModel = reader.ReadLine()!.Contains("/model");
                    while (!string.IsNullOrEmpty(reader.ReadLine()))
                    {
                    }
                    if (!isModel) Interlocked.Increment(ref requests);
                    var body = isModel ? Model : "{\"@context\":{\"p\":\"http://x/p\"}}";
                    var answer = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: application/ld+json\r\nConnection: close\r\n"
                        + $"Content-Length: {body.Length}\r\n\r\n{body}");
                    stream.Write(answer, 0, answer.Length);
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // stopped
            }
        }
    }
}

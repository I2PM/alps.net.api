// Models on a server, against an imitation of a triple store; a port of alps.java.api's HttpLocationTest, with tests for
// what is special in .NET.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Alps.Api.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class HttpLocationTests
{
    private const string GraphIri = "http://example.org/m?a=b&c#x y";
    private const string Duration = Alps.hasSimpleSimDurationMeanValue;
    private const string DurationType = "http://www.w3.org/2001/XMLSchema#dayTimeDuration";

    private ModelServer server = null!;

    [TestInitialize]
    public void Start() => server = new ModelServer();

    [TestCleanup]
    public void Stop() => server.Dispose();

    private HttpLocation Graph() => HttpLocation.Graph(server.Base + "/ds/data", GraphIri);

    private string Moved() => server.Base + "/moved" + Graph().Name.Substring(server.Base.Length);

    private string Key => server.Models.Keys.Single();

    private PassDocument Stored()
    {
        var doc = PassDocument.Create("http://example.org/m");
        doc.CreateProcessModel("M").CreateLayer("L").CreateSubject("Customer").SetLabel("Customer", "en");
        doc.SaveAs(Graph());
        server.ClearRequests();
        return doc;
    }

    private static Subject Customer(PassDocument doc) =>
        doc.ElementById<Subject>("Customer") ?? throw new InvalidOperationException("no Customer");

    private static string Conflicts(MergeResult r) => string.Join("\n", r.Conflicts.Select(c => c.Text));

    [TestMethod]
    public void OpensEditsAndSavesBack()
    {
        var first = Stored();
        var address = Graph().Name;
        Assert.AreEqual(server.Base + "/ds/data?graph=http%3A%2F%2Fexample.org%2Fm%3Fa%3Db%26c%23x%20y", address);
        var doc = PassDocument.Open(address); // the address alone, as in a configuration file
        Assert.AreEqual(first.ContentHash(), doc.ContentHash());
        doc.Save();
        Assert.AreEqual(1, server.Requests.Count, "nothing to save: no request but the one of Open");
        Customer(doc).SetLabel("Client", "en");
        doc.Save();
        Customer(doc).SetLabel("Kunde", "de");
        doc.Save();
        Assert.AreEqual("Client", Customer(PassDocument.Open(address)).Labels["en"]);
        Assert.AreEqual("Kunde", Customer(PassDocument.Open(address)).Labels["de"]);
        foreach (var headers in server.Headers)
        {
            Assert.AreEqual("identity", headers["Accept-Encoding"], "a compressed answer can have another ETag");
            Assert.IsFalse(headers.ContainsKey("Expect"));
            Assert.IsFalse(headers.ContainsKey("Cookie"));
        }
    }

    [TestMethod]
    public void NeverOverwritesTheChangesOfOthers()
    {
        foreach (var withETags in new[] { false, true })
        {
            server.ETags = withETags;
            Stored();
            var mine = PassDocument.Open(Graph());
            var other = PassDocument.Open(Graph());
            Customer(other).SetLabel("Kunde", "de");
            other.Save();
            Assert.AreEqual(withETags, server.Headers.Any(h => h.ContainsKey("If-Match")));
            Customer(mine).SetLabel("Client", "en");
            server.ClearRequests();
            Assert.ThrowsException<ConcurrentChangeException>(() => mine.Save());
            Assert.IsFalse(server.Requests.Any(r => r.StartsWith("PUT", StringComparison.Ordinal)));
            var r = mine.MergeWithStored();
            Assert.IsTrue(r.IsClean, Conflicts(r));
            r.Merged.Save();
            var labels = Customer(PassDocument.Open(Graph())).Labels;
            Assert.AreEqual(2, labels.Count);
            Assert.AreEqual("Client", labels["en"]);
            Assert.AreEqual("Kunde", labels["de"]);
        }
    }

    [TestMethod]
    public void AnETagClosesTheGapBetweenCheckAndWrite()
    {
        server.ETags = true;
        Stored();
        var mine = PassDocument.Open(Graph());
        Customer(mine).SetLabel("Client", "en");
        var version = 0;
        server.BeforePut = () => server.Comment(Key, "" + ++version); // after the check, right before the write
        Assert.ThrowsException<ConcurrentChangeException>(() => mine.Save());
        StringAssert.Contains(string.Join("\n", server.Models[Key]), "#comment", "the other change is still there");
        server.BeforePut = () => { };
        mine.MergeWithStored().Merged.Save();
        Assert.AreEqual("Client", Customer(PassDocument.Open(Graph())).Label);
    }

    [TestMethod]
    public void ValuesRewrittenByTheServerAreNotAChange()
    {
        server.RewritesValues = true;
        Stored();
        var doc = PassDocument.Open(Graph());
        Customer(doc).SetValue(Duration, "PT0H30M", DurationType);
        doc.Save();
        Assert.AreEqual("PT0H30M", Customer(doc).Value(Duration), "the document itself stays as it is");
        Customer(doc).SetLabel("Client", "en");
        doc.Save();
        Assert.AreEqual("PT30M", Customer(PassDocument.Open(Graph())).Value(Duration));

        // But a change by someone else right after the write is one, and the next save notices it
        server.AfterPut = () => server.Comment(Key, "other");
        Customer(doc).SetLabel("Buyer", "en");
        doc.Save();
        server.AfterPut = () => { };
        Customer(doc).SetLabel("Kunde", "de");
        Assert.ThrowsException<ConcurrentChangeException>(() => doc.Save());
        doc.MergeWithStored().Merged.Save();
        StringAssert.Contains(string.Join("\n", server.Models[Key]), "#comment");
    }

    [TestMethod]
    public void AFailureWhileReadingBackIsNotAFailedSave()
    {
        Stored();
        var doc = PassDocument.Open(Graph());
        Customer(doc).SetLabel("Client", "en");
        server.AfterPut = () => server.Login = "changed";
        doc.Save();
        Assert.IsFalse(doc.HasUnsavedChanges);
        server.AfterPut = () => { };
        server.Login = null;
        Customer(doc).SetLabel("Kunde", "de");
        doc.Save();
    }

    [TestMethod]
    public void MissingAndDeletedModels()
    {
        Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(Graph()));
        Stored();
        var doc = PassDocument.Open(Graph());
        Customer(doc).SetLabel("Client", "en");
        server.Models.Clear();
        Assert.ThrowsException<ConcurrentChangeException>(() => doc.Save());
        Assert.ThrowsException<FileNotFoundException>(() => doc.MergeWithStored());
        doc.SaveAs(doc.Location!);
        Assert.AreEqual("Client", Customer(PassDocument.Open(Graph())).Label);
    }

    [TestMethod]
    public void LoginsAreSentAndProtected()
    {
        Stored();
        server.Login = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("m\u00FCller:geheim"));
        var refused = Assert.ThrowsException<IOException>(() => PassDocument.Open(Graph()));
        StringAssert.Contains(refused.Message, "login");
        StringAssert.Contains(refused.Message, "401");
        var known = Graph().WithCredentials(ModelCredentials.Basic("m\u00FCller", "geheim"));
        var doc = PassDocument.Open(known);
        Customer(doc).SetLabel("Client", "en");
        doc.Save();
        var wrong = Assert.ThrowsException<IOException>(
            () => PassDocument.Open(Graph().WithCredentials(ModelCredentials.Bearer("secret-token"))));
        Assert.IsFalse(wrong.ToString().Contains("secret-token"));
        Assert.IsFalse(known.ToString().Contains("geheim"));

        // Asked for once per reading or writing, on the caller's thread, so a token can be renewed
        var asked = 0;
        var thread = Environment.CurrentManagedThreadId;
        var renewed = PassDocument.Open(Graph().WithCredentials(ModelCredentials.From(() =>
        {
            Assert.AreEqual(thread, Environment.CurrentManagedThreadId);
            asked++;
            return server.Login;
        })));
        Customer(renewed).SetLabel("Kunde", "de");
        renewed.Save();
        Assert.AreEqual(2, asked);

        // Never over plain HTTP to another computer
        var elsewhere = HttpLocation.At("http://models.example.org/m.ttl").WithCredentials(ModelCredentials.Bearer("t"));
        var plain = Assert.ThrowsException<IOException>(() => PassDocument.Open(elsewhere));
        StringAssert.Contains(plain.Message, "plain HTTP");
        Assert.ThrowsException<ArgumentException>(() => ModelCredentials.Basic("a:b", "c"));
    }

    [TestMethod]
    public void SecretsAreInNoMessage()
    {
        foreach (var address in new[]
                 {
                     "https://user:geheim@example.org/m.ttl", "https://user:gehe im@example.org/m.ttl",
                     "https://user:gehe/im@example.org/m.ttl", "https://user:gehe#im@example.org/m.ttl",
                     "https://user:gehe?im@example.org/m.ttl", "https:/user:geheim@example.org/m.ttl",
                     "HTTPS:user:geheim@example.org/m.ttl",
                 })
        {
            foreach (var open in new Func<object>[]
                     {
                         () => HttpLocation.At(address), () => HttpLocation.Graph(address, "urn:x"), () => ModelLocation.Of(address),
                     })
            {
                Assert.IsFalse(Assert.ThrowsException<ArgumentException>(open).ToString().Contains("gehe"), address);
            }
        }

        Stored();
        foreach (var token in new[] { "secret\r\nX-Other: 1", "secret\n", "secret\u00E9", "secret\0" })
        {
            var e = Assert.ThrowsException<IOException>(
                () => PassDocument.Open(Graph().WithCredentials(ModelCredentials.Bearer(token))));
            Assert.IsFalse(e.ToString().Contains("secret"), e.ToString()); // with the nested exceptions
        }
        Assert.AreEqual(0, server.Requests.Count);

        // not even if the server repeats it
        var doc = PassDocument.Open(Graph().WithCredentials(ModelCredentials.Bearer("secret")));
        Customer(doc).SetLabel("Client", "en");
        server.PutStatus = 500;
        server.ErrorText = "bad token: secret";
        Assert.IsFalse(Assert.ThrowsException<IOException>(() => doc.Save()).ToString().Contains("secret"));
    }

    [TestMethod]
    public void RedirectsAreFollowedOnlyWithoutLogin()
    {
        Stored();
        Assert.AreEqual("Customer", Customer(PassDocument.Open(Moved())).Label);
        server.ClearRequests();
        var e = Assert.ThrowsException<IOException>(
            () => PassDocument.Open(HttpLocation.At(Moved()).WithCredentials(ModelCredentials.Bearer("t"))));
        StringAssert.Contains(e.Message, "another address");
        Assert.AreEqual(1, server.Requests.Count);
        // Writing is never redirected
        var doc = PassDocument.Open(Moved());
        Customer(doc).SetLabel("Client", "en");
        Assert.ThrowsException<IOException>(() => doc.Save());
        Assert.IsTrue(doc.HasUnsavedChanges);
        // Not forever
        server.ClearRequests();
        StringAssert.Contains(Assert.ThrowsException<IOException>(() => PassDocument.Open(server.Base + "/loop")).Message, "another address");
        Assert.AreEqual(6, server.Requests.Count);
    }

    [TestMethod]
    public void RedirectTargets()
    {
        const string from = "https://example.org/a%2Fb/c?d=/e";
        Assert.AreEqual("https://example.org/x%2Fy?z", HttpAddress.Redirected(from, "/x%2Fy?z#part"));
        Assert.AreEqual("https://other.org/x%2Fy", HttpAddress.Redirected(from, "//other.org/x%2Fy"));
        Assert.AreEqual("https://example.org/a/x", HttpAddress.Redirected("https://example.org/a/c", "x"));
        Assert.AreEqual("https://other.org/x", HttpAddress.Redirected("http://example.org/", "https://other.org/x"));
        Assert.IsNull(HttpAddress.Redirected(from, "http://example.org/x"), "from https to http");
        Assert.IsNull(HttpAddress.Redirected(from, "file:///etc/passwd"));
        Assert.IsNull(HttpAddress.Redirected(from, "https://user:pw@example.org/"));
    }

    [TestMethod]
    public void ServerErrorsAreExplained()
    {
        Stored();
        var doc = PassDocument.Open(Graph());
        Customer(doc).SetLabel("Client", "en");
        server.PutStatus = 500;
        var e = Assert.ThrowsException<IOException>(() => doc.Save());
        StringAssert.Contains(e.Message, "HTTP 500");
        Assert.IsTrue(e.Message.EndsWith("disk full", StringComparison.Ordinal), e.Message);
        Assert.IsTrue(doc.HasUnsavedChanges);
        server.PutStatus = 204;
        doc.Save();
        Assert.IsFalse(doc.HasUnsavedChanges);
        server.PlainFiles["/page"] = "<html><body>Welcome</body></html>";
        Assert.ThrowsException<UnreadableDocumentException>(() => PassDocument.Open(server.Base + "/page"));
        server.Stop();
        var off = Assert.ThrowsException<IOException>(() => PassDocument.Open(Graph()));
        Assert.IsTrue(off.Message.StartsWith("No answer from ", StringComparison.Ordinal), off.Message);
    }

    [TestMethod]
    public void ReadsModelFilesFromAnyServer()
    {
        // Servers of plain files send "text/plain": the name tells the format, as for a file
        var doc = Stored();
        foreach (var name in new[] { "/a/model.ttl", "/a/model.owl", "/a/model.nt", "/a/model.jsonld" })
        {
            server.PlainFiles[name + "?raw=1"] = doc.Serialize(RdfFormats.FromFileName(name)!.Value);
            Assert.AreEqual(doc.ContentHash(), PassDocument.Open(server.Base + name + "?raw=1").ContentHash(), name);
        }
        Assert.AreEqual(RdfFormat.RdfXml, HttpLocation.At("https://example.org/model.owl").Format);
        Assert.AreEqual(RdfFormat.CanonicalTurtle, HttpLocation.At("https://example.org/model.ttl").Format);
        Assert.AreEqual(RdfFormat.CanonicalTurtle, HttpLocation.Graph("https://example.org/data.owl", "http://x/y").Format);
        Assert.AreEqual(RdfFormat.NTriples, Graph().WithFormat(RdfFormat.NTriples).Format);
        Assert.AreEqual("https://example.org/sparql?ds=1&graph=http%3A%2F%2Fx%2Fy",
            HttpLocation.Graph("https://example.org/sparql?ds=1", "http://x/y").Name);
        foreach (var bad in new[]
                 {
                     "", "https://", "https:///m.ttl", "https://example.org/a b", "https://example.org/m#part", "ftp://example.org/m",
                     "https://example.org/%zz", "https://example.org:99999/", "https://999.1.1.1/", "https://example.org/m\n",
                 })
        {
            Assert.ThrowsException<ArgumentException>(() => HttpLocation.At(bad), bad);
        }
        foreach (var good in new[] { "https://example.org", "http://localhost:80/m", "http://[::1]:3030/ds", "https://a-b.example.org./\u00E4?x=a@b" })
        {
            Assert.AreEqual(good, HttpLocation.At(good).Name);
        }
    }

    // ---------------------------------------------------------------- special in .NET

    [TestMethod]
    public void AddressesAreSentAsGiven()
    {
        foreach (var target in new[]
                 {
                     "/a%2Fb%20c/x", "/a%2fb%5Cc", "/x%3Fy%23z", "/a//b", "/a'()!*b", "/x%25y%2525", "/%C3%A4?q=%C3%A4%2f",
                     "/ds?graph=http%3A%2F%2Fe.org%2Fm%3Fa%3Db%26c%23x%20y*%2A", "/ds?g=a/../b",
                 })
        {
            server.ClearRequests();
            Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(server.Base + target), target);
            Assert.AreEqual("GET " + target, server.Requests.Single());
        }
        foreach (var pair in new Dictionary<string, string> { [""] = "/", ["?x=1"] = "/?x=1", ["/\u00E4\U0001F600"] = "/%C3%A4%F0%9F%98%80" })
        {
            server.ClearRequests();
            Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(server.Base + pair.Key), pair.Key);
            Assert.AreEqual("GET " + pair.Value, server.Requests.Single());
        }
        server.ClearRequests();
        Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(server.Base + "/%41%7E%c3%A4"));
        Assert.AreEqual("/A~%C3%A4", Regex.Replace(server.Requests.Single().Substring(4), "%c3|%41|%7E",
            m => m.Value == "%c3" ? "%C3" : m.Value == "%41" ? "A" : "~"), "or written in an equivalent way");
        server.ClearRequests();
#if NETFRAMEWORK
        // Its Uri would ask for "/b" instead
        var e = Assert.ThrowsException<HttpAddress.CannotRequestException>(() => PassDocument.Open(server.Base + "/a/%2E%2E/b"));
        StringAssert.Contains(e.Message, "cannot ask for");
        Assert.AreEqual(0, server.Requests.Count);
#else
        Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(server.Base + "/a/%2E%2E/b"));
        Assert.AreEqual("GET /a/%2E%2E/b", server.Requests.Single());
#endif
    }

    /// <summary>A UI thread that is busy: whatever is posted to it never runs.</summary>
    private sealed class BusyThreadContext : SynchronizationContext
    {
        public int Posted;

        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref Posted);

        public override void Send(SendOrPostCallback d, object? state) => throw new NotSupportedException();
    }

    [TestMethod]
    public void DoesNotBlockAThreadWithASynchronizationContext()
    {
        var context = new BusyThreadContext();
        Exception? failure = null;
        var ui = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                Stored();
                PassDocument.Open(Moved());
                var doc = PassDocument.Open(Graph());
                Customer(doc).SetLabel("Client", "en");
                doc.Save();
            }
            catch (Exception e)
            {
                failure = e;
            }
        }) { IsBackground = true };
        ui.Start();
        Assert.IsTrue(ui.Join(TimeSpan.FromSeconds(30)), "deadlock");
        Assert.IsNull(failure, failure?.ToString());
        Assert.AreEqual(0, context.Posted);
    }

    [TestMethod]
    public void WaitsOnlyForALimitedTime()
    {
        var before = HttpModels.Timeout;
        HttpModels.Timeout = TimeSpan.FromSeconds(1);
        try
        {
            // more often than .NET Framework allows connections to one server: they must be given up, too
            for (var i = 0; i < 3; i++)
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var e = Assert.ThrowsException<IOException>(() => PassDocument.Open(server.Base + "/slow"));
                StringAssert.Contains(e.Message, "longer than 1 seconds");
                Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
            }
        }
        finally
        {
            HttpModels.Timeout = before;
        }
        Stored(); // the server can still be reached
    }

    [TestMethod]
    public void AClosedConnectionIsReplaced()
    {
        Stored();
        server.ClosesConnections = true;
        var doc = PassDocument.Open(Graph());
        for (var i = 0; i < 3; i++)
        {
            Thread.Sleep(200);
            Customer(doc).SetLabel("Client " + i, "en");
            doc.SaveAs(Graph()); // starts with the PUT, when the server has closed the last connection
        }
        Thread.Sleep(200); // a request in the very moment of closing may fail
        Assert.AreEqual("Client 2", Customer(PassDocument.Open(Graph())).Label);
    }

    [TestMethod]
    public void UsesTls12WhateverTheProcessAllows()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        using var certificate = new X509Certificate2(created.Export(X509ContentType.Pfx));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = Task.Run(() =>
        {
            using var client = listener.AcceptTcpClient();
            using var tls = new SslStream(client.GetStream());
            tls.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
            return tls.SslProtocol;
        });
#pragma warning disable SYSLIB0014, SYSLIB0039, CS0618 // what an old host of an add-in has
        var before = ServicePointManager.SecurityProtocol;
        try
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls;
            // the certificate is nobody's: the client agrees on a version, then refuses
            var e = Assert.ThrowsException<IOException>(() => PassDocument.Open("https://127.0.0.1:" + port + "/m.ttl"));
            StringAssert.StartsWith(e.Message, "No answer from ");
            Assert.AreEqual(SecurityProtocolType.Tls, ServicePointManager.SecurityProtocol, "unchanged");
        }
        finally
        {
            ServicePointManager.SecurityProtocol = before;
            listener.Stop();
        }
#pragma warning restore SYSLIB0014, SYSLIB0039, CS0618
        Assert.IsTrue(accepted.Wait(TimeSpan.FromSeconds(10)));
        Assert.AreEqual(SslProtocols.Tls12, accepted.Result);
    }

    private sealed class Log : ILoggerFactory, ILogger
    {
        public int Warnings;

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => this;

        public void Dispose()
        {
        }

        IDisposable? ILogger.BeginScope<TState>(TState state) => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Interlocked.Increment(ref Warnings);
        }
    }

    [TestMethod]
    public void LoadIssuesAreLoggedOnce()
    {
        var first = Stored();
        Customer(first).SetValue(Duration, "P1DT", DurationType);
        first.Save();
        var before = AlpsLogging.LoggerFactory;
        var log = new Log();
        AlpsLogging.LoggerFactory = log;
        try
        {
            var doc = PassDocument.Open(Graph());
            Assert.AreEqual(1, doc.LoadIssues.Count);
            Assert.AreEqual(1, log.Warnings);
            doc.MergeWithStored();
            Assert.AreEqual(2, log.Warnings, "only for the new, merged document");
            // Saving reads it twice. The server here stops before it reads the model: it uses this library, too.
            server.PutStatus = 200;
            Customer(doc).SetLabel("Client", "en");
            doc.Save();
            Assert.AreEqual(2, log.Warnings);
        }
        finally
        {
            AlpsLogging.LoggerFactory = before;
        }
    }
}

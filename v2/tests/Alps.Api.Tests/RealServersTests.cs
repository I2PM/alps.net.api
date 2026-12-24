// Real triple stores; a port of alps.java.api's RealServersTest. Set ALPS_SERVERS to their Graph Store Protocol
// addresses, separated by ';', each optionally followed by |user|password:
// http://localhost:7878/store;http://localhost:3032/ds/data|user|password. Every test writes a new graph urn:uuid:...;
// use test servers. The model comes from the conformance suite.

using System;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class RealServersTests
{
    private static string[] Servers()
    {
        var servers = (Environment.GetEnvironmentVariable("ALPS_SERVERS") ?? "").Split(';').Select(s => s.Trim())
            .Where(s => s.Length > 0).ToArray();
        if (servers.Length == 0) Assert.Inconclusive("ALPS_SERVERS is not set");
        return servers;
    }

    private static HttpLocation NewGraph(string server)
    {
        var parts = server.Split('|');
        var graph = HttpLocation.Graph(parts[0], "urn:uuid:" + Guid.NewGuid());
        return parts.Length == 3 ? graph.WithCredentials(ModelCredentials.Basic(parts[1], parts[2])) : graph;
    }

    [TestMethod]
    public void SavesMergesAndNoticesChanges()
    {
        foreach (var server in Servers())
        {
            var graph = NewGraph(server);
            Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(graph));
            var suite = Conformance.Suite ?? throw new InvalidOperationException("needs the conformance suite");
            var model = PassDocument.Load(Path.Combine(suite, "models", "basic", "order-process.ttl"));
            model.SaveAs(graph);
            var mine = PassDocument.Open(graph);
            Assert.AreEqual(model.Elements<PassElement>().Count, mine.Elements<PassElement>().Count);
            CollectionAssert.AreEqual(model.Validate().Issues.Select(i => i.ToString()).ToList(),
                mine.Validate().Issues.Select(i => i.ToString()).ToList());

            // Saving again and again, with values a store may rewrite
            var m = mine.ProcessModels[0];
            foreach (var value in new[] { "PT0H30M", "PT90M", "P1DT" })
            {
                m.SetValue(Alps.hasSimpleSimDurationMeanValue, value, "http://www.w3.org/2001/XMLSchema#dayTimeDuration");
                m.SetLabel("l\u00E4bel \u20AC\U0001F600 \"" + value + "\"\n", "de-at");
                mine.Save();
            }
            var other = PassDocument.Open(graph);
            Assert.AreEqual("l\u00E4bel \u20AC\U0001F600 \"P1DT\"\n", other.ProcessModels[0].Labels["de-AT"]);
            other.ProcessModels[0].SetLabel("Other", "fr");
            other.Save();
            m.SetLabel("Mine", "nl");
            Assert.ThrowsException<ConcurrentChangeException>(() => mine.Save());
            var r = mine.MergeWithStored();
            Assert.IsTrue(r.IsClean, string.Join("\n", r.Conflicts.Select(c => c.Text)));
            r.Merged.Save();
            var end = PassDocument.Open(graph).ProcessModels[0];
            Assert.AreEqual("Mine", end.Labels["nl"]);
            Assert.AreEqual("Other", end.Labels["fr"]);
        }
    }

    [TestMethod]
    public void WrongLoginsAreRefused()
    {
        foreach (var server in Servers().Where(s => s.Contains("|")))
        {
            var graph = HttpLocation.Graph(server.Split('|')[0], "urn:x-none");
            foreach (var location in new[] { graph, graph.WithCredentials(ModelCredentials.Basic("nobody", "wrong")) })
            {
                StringAssert.Contains(Assert.ThrowsException<IOException>(() => PassDocument.Open(location)).Message, "login");
            }
        }
    }
}

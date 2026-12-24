// Opening a model from a location and saving it back (alps.conformance design/remote-storage.md, section 4); a port of
// alps.java.api's ModelLocationTest.

using System;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class ModelLocationTests
{
    private string dir = "";
    private string file = "";

    [TestInitialize]
    public void Model()
    {
        dir = Path.Combine(Path.GetTempPath(), "alps-api-location-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        file = Path.Combine(dir, "model.ttl");
        var doc = PassDocument.Create("http://example.org/m");
        doc.CreateProcessModel("M").CreateLayer("L").CreateSubject("Customer").SetLabel("Customer", "en");
        doc.SaveAs(ModelLocation.File(file));
    }

    [TestCleanup]
    public void DeleteDirectory() => Directory.Delete(dir, true);

    private static Subject Customer(PassDocument doc) =>
        doc.ElementById<Subject>("Customer") ?? throw new InvalidOperationException("no Customer");

    private static string Conflicts(MergeResult r) => string.Join("\n", r.Conflicts.Select(c => c.Text));

    [TestMethod]
    public void OpensEditsAndSavesBack()
    {
        var doc = PassDocument.Open(file);
        Assert.AreEqual(file, doc.Location!.Name);
        Assert.IsFalse(doc.HasUnsavedChanges);
        Customer(doc).SetLabel("Client", "en");
        Assert.IsTrue(doc.HasUnsavedChanges);
        doc.Save();
        Assert.IsFalse(doc.HasUnsavedChanges);
        Customer(doc).SetLabel("Kunde", "de");
        doc.Save(); // a second save knows its own first one
        var again = PassDocument.Open(new Uri(file).AbsoluteUri);
        Assert.AreEqual("Client", Customer(again).Label);
        Assert.AreEqual("Kunde", Customer(again).Labels["de"]);
        Assert.IsTrue(File.ReadAllText(file).StartsWith("@prefix : <http://example.org/m#> .", StringComparison.Ordinal),
            ".ttl is canonical Turtle");
    }

    [TestMethod]
    public void SavingWithoutChangesLeavesTheFileAlone()
    {
        // Written by another tool: not the text this library would write
        var foreign = "# a comment\n" + File.ReadAllText(file);
        File.WriteAllText(file, foreign);
        var doc = PassDocument.Open(file);
        doc.Validate();
        doc.Save();
        Assert.AreEqual(foreign, File.ReadAllText(file));
        // Not even a change by someone else is a problem then
        File.WriteAllText(file, foreign + "# more\n");
        doc.Save();
        Assert.AreEqual(foreign + "# more\n", File.ReadAllText(file));
    }

    [TestMethod]
    public void ChangesInTheRawGraphAreSaved()
    {
        var doc = PassDocument.Open(file);
        // one statement replaced by another: the number of statements stays the same
        var old = doc.RawGraph.Triples.Single(t => t.Object.IsLiteral && t.Object.Language == "en");
        var count = doc.RawGraph.Count;
        doc.RawGraph.Remove(old);
        doc.RawGraph.Add(old.Subject, old.Predicate, RdfTerm.LangLiteral("Client", "en"));
        Assert.AreEqual(count, doc.RawGraph.Count);
        Assert.IsTrue(doc.HasUnsavedChanges);
        doc.Save();
        Assert.IsFalse(doc.HasUnsavedChanges);
        Assert.AreEqual("Client", Customer(PassDocument.Open(file)).Labels["en"]);
    }

    [TestMethod]
    public void NeverOverwritesTheChangesOfOthers()
    {
        var mine = PassDocument.Open(file);
        var other = PassDocument.Open(file);
        Customer(other).SetLabel("Kunde", "de");
        other.Save();
        var stored = File.ReadAllText(file);

        Customer(mine).SetLabel("Client", "en");
        Assert.ThrowsException<ConcurrentChangeException>(() => mine.Save());
        Assert.AreEqual(stored, File.ReadAllText(file), "nothing written");
        Assert.IsTrue(mine.HasUnsavedChanges);

        // Merge both, and save the result
        var r = mine.MergeWithStored();
        Assert.IsTrue(r.IsClean, Conflicts(r));
        Assert.AreEqual("Customer", Customer(PassDocument.Load(file)).Labels["en"], "merging does not save");
        Assert.IsTrue(r.Merged.HasUnsavedChanges);
        r.Merged.Save();
        var again = PassDocument.Open(file);
        Assert.AreEqual("Client", Customer(again).Labels["en"]);
        Assert.AreEqual("Kunde", Customer(again).Labels["de"]);
        Assert.ThrowsException<ConcurrentChangeException>(() => mine.Save(), "mine itself still has the old base");
    }

    [TestMethod]
    public void TheBaseOfAMergeIsTheLastSavedState()
    {
        var mine = PassDocument.Open(file);
        Customer(mine).SetLabel("Client", "en");
        mine.Save();
        var other = PassDocument.Open(file);
        Customer(other).SetLabel("Buyer", "en");
        other.Save();
        Customer(mine).SetLabel("Kunde", "de");
        var r = mine.MergeWithStored();
        Assert.IsTrue(r.IsClean, Conflicts(r));
        Assert.AreEqual("Buyer", Customer(r.Merged).Labels["en"], "mine changed the English label before its last save");
    }

    [TestMethod]
    public void CollidingChangesAreReported()
    {
        var mine = PassDocument.Open(file);
        var other = PassDocument.Open(file);
        Customer(other).SetLabel("Buyer", "en");
        other.Save();
        Customer(mine).SetLabel("Client", "en");
        var r = mine.MergeWithStored();
        Assert.AreEqual(1, r.Conflicts.Count, Conflicts(r));
        Assert.IsTrue(r.Conflicts[0].Text.EndsWith("| ours: \"Client\"@en | theirs: \"Buyer\"@en", StringComparison.Ordinal), Conflicts(r));
        // Or overwrite on purpose
        mine.SaveAs(mine.Location!);
        Assert.AreEqual("Client", Customer(PassDocument.Load(file)).Label);
    }

    [TestMethod]
    public void ADeletedModelIsAChangeToo()
    {
        var doc = PassDocument.Open(file);
        Customer(doc).SetLabel("Client", "en");
        File.Delete(file);
        Assert.ThrowsException<ConcurrentChangeException>(() => doc.Save());
        Assert.ThrowsException<FileNotFoundException>(() => doc.MergeWithStored());
        Assert.IsFalse(File.Exists(file));
        doc.SaveAs(doc.Location!);
        Assert.IsTrue(File.Exists(file));
        Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(Path.Combine(dir, "missing.ttl")));
        Assert.ThrowsException<FileNotFoundException>(() => PassDocument.Open(Path.Combine(dir, "missing", "model.ttl")));
    }

    [TestMethod]
    public void SaveAsMovesTheDocument()
    {
        var doc = PassDocument.Open(file);
        var owl = Path.Combine(dir, "model.owl");
        doc.SaveAs(ModelLocation.File(owl));
        Assert.AreEqual(owl, doc.Location!.Name);
        var before = File.ReadAllText(file);
        Customer(doc).SetLabel("Client", "en");
        doc.Save();
        Assert.AreEqual(before, File.ReadAllText(file));
        StringAssert.Contains(File.ReadAllText(owl), "Client");
        // A named format wins over the extension, also for files without one
        var plain = Path.Combine(dir, "model");
        doc.SaveAs(ModelLocation.File(plain, RdfFormat.NTriples));
        Assert.AreEqual(doc.ContentHash(), PassDocument.Open(ModelLocation.File(plain, RdfFormat.NTriples)).ContentHash());
        foreach (var format in new[] { RdfFormat.Turtle, RdfFormat.CanonicalTurtle, RdfFormat.NTriples, RdfFormat.JsonLd, RdfFormat.RdfXml })
        {
            foreach (var name in new[] { "odd.owl", "odd.ttl", "odd.nt", "odd" })
            {
                var odd = ModelLocation.File(Path.Combine(dir, name), format);
                doc.SaveAs(odd);
                Assert.AreEqual(doc.ContentHash(), PassDocument.Open(odd).ContentHash(), $"{name} as {format}: read as it was written");
            }
        }
        // RDF/XML and JSON-LD are told apart by content
        var json = Path.Combine(dir, "json.owl");
        doc.Save(json, RdfFormat.JsonLd);
        Assert.AreEqual(doc.ContentHash(), PassDocument.Open(ModelLocation.File(json, RdfFormat.RdfXml)).ContentHash());
        doc.SaveAs(ModelLocation.File(plain, RdfFormat.NTriples));
        Assert.ThrowsException<IOException>(() => doc.SaveAs(ModelLocation.File(Path.Combine(dir, "other"))));
        Assert.AreEqual(plain, doc.Location!.Name, "a failed SaveAs changes nothing");
    }

    [TestMethod]
    public void DocumentsWithoutLocation()
    {
        foreach (var doc in new[] { PassDocument.Create("http://example.org/m"), PassDocument.Load(file) })
        {
            Assert.IsNull(doc.Location);
            Assert.IsTrue(doc.HasUnsavedChanges);
            Assert.ThrowsException<InvalidOperationException>(() => doc.Save());
            Assert.ThrowsException<InvalidOperationException>(() => doc.MergeWithStored());
        }
        var opened = PassDocument.Open(file);
        Customer(opened).SetLabel("Client", "en");
        opened.Save(Path.Combine(dir, "copy.ttl"));
        Assert.IsTrue(opened.HasUnsavedChanges, "Save(path) writes a copy; the document stays where it was");
        Assert.AreEqual(file, opened.Location!.Name);
    }

    [TestMethod]
    public void LocationsFromText()
    {
        foreach (var url in new[] { "https://example.org/model", "http://example.org/model", "HTTPS://example.org/model" })
        {
            Assert.IsInstanceOfType(ModelLocation.Of(url), typeof(HttpLocation));
            Assert.AreEqual(url, ModelLocation.Of(url).Name);
        }
        foreach (var mistyped in new[] { "https:/example.org/model", "HTTP:example.org/model", "http:" })
        {
            Assert.ThrowsException<ArgumentException>(() => ModelLocation.Of(mistyped), "not a file name");
        }
        // file: URIs with escaped characters, in any case and in Java's form with one slash
        var special = Path.Combine(dir, "ä b#c%20.ttl");
        File.Copy(file, special);
        var uri = new Uri(dir).AbsoluteUri + "/%C3%A4%20b%23c%2520.ttl";
        foreach (var text in new[] { special, uri, "FILE" + uri.Substring(4), "file:/" + uri.Substring("file:///".Length) })
        {
            Assert.AreEqual(special, ModelLocation.Of(text).Name, text);
            Assert.AreEqual("Customer", Customer(PassDocument.Open(text)).Label, text);
        }
        Assert.ThrowsException<ArgumentException>(() => ModelLocation.Of(uri + "#part"));
        Assert.ThrowsException<ArgumentException>(() => ModelLocation.Of(uri + "?query"));
        Assert.ThrowsException<ArgumentException>(() => ModelLocation.Of("file:"));
    }

    [TestMethod]
    public void ValidationCanRefuseSaving()
    {
        var doc = PassDocument.Open(file);
        doc.ValidationOptions = ValidationOptions.Defaults().WithRejectSaveWithErrors(true);
        var before = File.ReadAllText(file);
        var sbd = Customer(doc).CreateBaseBehavior("SBD");
        var send = sbd.CreateState("Send", StateKind.Send);
        send.IsEndState = true; // a send state must not be an end state
        Assert.ThrowsException<IOException>(() => doc.Save());
        Assert.AreEqual(before, File.ReadAllText(file));
        Assert.IsTrue(doc.HasUnsavedChanges);
    }

    [TestMethod]
    public void MergingKeepsTheOptionsButTellsNoListeners()
    {
        // a value that does not match its datatype: an issue whenever the file is read
        File.AppendAllText(file, "<http://example.org/m#Customer> <http://example.org/p> \"x\"^^<http://www.w3.org/2001/XMLSchema#integer> .\n");
        var issues = 0;
        var reports = 0;
        var validation = ValidationOptions.Defaults().WithValidateOnLoad(true).WithOnReport(_ => reports++);
        var doc = PassDocument.Open(file, new LoadOptions { OnIssue = _ => issues++, Validation = validation });
        Assert.AreEqual(1, issues);
        Assert.AreEqual(1, reports);
        var r = doc.MergeWithStored();
        Assert.AreEqual(1, issues);
        Assert.AreEqual(1, reports);
        Assert.AreSame(validation, r.Merged.ValidationOptions);

        // strict handling of IRIs holds for the stored state, too
        var owl = Path.Combine(dir, "model.owl");
        PassDocument.Load(file).Save(owl);
        var strict = PassDocument.Open(owl, new LoadOptions { IriHandling = IriHandling.Strict });
        File.WriteAllText(owl, File.ReadAllText(owl).Replace("http://example.org/m#Customer", "http://example.org/m#Cust omer"));
        Assert.ThrowsException<InvalidIriException>(() => strict.MergeWithStored());
    }

    [TestMethod]
    public void StrictHandlingIsKeptForMerges()
    {
        // Loaded strictly, then given a location: a merge refuses invalid IRIs of the stored model as well
        var doc = PassDocument.Load(file, new LoadOptions { IriHandling = IriHandling.Strict });
        var owl = Path.Combine(dir, "strict.owl");
        doc.SaveAs(ModelLocation.File(owl));
        File.WriteAllText(owl, File.ReadAllText(owl).Replace("http://example.org/m#Customer", "http://example.org/m#Cust omer"));
        Assert.ThrowsException<InvalidIriException>(() => doc.MergeWithStored());
        Assert.AreEqual(1, PassDocument.Open(owl).ProcessModels.Count, "repaired by default");
    }

    [TestMethod]
    public void RelativePathsAreResolvedAtOnce()
    {
        var before = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(dir);
            var doc = PassDocument.Open("model.ttl");
            Assert.AreEqual("model.ttl", doc.Location!.Name);
            Directory.SetCurrentDirectory(before);
            Customer(doc).SetLabel("Client", "en");
            doc.Save();
            Assert.AreEqual("Client", Customer(PassDocument.Load(file)).Labels["en"]);
        }
        finally
        {
            Directory.SetCurrentDirectory(before);
        }
    }

    private sealed class WithoutRevision : IModelLocation
    {
        private readonly string? revision;

        public WithoutRevision(string? revision) => this.revision = revision;

        public string Name => "no revision";

        public RdfFormat Format => RdfFormat.Turtle;

        public StoredModel Read() => new StoredModel(Array.Empty<byte>(), RdfFormat.Turtle, "http://example.org/m", revision!);

        public string Write(byte[] content, string? expectedRevision) => revision!;
    }

    [TestMethod]
    public void ALocationMustGiveARevision()
    {
        foreach (var revision in new[] { null, "" })
        {
            var location = new WithoutRevision(revision);
            var doc = PassDocument.Open(file);
            Assert.ThrowsException<InvalidOperationException>(() => doc.SaveAs(location));
            Assert.AreEqual(file, doc.Location!.Name);
            Assert.ThrowsException<ArgumentException>(() => PassDocument.Open(location));
        }
    }

    /// <summary>A program's own storage: here a variable with a counter.</summary>
    private sealed class Memory : IModelLocation
    {
        private int version = 1;

        public byte[] Content { get; private set; } = Array.Empty<byte>();

        public string Name => "memory";

        public RdfFormat Format => RdfFormat.JsonLd;

        public StoredModel Read() => new StoredModel(Content, RdfFormat.JsonLd, "http://example.org/m", "v" + version);

        public string Write(byte[] content, string? expectedRevision)
        {
            if (expectedRevision != null && expectedRevision != "v" + version) throw new ConcurrentChangeException(Name);
            Content = content;
            return "v" + ++version;
        }
    }

    [TestMethod]
    public void OwnKindsOfStorage()
    {
        var memory = new Memory();
        var doc = PassDocument.Open(file);
        var hash = doc.ContentHash();
        doc.SaveAs(memory);
        var first = Encoding.UTF8.GetString(memory.Content).TrimStart()[0];
        Assert.IsTrue(first == '{' || first == '[', "JSON-LD");
        var a = PassDocument.Open(memory);
        Assert.AreEqual(hash, a.ContentHash(), "the same model, wherever it is stored");
        Customer(a).SetLabel("Client", "en");
        a.Save();
        Customer(doc).SetLabel("Kunde", "de");
        Assert.ThrowsException<ConcurrentChangeException>(() => doc.Save());
        doc.MergeWithStored().Merged.Save();
        Assert.AreEqual("Client", Customer(PassDocument.Open(memory)).Labels["en"]);
        Assert.AreEqual("Kunde", Customer(PassDocument.Open(memory)).Labels["de"]);
    }
}

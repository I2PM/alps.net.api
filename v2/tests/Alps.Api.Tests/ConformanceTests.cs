// The conformance suite (alps.conformance): every model reads as the reference says, and every editing scenario
// writes exactly the expected statements. The suite is found through ALPS_CONFORMANCE, else next to this repository.
// Every file of the reference is produced and compared: reading, snapshots, validation, SiSi and the model check.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class ConformanceTests
{
    public static IEnumerable<object[]> Models()
    {
        var suite = Conformance.Suite;
        if (suite == null) yield break;
        var root = Path.Combine(suite, "models");
        foreach (var model in Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                     .Select(f => f.Substring(root.Length + 1).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal))
        {
            yield return new object[] { model };
        }
    }

    public static IEnumerable<object[]> Scenarios()
    {
        var suite = Conformance.Suite;
        if (suite == null) yield break;
        foreach (var name in Directory.GetFiles(Path.Combine(suite, "scenarios"), "*.json")
                     .Select(f => Path.GetFileNameWithoutExtension(f)).OrderBy(f => f, StringComparer.Ordinal))
        {
            yield return new object[] { name };
        }
    }

    public static IEnumerable<object[]> Merges()
    {
        var suite = Conformance.Suite;
        if (suite == null) yield break;
        foreach (var name in Directory.GetDirectories(Path.Combine(suite, "merges"))
                     .Select(Path.GetFileName).OrderBy(f => f, StringComparer.Ordinal))
        {
            yield return new object[] { name! };
        }
    }

    public static string DisplayName(MethodInfo method, object[] data) => $"{method.Name} {data[0]}";

    [TestMethod]
    public void SuiteIsFound()
    {
        if (Conformance.Suite == null) Assert.Inconclusive("alps.conformance not found (set ALPS_CONFORMANCE)");
    }

    [DataTestMethod]
    [DynamicData(nameof(Models), DynamicDataSourceType.Method, DynamicDataDisplayName = nameof(DisplayName))]
    public void Model(string model)
    {
        var suite = Conformance.Suite!;
        var files = Conformance.ModelFiles(Path.Combine(suite, "models", model));
        Assertions.SameFiles(Path.Combine(suite, "expected", model), files, model);
        foreach (var file in files)
        {
            var expected = File.ReadAllText(Path.Combine(suite, "expected", model, file.Key));
            Assertions.SameText(expected, file.Value, $"{model}: {file.Key}");
        }
    }

    [DataTestMethod]
    [DynamicData(nameof(Scenarios), DynamicDataSourceType.Method, DynamicDataDisplayName = nameof(DisplayName))]
    public void Scenario(string scenario)
    {
        var suite = Conformance.Suite!;
        var doc = Conformance.RunScenario(suite, Path.Combine(suite, "scenarios", scenario + ".json"));
        foreach (var (links, suffix) in new[] { (Links.AsStated, "as-stated"), (Links.BothDirections, "both-directions") })
        {
            var expected = Conformance.Statements(File.ReadAllText(Path.Combine(suite, "expected", "scenarios", $"{scenario}.{suffix}.nt")));
            var actual = Conformance.Statements(doc.Serialize(RdfFormat.NTriples, links));
            var notExpected = actual.Where(s => !expected.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var missing = expected.Where(s => !actual.Contains(s)).OrderBy(s => s, StringComparer.Ordinal).ToList();
            Assert.AreEqual(0, notExpected.Count, $"{scenario}.{suffix}: not expected:\n{string.Join("\n", notExpected)}");
            Assert.AreEqual(0, missing.Count, $"{scenario}.{suffix}: missing:\n{string.Join("\n", missing)}");
        }
        var canonical = File.ReadAllText(Path.Combine(suite, "expected", "scenarios", $"{scenario}.canonical.ttl"));
        Assertions.SameText(canonical, doc.Serialize(RdfFormat.CanonicalTurtle), $"{scenario}.canonical.ttl");
    }

    [DataTestMethod]
    [DynamicData(nameof(Merges), DynamicDataSourceType.Method, DynamicDataDisplayName = nameof(DisplayName))]
    public void Merge(string merge)
    {
        var suite = Conformance.Suite!;
        var dir = Path.Combine(suite, "merges", merge);
        var expected = Path.Combine(suite, "expected", "merges", merge);
        string conflicts;
        string? merged = null;
        try
        {
            var result = PassMerge.ThreeWay(Conformance.MergeInput(dir, "base"), Conformance.MergeInput(dir, "ours"),
                Conformance.MergeInput(dir, "theirs"));
            merged = result.Merged.Serialize(RdfFormat.CanonicalTurtle);
            conflicts = string.Concat(result.Conflicts.Select(c => c.Text + "\n"));
        }
        catch (InvalidOperationException)
        {
            conflicts = "refused\n";
        }
        Assertions.SameText(File.ReadAllText(Path.Combine(expected, "conflicts.txt")), conflicts, $"{merge}: conflicts.txt");
        var mergedFile = Path.Combine(expected, "merged.ttl");
        Assert.AreEqual(File.Exists(mergedFile), merged != null, $"{merge}: merged.ttl expected: {File.Exists(mergedFile)}");
        if (merged != null) Assertions.SameText(File.ReadAllText(mergedFile), merged, $"{merge}: merged.ttl");
    }
}

public static class Assertions
{
    /// <summary>
    /// The reference's files of one model (those in its folder and in its sisi folders) are exactly the files produced.
    /// </summary>
    public static void SameFiles(string expectedDir, IEnumerable<KeyValuePair<string, string>> produced, string what)
    {
        var expected = Directory.GetFiles(expectedDir).Select(Path.GetFileName).ToList();
        foreach (var sub in Directory.GetDirectories(expectedDir))
        {
            var name = Path.GetFileName(sub);
            if (!name.StartsWith("sisi", StringComparison.Ordinal) || File.Exists(Path.Combine(sub, "reading.txt"))) continue;
            expected.AddRange(Directory.GetFiles(sub).Select(f => name + "/" + Path.GetFileName(f)));
        }
        var actual = produced.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        CollectionAssert.AreEqual(expected.OrderBy(k => k, StringComparer.Ordinal).ToList(), actual,
            $"{what}: files expected [{string.Join(", ", expected.OrderBy(k => k, StringComparer.Ordinal))}], produced [{string.Join(", ", actual)}]");
    }

    /// <summary>Byte-for-byte equality of two texts; the message shows the first differing line.</summary>
    public static void SameText(string expected, string actual, string what)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal)) return;
        var e = expected.Split('\n');
        var a = actual.Split('\n');
        var i = 0;
        while (i < e.Length && i < a.Length && e[i] == a[i]) i++;
        Assert.Fail($"{what} differs at line {i + 1}:\n  expected: {(i < e.Length ? e[i] : "<end>")}\n  actual:   {(i < a.Length ? a[i] : "<end>")}");
    }
}

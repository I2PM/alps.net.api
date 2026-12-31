// The verification cases of the conformance suite (verification/README.md in alps.conformance), found in the same way as
// the rest of the suite: the findings and the whole text of the reports must be those of the Java module.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Alps.Api.Verification;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class VerificationCasesTests
{
    private static string? Root
    {
        get
        {
            var cases = Conformance.Suite == null ? null : Path.Combine(Conformance.Suite, "verification", "cases");
            return Directory.Exists(cases) ? cases : null;
        }
    }

    public static IEnumerable<object[]> Cases()
    {
        // MSTest takes no cases at all for a mistake, so there is one that is skipped.
        if (Root is not { } root) return new[] { new object[] { "(none)" } };
        return Directory.GetFiles(root, "case.txt", SearchOption.AllDirectories)
            .Select(f => Path.GetDirectoryName(f)!.Substring(root.Length + 1).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => new object[] { f });
    }

    public static string DisplayName(MethodInfo method, object[] data) => $"{method.Name} {data[0]}";

    [DataTestMethod]
    [DynamicData(nameof(Cases), DynamicDataSourceType.Method, DynamicDataDisplayName = nameof(DisplayName))]
    public void VerificationCase(string name)
    {
        if (Root == null) Assert.Inconclusive("alps.conformance with verification cases not found (set ALPS_CONFORMANCE)");
        var folder = Path.Combine(Root!, name);
        var reports = Verify(folder);
        Assertions.SameText(File.ReadAllText(Path.Combine(folder, "expected.txt")), Expected(reports), $"{name}: expected.txt");
        Assertions.SameText(File.ReadAllText(Path.Combine(folder, "report.txt")), string.Concat(reports), $"{name}: report.txt");
    }

    private static IReadOnlyList<VerificationReport> Verify(string folder)
    {
        var specifications = new List<ProcessModel>();
        var without = new List<string>();
        ProcessModel? implementation = null;
        var mode = Mode.OpenWorld;
        foreach (var line in File.ReadAllLines(Path.Combine(folder, "case.txt")))
        {
            var part = line.Split(' ');
            switch (part[0])
            {
                case "test": break;
                case "mode": mode = part[1] == "strict" ? Mode.Strict : Mode.OpenWorld; break;
                case "specification": specifications.Add(ModelVerifier.Choose(Load(Path.Combine(folder, part[1])), part[2])); break;
                case "implementation": implementation = ModelVerifier.Choose(Load(Path.Combine(folder, part[1])), part[2]); break;
                case "without-layer": without.Add(part[1]); break;
                default: throw new InvalidDataException($"Unknown line in {folder}: {line}");
            }
        }
        return ModelVerifier.VerifyAll(specifications, implementation!, mode, without);
    }

    private static PassDocument Load(string file) =>
        PassDocument.Parse(File.ReadAllText(file), new ParseOptions { Format = RdfFormat.Turtle, BaseIri = "http://example.org/base" });

    /// <summary>What every implementation must find: the results, and which rule concerns which elements.</summary>
    private static string Expected(IEnumerable<VerificationReport> reports)
    {
        var sb = new StringBuilder();
        foreach (var r in reports)
        {
            sb.Append($"report {r.Specification.Iri} {r.Implementation.Iri}\nresult {r.Result.Text().Replace(' ', '-')}\n");
            var lines = r.Findings.Select(f => $"finding {f.Severity.Text().Replace(' ', '-')} {f.Rule} {f.InSpecification?.Iri ?? "-"} "
                + $"{f.InImplementation?.Iri ?? "-"}\n");
            foreach (var line in lines.Distinct().OrderBy(l => l, StringComparer.Ordinal)) sb.Append(line);
        }
        return sb.ToString();
    }
}

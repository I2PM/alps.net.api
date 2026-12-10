// Real models compared with the reference, for folders that are not part of the conformance suite. Set ALPS_COMPARE to
// "<models folder>=<expected folder>" pairs separated by ';'; the expected folders are written by the suite's
// generator: java -cp "<alps-java-api-all.jar>;<alps-sisi.jar>" generator/Generate.java --models <models> <expected>
// All files of the reference are produced and compared, the SiSi and model check files included.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class RealModelsTests
{
    public static IEnumerable<object[]> Cases()
    {
        var pairs = (Environment.GetEnvironmentVariable("ALPS_COMPARE") ?? "").Split(';')
            .Where(p => p.Length > 0).Select(p => p.Split('=')).ToList();
        var any = false;
        foreach (var pair in pairs)
        {
            var models = pair[0];
            var expected = Path.GetFullPath(pair[1]);
            foreach (var dir in Directory.GetFiles(expected, "reading.txt", SearchOption.AllDirectories)
                         .Select(Path.GetDirectoryName).OrderBy(d => d, StringComparer.Ordinal))
            {
                var relative = dir!.Length > expected.Length ? dir.Substring(expected.Length + 1) : "";
                any = true;
                yield return new object[] { relative.Replace('\\', '/'), Path.Combine(models, relative), dir };
            }
        }
        if (!any) yield return new object[] { "(ALPS_COMPARE not set)", "", "" };
    }

    public static string DisplayName(MethodInfo method, object[] data) => $"{method.Name} {data[0]}";

    [DataTestMethod]
    [DynamicData(nameof(Cases), DynamicDataSourceType.Method, DynamicDataDisplayName = nameof(DisplayName))]
    public void RealModel(string name, string model, string expectedDir)
    {
        if (model.Length == 0) Assert.Inconclusive("Set ALPS_COMPARE to compare real models with the reference");
        var files = Conformance.ModelFiles(model);
        Assertions.SameFiles(expectedDir, files, name);
        foreach (var file in files)
        {
            var path = Path.Combine(expectedDir, file.Key);
            Assert.IsTrue(File.Exists(path), $"{model}: {file.Key} exists in the reference");
            Assertions.SameText(File.ReadAllText(path), file.Value, $"{name}: {file.Key}");
        }
    }
}

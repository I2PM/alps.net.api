// Keeps docs/GETTING_STARTED.md true: its code is the program's, and its output is what the program prints.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Alps.Api.Examples;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class GettingStartedTests
{
    /// <summary>The folder with Alps.Api.sln, found by going up from the test assembly.</summary>
    private static readonly string Root = FindRoot();

    private static string Program => Path.Combine(Root, "tests", "Alps.Api.Tests", "Examples", "GettingStarted.cs");

    private static string Tutorial => Path.Combine(Root, "docs", "GETTING_STARTED.md");

    [TestMethod]
    public void TutorialShowsTheProgramsCode()
    {
        var program = Read(Program);
        var tutorial = Read(Tutorial);
        var regions = new List<KeyValuePair<string, string>>();
        foreach (Match r in Regex.Matches(program, @"^( *)// \[(\w+)\]\n(.*?)\n *// \[/\2\]", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            var indent = r.Groups[1].Value.Length;
            var lines = r.Groups[3].Value.Split('\n')
                .Select(l => l.Length >= indent ? l.Substring(indent) : l.Trim());
            regions.Add(new KeyValuePair<string, string>(r.Groups[2].Value, string.Join("\n", lines)));
        }
        var snippets = new List<KeyValuePair<string, string>>();
        foreach (Match s in Regex.Matches(tutorial, @"<!-- snippet: (\w+) -->\n```\w+\n(.*?)\n```", RegexOptions.Singleline))
        {
            snippets.Add(new KeyValuePair<string, string>(s.Groups[1].Value, s.Groups[2].Value));
        }
        Assert.IsTrue(regions.Count > 0);
        CollectionAssert.AreEqual(regions.Select(p => p.Key).ToList(), snippets.Select(p => p.Key).ToList(),
            "the tutorial shows every part of the program, in order");
        for (var i = 0; i < regions.Count; i++)
        {
            Assert.AreEqual(regions[i].Value, snippets[i].Value, "snippet " + regions[i].Key);
        }
    }

    [TestMethod]
    public void TutorialShowsTheProgramsOutput()
    {
        var m = Regex.Match(Read(Tutorial), @"<!-- output -->\n```text\n(.*?)\n```", RegexOptions.Singleline);
        Assert.IsTrue(m.Success);
        var folder = Path.Combine(Path.GetTempPath(), "alps-getting-started-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var original = Console.Out;
        var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            GettingStarted.Main(new[] { folder });
        }
        finally
        {
            Console.SetOut(original);
        }
        try
        {
            Assert.AreEqual(m.Groups[1].Value, output.ToString().Replace("\r\n", "\n").Trim());
            Assert.IsTrue(File.Exists(Path.Combine(folder, "order-process.owl")));
            Assert.IsTrue(File.Exists(Path.Combine(folder, "order-process.ttl")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static string Read(string file) => File.ReadAllText(file, Encoding.UTF8).Replace("\r\n", "\n");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Alps.Api.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Alps.Api.sln not found above " + AppContext.BaseDirectory);
    }
}

// Keeps a tutorial true: its code is its program's, and every output it shows is what the program prints.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

/// <summary>A page in docs/ and its program in Examples/. Line endings are normalized, whatever the checkout has.</summary>
internal sealed class Tutorial
{
    /// <summary>The folder with Alps.Api.sln, found by going up from the test assembly.</summary>
    private static readonly string Root = FindRoot();

    private readonly string page;
    private readonly string program;

    public Tutorial(string pageName, string programName)
    {
        page = Docs(pageName);
        program = Path.Combine(Root, "tests", "Alps.Api.Tests", "Examples", programName);
    }

    public static string Docs(string name) => Path.Combine(Root, "docs", name);

    /// <summary>The snippets are the program's <c>// [name]</c> parts, all of them, in the same order.</summary>
    public void ShowsTheProgramsCode()
    {
        var parts = new List<KeyValuePair<string, string>>();
        foreach (Match r in Regex.Matches(Read(program), @"^( *)// \[(\w+)\]\n(.*?)\n *// \[/\2\]", RegexOptions.Multiline | RegexOptions.Singleline))
        {
            var indent = r.Groups[1].Value.Length;
            var lines = r.Groups[3].Value.Split('\n')
                .Select(l => l.Length >= indent ? l.Substring(indent) : l.Trim());
            parts.Add(new KeyValuePair<string, string>(r.Groups[2].Value, string.Join("\n", lines)));
        }
        var snippets = new List<KeyValuePair<string, string>>();
        foreach (Match s in Regex.Matches(Read(page), @"<!-- snippet: (\w+) -->\n```\w+\n(.*?)\n```", RegexOptions.Singleline))
        {
            snippets.Add(new KeyValuePair<string, string>(s.Groups[1].Value, s.Groups[2].Value));
        }
        Assert.IsTrue(parts.Count > 0);
        CollectionAssert.AreEqual(parts.Select(p => p.Key).ToList(), snippets.Select(p => p.Key).ToList(),
            "the tutorial shows every part of the program, in order");
        for (var i = 0; i < parts.Count; i++)
        {
            Assert.AreEqual(parts[i].Value, snippets[i].Value, "snippet " + parts[i].Key);
        }
    }

    /// <summary>The complete output, and the piece shown after a snippet ("..." stands for left out lines at its end).</summary>
    public void ShowsTheProgramsOutput(Action main)
    {
        var text = Read(page);
        var all = Regex.Match(text, @"<!-- output -->\n```text\n(.*?)\n```", RegexOptions.Singleline);
        Assert.IsTrue(all.Success);
        var console = Console.Out;
        var written = new StringWriter();
        Console.SetOut(written);
        try
        {
            main();
        }
        finally
        {
            Console.SetOut(console);
        }
        var output = written.ToString().Replace("\r\n", "\n").Trim();
        Assert.AreEqual(all.Groups[1].Value, output);
        var pieces = Regex.Matches(text, @"```csharp\n[^`]*?\n```\n\n```text\n(.*?)\n```", RegexOptions.Singleline);
        Assert.IsTrue(pieces.Count > 0);
        foreach (Match piece in pieces)
        {
            var shown = Regex.Replace(piece.Groups[1].Value, @"\n *\.\.\.$", "");
            Assert.IsTrue(("\n" + output + "\n").Contains("\n" + shown + "\n"), shown);
        }
    }

    /// <summary>Links to files of the repository lead somewhere.</summary>
    public void HasWorkingLinks()
    {
        foreach (Match link in Regex.Matches(Read(page), @"\]\((?!https?:|#)([^)#]+)"))
        {
            var target = Path.Combine(Path.GetDirectoryName(page)!, link.Groups[1].Value);
            Assert.IsTrue(File.Exists(target) || Directory.Exists(target), page + ": " + link.Groups[1].Value);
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

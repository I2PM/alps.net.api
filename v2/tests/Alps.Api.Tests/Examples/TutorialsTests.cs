// The tutorials in docs/: their code, their output and their links.

using System;
using System.Globalization;
using System.IO;
using Alps.Api.Examples;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class TutorialsTests
{
    [TestMethod]
    public void GettingStartedTutorial() => InFolder(folder =>
    {
        var t = new Tutorial("GETTING_STARTED.md", "GettingStarted.cs");
        t.ShowsTheProgramsCode();
        t.ShowsTheProgramsOutput(() => GettingStarted.Main(new[] { folder }));
        t.HasWorkingLinks();
        Assert.IsTrue(File.Exists(Path.Combine(folder, "order-process.owl")));
        Assert.IsTrue(File.Exists(Path.Combine(folder, "order-process.ttl")));
    });

    [TestMethod]
    public void WorkingTogetherTutorial() => InFolder(folder =>
    {
        var t = new Tutorial("WORKING_TOGETHER.md", "WorkingTogether.cs");
        t.ShowsTheProgramsCode();
        t.ShowsTheProgramsOutput(() => WorkingTogether.Main(new[] { folder }));
        t.HasWorkingLinks();
    });

    [TestMethod]
    public void CheckAndSimulateTutorial()
    {
        var t = new Tutorial("CHECK_AND_SIMULATE.md", "CheckAndSimulate.cs");
        t.ShowsTheProgramsCode();
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");    // the numbers do not depend on it
            t.ShowsTheProgramsOutput(() => CheckAndSimulate.Main(new[] { Tutorial.Docs("holiday-request.owl") }));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        t.HasWorkingLinks();
    }

    private static void InFolder(Action<string> test)
    {
        var folder = Path.Combine(Path.GetTempPath(), "alps-tutorial-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            test(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}

// SiSi and the model check as an application uses them (a port of the sisi and model check parts of
// alps.typescript.api's test/api.test.ts and of alps.java.api's ModelCheckTest), and the Java-emulating number
// helpers. That the results equal the other libraries' is checked by ConformanceTests (the sisi folders).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Alps.Api.Sisi;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using SisiSeverity = Alps.Api.Sisi.Severity;

namespace Alps.Api.Tests;

[TestClass]
public class SisiTests
{
    private const string Alps = "http://www.imi.kit.edu/abstract-pass-ont#";

    private const string SisiTtl = @"
@prefix pass: <http://www.i2pm.net/standard-pass-ont#> .
@prefix alps: <" + Alps + @"> .
@prefix xsd: <http://www.w3.org/2001/XMLSchema#> .
<http://example.org/m#M> a pass:PASSProcessModel ; pass:contains <http://example.org/m#S> .
<http://example.org/m#S> a pass:FullySpecifiedSubject ; pass:hasModelComponentID ""S"" ;
    pass:containsBaseBehavior <http://example.org/m#B> .
<http://example.org/m#B> a pass:SubjectBaseBehavior ; pass:contains <http://example.org/m#A>, <http://example.org/m#E> .
<http://example.org/m#A> a pass:DoState, pass:InitialStateOfBehavior ; pass:hasModelComponentID ""A"" ;
    alps:hasSimpleSimDurationMeanValue ""PT2H""^^xsd:dayTimeDuration .
<http://example.org/m#E> a pass:DoState, pass:EndState ; pass:hasModelComponentID ""E"" ;
    alps:hasSimpleSimDurationMeanValue ""PT30M""^^xsd:dayTimeDuration .
<http://example.org/m#T> a pass:DoTransition ; pass:hasSourceState <http://example.org/m#A> ;
    pass:hasTargetState <http://example.org/m#E> ; pass:belongsTo <http://example.org/m#B> .
";

    private static PassDocument Example5()
    {
        var suite = Conformance.Suite;
        var path = suite == null ? null : Path.Combine(suite, "models", "basic", "Example5.owl");
        if (path == null || !File.Exists(path)) Assert.Inconclusive("alps.conformance (Example5.owl) not found");
        return PassDocument.Load(path!);
    }

    // ---------------------------------------------------------------- SiSi

    [TestMethod]
    public void AddsUpASequenceOfStatesAndReportsIt()
    {
        var doc = PassDocument.Parse(SisiTtl, new ParseOptions { Format = RdfFormat.Turtle });
        var result = SiSi.Run(doc.ProcessModels[0]);
        var s = result.Subject("S")!;
        Assert.IsTrue(s.Simulated);
        Assert.AreEqual(2.5, s.ActiveDuration.MeanHours);
        Assert.IsTrue(s.ActiveDuration.Known);
        CollectionAssert.AreEqual(new[] { new KeyValuePair<string, double>("E", 1) }, s.EndStateChances.ToList());
        StringAssert.StartsWith(Reports.SubjectsCsv(result).Split('\n')[1], "S;true;true;true;true;2.50;0.00;2.50;2.50;");
        Assert.AreEqual("subject;endState;chance\nS;E;1.0000\n", Reports.EndStatesCsv(result));
        Assert.AreEqual("section;severity;subject;element;message\n", Reports.FindingsCsv(result));
        Assert.AreEqual("mean 2:30 h, sd 0:00 h, min 2:30 h, max 2:30 h", s.ActiveDuration.ToString());
        StringAssert.Contains(result.Report(), "#### S\n  active duration:  mean 2:30 h");
        StringAssert.Contains(Reports.Html(result, "Test <1>"), "<title>Test &lt;1&gt;</title>");
        Assert.AreEqual(0, result.FindingsOf(SisiSeverity.Error).Count);
        Assert.AreEqual(3, result.Settings.MaxRecursionDepth);

        // a snapshot gives the same times; settings can be changed
        var again = SiSi.Run(doc.ProcessModels[0].Snapshot(), SiSiSettings.Defaults().WithMaxRecursionDepth(1));
        Assert.AreEqual(s.ActiveDuration, again.Subject("S")!.ActiveDuration);
        Assert.AreEqual(1, again.Settings.MaxRecursionDepth);
        Assert.IsFalse(SiSiSettings.Defaults().WithAbsoluteMinMax(false).UseAbsoluteMinMax);
        Assert.AreEqual(2, SiSiSettings.ModelCheck().MaxRecursionDepth);
    }

    [TestMethod]
    public void WritesSectionsAndSeveritiesAsConstants()
    {
        Assert.AreEqual("RUNTIME_CHANCE", Section.RuntimeChance.ToConstantName());
        Assert.AreEqual("CONSTRUCTION", Section.Construction.ToConstantName());
        Assert.AreEqual("NOTE", SisiSeverity.Note.ToConstantName());
        Assert.AreEqual(Section.Additional, KindNames.Parse<Section>("ADDITIONAL"));
    }

    [TestMethod]
    public void SimulatesALongBehaviorWithoutRunningOutOfStack()
    {
        const int n = 500; // the longest path that is simulated
        var s = SiSi.Run(Chain(n)).Subject("S")!;
        Assert.IsTrue(s.Simulated);
        Assert.AreEqual(n + 1, s.PathTreeSize); // with the terminal node
        Assert.AreEqual(n, s.PathTreeDepth);
        Assert.AreEqual(n * 60_000_000_000d, s.ActiveDuration.MeanNanos, 1000); // n minutes, up to rounding of the sum
        Assert.AreEqual(1.0, s.SumOfEndStateChances);

        var longer = SiSi.Run(Chain(n + 1));
        Assert.IsFalse(longer.Subject("S")!.Simulated);
        StringAssert.StartsWith(longer.Findings.Single(f => f.Severity == SisiSeverity.Error).Message,
            "The behavior of S is not simulated: a path has more than 500 steps.");
    }

    /// <summary>A behavior of n states in a row, each taking a minute, with k transitions from each to the next.</summary>
    private static ProcessModel Chain(int n, int k = 1)
    {
        var ttl = new System.Text.StringBuilder(SisiTtl.Substring(0, SisiTtl.IndexOf("<http://example.org/m#B> a ", StringComparison.Ordinal)));
        ttl.Append("<http://example.org/m#B> a pass:SubjectBaseBehavior .\n");
        for (var i = 0; i < n; i++)
        {
            var id = i.ToString(CultureInfo.InvariantCulture);
            ttl.Append($"<http://example.org/m#S{id}> a pass:DoState{(i == 0 ? ", pass:InitialStateOfBehavior" : "")}{(i == n - 1 ? ", pass:EndState" : "")} ;")
                .Append($" pass:hasModelComponentID \"S{id}\" ; pass:belongsTo <http://example.org/m#B> ;")
                .Append(" alps:hasSimpleSimDurationMeanValue \"PT1M\"^^xsd:dayTimeDuration .\n");
            for (var j = 0; i > 0 && j < k; j++)
            {
                ttl.Append($"<http://example.org/m#T{id}_{j.ToString(CultureInfo.InvariantCulture)}> a pass:DoTransition ; pass:belongsTo <http://example.org/m#B> ;")
                    .Append($" pass:hasSourceState <http://example.org/m#S{(i - 1).ToString(CultureInfo.InvariantCulture)}> ; pass:hasTargetState <http://example.org/m#S{id}> .\n");
            }
        }
        return PassDocument.Parse(ttl.ToString(), new ParseOptions { Format = RdfFormat.Turtle }).ProcessModels[0];
    }

    [TestMethod]
    public void TooManyPathsAreReportedInsteadOfUsingUpTheMemory()
    {
        var result = SiSi.Run(Chain(41, 2));
        Assert.IsFalse(result.Subject("S")!.Simulated);
        Assert.IsTrue(result.Findings.Any(f => f.Severity == SisiSeverity.Error && f.Message.StartsWith(
            "The behavior of S is not simulated: the paths of the model have more than", StringComparison.Ordinal)), result.Report());
        Assert.IsFalse(result.Findings.Any(f => f.Message.Contains("not in a valid path")), result.Report());
    }

    [TestMethod]
    public void TheLimitOfPathStepsCanBeChanged()
    {
        var model = Chain(3);
        Assert.IsFalse(SiSi.Run(model, SiSiSettings.Defaults().WithMaxPathSteps(2)).Subject("S")!.Simulated);
        Assert.IsTrue(SiSi.Run(model, SiSiSettings.Defaults().WithMaxPathSteps(3)).Subject("S")!.Simulated);
        Assert.AreEqual(SiSiSettings.DefaultMaxPathSteps, SiSiSettings.ModelCheck().WithMaxRecursionDepth(1).MaxPathSteps);
    }

    [TestMethod]
    public void SubjectsThatReferToEachOtherInACircleDoNotRunOutOfStack()
    {
        // two subjects that extend each other, asked for an answer neither gives; and two whose first messages go to
        // each other, with times beyond the range of a double
        foreach (var extends in new[] { true, false })
        {
            var doc = PassDocument.Create("http://example.org/circle");
            var model = doc.CreateProcessModel("M");
            var a = model.CreateSubject("A");
            var b = model.CreateSubject("B");
            var c = model.CreateSubject("C");
            var message = model.CreateMessageSpecification("Message");
            if (extends)
            {
                a.ExtendedSubject = b;
                b.ExtendedSubject = a;
            }
            foreach (var (subject, partner) in new[] { (a, b), (b, a), (c, a) })
            {
                var behavior = subject.CreateBaseBehavior("Behavior" + subject.Id);
                State NewState(string id, StateKind kind)
                {
                    var state = behavior.CreateState(id + subject.Id, kind);
                    state.SetValue(Alps + "hasSimpleSimDurationMeanValue", "P" + new string('9', 400) + "D");
                    return state;
                }
                var send = NewState("Send", StateKind.Send);
                var receive = NewState("Receive", StateKind.Receive);
                var end = NewState("End", StateKind.Do);
                send.IsInitialState = true;
                end.IsEndState = true;
                behavior.CreateTransition("Sent" + subject.Id, send, receive).SetMessage(partner, message);
                behavior.CreateTransition("Received" + subject.Id, receive, end).SetMessage(partner, message);
            }
            Assert.AreEqual(3, SiSi.Run(model).Subjects.Count);
        }
    }

    [TestMethod]
    public void DeeplyNestedResponseDefinitionsDoNotRunOutOfStack()
    {
        const int n = 200_000;
        var nested = string.Concat(Enumerable.Repeat("<a>", n)) + "x" + string.Concat(Enumerable.Repeat("</a>", n));
        Assert.AreEqual("x", MiniXml.Parse(nested).Text());
        Assert.ThrowsException<FormatException>(() => MiniXml.Parse(nested + "</a>"));
    }

    [TestMethod]
    public void LongTextsAreNotReadAsNumbersInQuadraticTime()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var digits = new string('9', 1_000_000);
        Assert.IsNull(JavaMath.ParseDouble(digits + "x"));
        Assert.IsNull(DayTimeDuration.Parse($"PT{digits}S"));
        Assert.AreEqual("PT5S", DayTimeDuration.Parse($"PT{new string('0', 1_000_000)}5S")!.ToString());
        foreach (var (type, value, valid) in new[]
                 {
                     ("integer", "-" + digits, true), ("int", digits, false), ("nonNegativeInteger", digits, true),
                     ("nonNegativeInteger", "-" + digits, false), ("negativeInteger", "-" + digits, true), ("positiveInteger", "-0", false),
                     ("nonNegativeInteger", "-0", true), ("unsignedLong", "+0018446744073709551615", true),
                     ("unsignedLong", "18446744073709551616", false), ("long", "-9223372036854775808", true), ("duration", $"P{digits}D", false),
                     ("duration", "P0002147483647D", true), ("duration", "P2147483648D", false),
                 })
        {
            Assert.AreEqual(valid, Internal.LiteralCheck.IsValid(RdfTerm.Literal(value, "http://www.w3.org/2001/XMLSchema#" + type)), type + " " + value.Length);
        }
        Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [TestMethod]
    public void ReadsTheResponseDefinitionsOfInterfaceSubjects()
    {
        var doc = PassDocument.Create("http://example.org/i");
        var model = doc.CreateProcessModel("M");
        var subject = model.CreateSubject("I", SubjectKind.Interface);
        subject.SetValue(Alps + "hasSimpleSimInterfaceSubjectResponseDefinition", "<responseObjects><r><a>x</a></r></responseObjects>");
        var findings = SiSi.Run(model).Findings;
        Assert.AreEqual(1, findings.Count);
        StringAssert.Contains(findings[0].Message, "skipped incomplete or non-numeric response definition: x");
        subject.SetValue(Alps + "hasSimpleSimInterfaceSubjectResponseDefinition", "<responseObjects><r></responseObjects>");
        StringAssert.StartsWith(
            SiSi.Run(model).Findings.Single().Message, "Warning! Interface subject: I - its response definition cannot be read: mismatched tag: line 1, column ");
        subject.SetValue(Alps + "hasSimpleSimInterfaceSubjectResponseDefinition", "<!DOCTYPE x><responseObjects/>");
        StringAssert.EndsWith(SiSi.Run(model).Findings.Single().Message, "cannot be read: DOCTYPE is disallowed");
    }

    // ---------------------------------------------------------------- the model check

    [TestMethod]
    public void SortsTheFindingsIntoTheSectionsOfTheAddIn()
    {
        var check = ModelCheck.Run(Example5().ProcessModels[0]);
        Assert.AreEqual(2, check.Depth);
        Assert.IsTrue(check.Simulated);
        Assert.IsNull(check.Validation);
        // Example5: two SID messages the behavior never uses (construction), a response that never comes (additional),
        // the end-state chances adding up to less than 90% (runtime chance)
        Assert.AreEqual(3, check.ConstructionProblems.Count, check.ToString());
        Assert.AreEqual(1, check.AdditionalProblems.Count, check.ToString());
        Assert.AreEqual(1, check.RuntimeChanceProblems.Count, check.ToString());
        Assert.AreEqual(check.Findings.Count, check.ConstructionProblems.Count + check.AdditionalProblems.Count + check.RuntimeChanceProblems.Count);
        StringAssert.StartsWith(check.Advice, "Fix the construction problems first");
        Assert.IsFalse(check.IsClean);
        var text = check.ToString();
        StringAssert.Contains(text, "#### Construction Problems (3)");
        StringAssert.Contains(text, "Advice: ");
    }

    [TestMethod]
    public void WritesValidJsonWithCountsAndFindings()
    {
        var check = ModelCheck.Run(Example5().ProcessModels[0]);
        var json = JObject.Parse(check.ToJson());
        Assert.AreEqual(2, (int)json["depth"]!);
        Assert.AreEqual(JTokenType.Null, json["validation"]!.Type);
        Assert.AreEqual(3, (int)json["counts"]!["construction"]!);
        Assert.AreEqual(check.Findings.Count, ((JArray)json["findings"]!).Count);
        Assert.AreEqual("CONSTRUCTION", (string)json["findings"]![0]!["section"]!);
        Assert.AreEqual("\"a\\\"b\\\\c\\n\\u0001\"", SisiJson.Quote("a\"b\\c\n" + (char)1));
        foreach (var s in new[] { "a\"b\\c\n" + (char)1 + "\b\f\r\t" + (char)0x1f, "ünïcödé €", char.ConvertFromUtf32(0x1F600), "" })
        {
            Assert.AreEqual(s, (string)JToken.Parse(SisiJson.Quote(s))!);
        }
    }

    [TestMethod]
    public void DoesNotValidateAnUnchangedDocumentTwice()
    {
        var doc = Example5();
        var model = doc.ProcessModels[0];
        var options = ModelCheckOptions.Defaults().WithValidation();
        var first = ModelCheck.Run(model, options);
        Assert.IsNotNull(first.Validation);
        Assert.IsFalse(first.ValidationReused);
        var second = ModelCheck.Run(model, options);
        Assert.IsTrue(second.ValidationReused, "the document has not changed");
        Assert.AreSame(first.Validation, second.Validation);
        model.SetLabel("changed", "");
        Assert.IsFalse(ModelCheck.Run(model, options).ValidationReused, "changed documents are validated again");
        Assert.IsTrue((bool)JObject.Parse(second.ToJson())["validation"]!["reused"]!);
    }

    [TestMethod]
    public void DoesNotRunSisiAfterValidationErrorsUnlessAsked()
    {
        var doc = Example5();
        var model = doc.ProcessModels[0];
        // a send state that is also an end state: types the ontology declares disjoint, a validation error
        var behavior = model.Layers[0].Subjects[0].BaseBehavior!;
        behavior.CreateState("SendAndEnd", StateKind.Send).IsEndState = true;
        var stopped = ModelCheck.Run(model, ModelCheckOptions.Defaults().WithValidation());
        Assert.IsFalse(stopped.Validation!.Conforms, stopped.ToString());
        Assert.IsFalse(stopped.Simulated);
        Assert.IsFalse(stopped.ValidationReused, "the changed document was validated anew");
        Assert.AreEqual(0, stopped.Findings.Count);
        StringAssert.Contains(stopped.Advice, "SiSi did not run");
        StringAssert.Contains(stopped.ToString(), "#### SiSi did not run");
        Assert.IsFalse((bool)JObject.Parse(stopped.ToJson())["validation"]!["reused"]!);
        var forced = ModelCheck.Run(model, ModelCheckOptions.Defaults().WithValidation().SimulatingDespiteValidationErrors());
        Assert.IsTrue(forced.Simulated);
        Assert.IsTrue(forced.ValidationReused);
        StringAssert.StartsWith(forced.Advice, "The ontology validation found");
    }

    [TestMethod]
    public void CannotValidateASnapshot()
    {
        var model = Example5().ProcessModels[0];
        Assert.ThrowsException<ArgumentException>(() => ModelCheck.Run(model.Snapshot(), ModelCheckOptions.Defaults().WithValidation()));
        Assert.AreEqual(ModelCheck.Run(model).ToJson(), ModelCheck.Run(model.Snapshot()).ToJson());
    }

    [TestMethod]
    public void HasADepthOfOneToFive()
    {
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => ModelCheckOptions.Defaults().WithDepth(0));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => ModelCheckOptions.Defaults().WithDepth(6));
        Assert.AreEqual(5, ModelCheckOptions.Defaults().WithDepth(5).Depth);
        Assert.AreEqual("ModelCheckOptions[depth=2, validation=true, simulateDespiteValidationErrors=false]",
            ModelCheckOptions.Defaults().WithValidation().ToString());
    }

    [TestMethod]
    public void LogsThroughTheLoggerFactoryThatIsSet()
    {
        var doc = Example5();
        var logger = new ApiTests.ListLogger();
        var previous = AlpsLogging.LoggerFactory;
        AlpsLogging.LoggerFactory = new ApiTests.ListLoggerFactory(logger);
        try
        {
            doc.Validate();
            ModelCheck.Run(doc.ProcessModels[0], ModelCheckOptions.Defaults().WithValidation());
        }
        finally
        {
            AlpsLogging.LoggerFactory = previous;
        }
        var messages = logger.Messages;
        Assert.IsTrue(messages.Any(m => m.StartsWith("Information Model check of ", StringComparison.Ordinal) && m.Contains("validation reused")),
            string.Join("\n", messages));
        Assert.IsTrue(messages.Any(m => m.StartsWith("Information SiSi on ", StringComparison.Ordinal)
            && m.Contains("(depth 2): 2 subject(s), 5 finding(s): 3 construction, 1 additional, 1 runtime chance;")), string.Join("\n", messages));
        Assert.IsTrue(messages.Any(m => m.StartsWith("Debug SiSi finding CONSTRUCTION ", StringComparison.Ordinal)));
        Assert.IsTrue(messages.Any(m => m.StartsWith("Debug SiSi subject ", StringComparison.Ordinal) && m.Contains("path tree of")));
        Assert.IsTrue(messages.Any(m => m.StartsWith("Debug SiSi worked through the subjects ", StringComparison.Ordinal)));
    }

    // ---------------------------------------------------------------- the Java-emulating helpers

    [TestMethod]
    public void FormatsNumbersLikeJava()
    {
        Assert.AreEqual("0.875", JavaMath.DoubleToString(0.875));
        Assert.AreEqual("1.0", JavaMath.DoubleToString(1));
        Assert.AreEqual("1.0E-7", JavaMath.DoubleToString(1e-7));
        Assert.AreEqual("1.234E7", JavaMath.DoubleToString(1.234e7));
        Assert.AreEqual("0.001", JavaMath.DoubleToString(0.001));
        Assert.AreEqual("9999999.0", JavaMath.DoubleToString(9999999));
        Assert.AreEqual("0.30000000000000004", JavaMath.DoubleToString(0.1 + 0.2));
        Assert.AreEqual("-0.0", JavaMath.DoubleToString(-0.0));
        Assert.AreEqual("4.9E-324", JavaMath.DoubleToString(double.Epsilon));
        Assert.AreEqual("1.7976931348623157E308", JavaMath.DoubleToString(double.MaxValue));
        Assert.AreEqual("1.0E-323", JavaMath.DoubleToString(2 * double.Epsilon)); // shortest of a subnormal
        Assert.AreEqual("NaN", JavaMath.DoubleToString(double.NaN));

        // half-up on the shortest decimal form, as Java's String.format
        Assert.AreEqual("0.13", JavaMath.Fixed(0.125, 2));
        Assert.AreEqual("1.01", JavaMath.Fixed(1.005, 2)); // 1.005 is below 1.005 as a double, but its shortest form is 1.005
        Assert.AreEqual("10.0", JavaMath.Fixed(9.96, 1));
        Assert.AreEqual("-0.00", JavaMath.Fixed(-0.001, 2));
        Assert.AreEqual("0.0000", JavaMath.Fixed(0, 4));
        Assert.AreEqual("100", JavaMath.Fixed(99.5, 0));
        Assert.AreEqual("0.0001", JavaMath.Fixed(1e-4, 4));

        Assert.AreEqual(3L, JavaMath.Round(2.5));
        Assert.AreEqual(-2L, JavaMath.Round(-2.5));
        Assert.AreEqual(0L, JavaMath.Round(0.49999999999999994));
        Assert.AreEqual(long.MaxValue, JavaMath.Round(1e19));
        Assert.AreEqual(0L, JavaMath.Round(double.NaN));

        Assert.AreEqual(1.5, JavaMath.ParseDouble(" 1.5d "));
        Assert.AreEqual(0.5, JavaMath.ParseDouble(".5"));
        Assert.AreEqual(double.PositiveInfinity, JavaMath.ParseDouble("1e400"));
        Assert.IsNull(JavaMath.ParseDouble("1,5"));
        Assert.IsNull(JavaMath.ParseDouble("0x10"));
        Assert.AreEqual(1.0, JavaMath.StreamSum(new[] { 0.1, 0.2, 0.3, 0.4 }));
    }

    [TestMethod]
    public void FindsTheShortestDigitsOfAnyDouble()
    {
        // the library computes them exactly, the same on every runtime; .NET (Core) 3.0+ writes the shortest round-trip
        // digits with "R" too and serves as the reference there (.NET Framework's "R" is not always shortest)
        var random = new Random(42);
        for (var i = 0; i < 100_000; i++)
        {
            var x = BitConverter.Int64BitsToDouble((long)(random.NextDouble() * long.MaxValue));
            if (double.IsNaN(x) || double.IsInfinity(x) || x == 0) continue;
            var r = x.ToString("R", CultureInfo.InvariantCulture);
            var (digits, exponent) = JavaMath.ShortestDigits(x);
#if NET
            Assert.AreEqual(Digits(r), digits, r);
#endif
            var back = digits.Substring(0, 1) + "." + (digits.Length > 1 ? digits.Substring(1) : "0") + "E" + exponent.ToString(CultureInfo.InvariantCulture);
            Assert.AreEqual(x, JavaMath.ParseDecimal(back), r);
            if (digits.Length > 1)
            {
                // one digit fewer never reads back
                var shorter = JavaMath.ParseDecimal(digits.Substring(0, 1) + "." + digits.Substring(1, digits.Length - 2) + "E" + exponent.ToString(CultureInfo.InvariantCulture));
                Assert.IsTrue(shorter != x || digits.Length == 1, r);
            }
        }
        foreach (var e in Enumerable.Range(-1074, 2098)) // the powers of two, where the interval is not symmetric
        {
            var x = Math.Pow(2, e);
            if (x == 0 || double.IsInfinity(x)) continue;
            var (digits, exponent) = JavaMath.ShortestDigits(x);
#if NET
            Assert.AreEqual(Digits(x.ToString("R", CultureInfo.InvariantCulture)), digits, e.ToString(CultureInfo.InvariantCulture));
#endif
            var back = digits.Substring(0, 1) + "." + (digits.Length > 1 ? digits.Substring(1) : "0") + "E" + exponent.ToString(CultureInfo.InvariantCulture);
            Assert.AreEqual(x, JavaMath.ParseDecimal(back), e.ToString(CultureInfo.InvariantCulture));
        }
        // values Java prints in a known way
        Assert.AreEqual("4.9E-324", JavaMath.DoubleToString(double.Epsilon));
        Assert.AreEqual("1.7976931348623157E308", JavaMath.DoubleToString(double.MaxValue));
        Assert.AreEqual("0.002", JavaMath.DoubleToString(0.002));
        Assert.AreEqual("1.0E23", JavaMath.DoubleToString(1e23));
        Assert.AreEqual("9.188631191110618E103", JavaMath.DoubleToString(9.1886311911106179E+103));
    }

    [TestMethod]
    public void ParsesDecimalsExactly()
    {
        // hard cases for parsers, with the doubles Java's Double.parseDouble gives
        Assert.AreEqual(9007199254740992.0, JavaMath.ParseDecimal("9007199254740993")); // a tie: to even
        Assert.AreEqual(9007199254740996.0, JavaMath.ParseDecimal("9007199254740995"));
        Assert.AreEqual(0.1, JavaMath.ParseDecimal("0.1"));
        Assert.AreEqual(BitConverter.Int64BitsToDouble(0x0010000000000000L), JavaMath.ParseDecimal("2.2250738585072014e-308"));
        Assert.AreEqual(BitConverter.Int64BitsToDouble(0x000FFFFFFFFFFFFFL), JavaMath.ParseDecimal("2.2250738585072011e-308"));
        Assert.AreEqual(double.Epsilon, JavaMath.ParseDecimal("4.9e-324"));
        Assert.AreEqual(0.0, JavaMath.ParseDecimal("2.4703282292062327e-324")); // just below half the smallest: zero
        Assert.AreEqual(double.Epsilon, JavaMath.ParseDecimal("2.4703282292062328e-324"));
        Assert.AreEqual(double.PositiveInfinity, JavaMath.ParseDecimal("1e400"));
        Assert.AreEqual(double.MaxValue, JavaMath.ParseDecimal("1.7976931348623157e308"));
        Assert.AreEqual(double.PositiveInfinity, JavaMath.ParseDecimal("1.7976931348623159e308")); // rounds beyond the range
        Assert.AreEqual(0.0, JavaMath.ParseDecimal("1e-400"));
        Assert.AreEqual(1.0, JavaMath.ParseDecimal("1." + new string('0', 1000) + "1"));
        Assert.AreEqual(-2.5, JavaMath.ParseDecimal("-2.5"));
        Assert.AreEqual(123.0, JavaMath.ParseDecimal("+12.3e1"));
        Assert.AreEqual(0.5, JavaMath.ParseDecimal(".5"));
#if NET
        // .NET (Core) 3.0+ parses correctly rounded: the reference for random decimals
        var random = new Random(7);
        for (var i = 0; i < 20_000; i++)
        {
            var digits = new System.Text.StringBuilder();
            var n = random.Next(1, 25);
            for (var k = 0; k < n; k++) digits.Append((char)('0' + random.Next(10)));
            var text = digits + "e" + random.Next(-340, 320).ToString(CultureInfo.InvariantCulture);
            Assert.AreEqual(double.Parse(text, CultureInfo.InvariantCulture), JavaMath.ParseDecimal(text), text);
        }
#endif
    }

    /// <summary>The significant digits of a number as .NET writes it with "R".</summary>
    private static string Digits(string r)
    {
        var d = new string(r.TakeWhile(c => c != 'E').Where(char.IsDigit).ToArray()).TrimStart('0').TrimEnd('0');
        return d.Length == 0 ? "0" : d;
    }
}

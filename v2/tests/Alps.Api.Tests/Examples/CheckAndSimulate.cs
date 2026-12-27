using System;
using System.Globalization;
using System.Linq;
using Alps.Api;
using Alps.Api.Sisi;

namespace Alps.Api.Examples;

/// <summary>
/// The program of docs/CHECK_AND_SIMULATE.md, complete. Run it with the path of holiday-request.owl (default: in the
/// current folder). The parts between the "// [name]" and "// [/name]" lines are shown in the tutorial; a test checks
/// that they match.
/// </summary>
public static class CheckAndSimulate
{
    public static void Main(string[] args)
    {
        var file = args.Length > 0 ? args[0] : "holiday-request.owl";
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;    // write 5.13, not 5,13, on every computer

        // [load]
        var doc = PassDocument.Load(file);
        foreach (var issue in doc.LoadIssues)
        {
            Console.WriteLine($"{issue.Kind.ToConstantName()} in line {issue.Line}");
        }
        // [/load]

        // [validate]
        foreach (var issue in doc.Validate().Issues)
        {
            Console.WriteLine($"{issue.Severity.ToConstantName()} {issue.Rule}: {issue.Message}");
        }
        // [/validate]

        // [repair]
        const string Duration = "http://www.w3.org/2001/XMLSchema#dayTimeDuration";
        var decide = doc.ElementById<State>("Decide")!;
        Console.WriteLine($"invalid duration: {decide.Value(AlpsTerms.hasSimpleSimDurationMeanValue) ?? "none"}");
        decide.SetValue(AlpsTerms.hasSimpleSimDurationMeanValue, "PT2H30M", Duration);

        var employee = doc.ElementById<SubjectBehavior>("SBD_Employee")!;
        var rejected = employee.CreateState("StayAtWork", StateKind.Do);
        rejected.IsEndState = true;
        employee.CreateTransition("RejectionReceived", doc.ElementById<State>("AwaitAnswer")!, rejected)
            .SetMessage(doc.ElementById<Subject>("Manager")!, doc.ElementById<MessageSpecification>("Rejection")!);
        Console.WriteLine($"findings now: {doc.Validate().Issues.Count}");
        // [/repair]

        // [simulate]
        var model = doc.ProcessModels[0];
        var result = SiSi.Run(model);
        foreach (var subject in result.Subjects)
        {
            Console.WriteLine($"{subject.Name}: {subject.ActiveDuration}");
            Console.WriteLine($"  waiting: {subject.WaitingDuration}");
            foreach (var end in subject.EndStateChances.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                Console.WriteLine($"  ends in {end.Key}: {end.Value * 100:F0} %");
            }
        }
        // [/simulate]

        // [whatif]
        foreach (var duration in new[] { "PT4H", "PT1H", "PT15M" })
        {
            decide.SetValue(AlpsTerms.hasSimpleSimDurationMeanValue, duration, Duration);
            var hours = SiSi.Run(model).Subject("Employee")!.ActiveDuration.MeanHours;
            Console.WriteLine($"Manager decides in {duration}: {hours:F2} hours");
        }
        // [/whatif]

        // [check]
        doc.ElementById<Transition>("ApprovalSent")!.Delete();
        var check = ModelCheck.Run(model);
        foreach (var finding in check.Findings)
        {
            Console.WriteLine($"{finding.Section.ToConstantName()} {finding}");
        }
        Console.WriteLine(check.Advice);
        // [/check]
    }
}

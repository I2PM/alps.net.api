// The conformance suite's files (FORMAT.md in alps.conformance) for a loaded document; a port of
// alps.typescript.api's test/suiteFiles.ts.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Alps.Api.Sisi;

namespace Alps.Api.Tests;

public static class SuiteFiles
{
    /// <summary>What an unreadable file gives.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Unreadable { get; } =
        new[] { new KeyValuePair<string, string>("reading.txt", "unreadable\n") };

    /// <summary>
    /// The suite's files for a loaded document, by relative path, in the order of the TypeScript library's
    /// documentFiles: load-issues.txt, reading.txt, snapshot.txt, validation.txt, then the files of SiSi and the model
    /// check per model, sorted by IRI (sisi/ for one model, else sisi-&lt;id&gt;/).
    /// </summary>
    public static List<KeyValuePair<string, string>> DocumentFiles(PassDocument doc)
    {
        var files = new List<KeyValuePair<string, string>>
        {
            new("load-issues.txt", Text(doc.LoadIssues.Select(i => $"{i.Kind.ToConstantName()} {i.Line} {i.Occurrences} | {OneLine(i.Message)}"))),
            new("reading.txt", Text(Reading(doc))),
            new("snapshot.txt", Text(doc.ProcessModels.SelectMany(Snapshot))),
            new("validation.txt", Text(doc.Validate().Issues.Select(i => $"{i.Severity.ToConstantName()} {i.Rule} {i.ElementIri} | {OneLine(i.Message)}"))),
        };
        var models = doc.ProcessModels.OrderBy(m => m.Iri, StringComparer.Ordinal).ToList();
        foreach (var m in models)
        {
            var folder = models.Count == 1 ? "sisi" : "sisi-" + Regex.Replace(Local(m.Id is { Length: > 0 } id ? id : m.Iri), "[^A-Za-z0-9_-]", "_");
            var result = SiSi.Run(m);
            files.Add(new($"{folder}/subjects.csv", Reports.SubjectsCsv(result)));
            files.Add(new($"{folder}/end-states.csv", Reports.EndStatesCsv(result)));
            files.Add(new($"{folder}/findings.csv", Reports.FindingsCsv(result)));
            files.Add(new($"{folder}/model-check.json", ModelCheck.Run(m).ToJson()));
            // validation.txt above validated the unchanged document already: the model check reuses that result
            files.Add(new($"{folder}/model-check-validated.json", ModelCheck.Run(m, ModelCheckOptions.Defaults().WithValidation()).ToJson()));
        }
        return files;
    }

    public static List<string> Reading(PassDocument doc)
    {
        var out_ = new List<string>();
        foreach (var m in doc.ProcessModels)
        {
            out_.Add($"model {m.Iri}{Label(m)}");
            foreach (var l in m.Layers)
            {
                out_.Add($"  layer {l.Iri} kind={l.Kind.ToConstantName()} priority={Num(l.Priority)} extends={Iris(l.ExtendedLayers)}");
            }
            foreach (var s in m.Subjects)
            {
                out_.Add($"  subject {s.Iri}{Label(s)} kind={s.Kind.ToConstantName()} start={Bool(s.IsStartSubject)} extends={Iri(s.ExtendedSubject)}"
                    + $" max={Num(s.MaximumInstances)}");
                foreach (var b in s.Behaviors)
                {
                    out_.Add($"    behavior {b.Iri} kind={b.Kind.ToConstantName()} initial={Iri(b.InitialState)} ends={Iris(b.EndStates)}");
                    foreach (var st in b.States)
                    {
                        out_.Add($"      state {st.Iri}{Label(st)} kind={st.Kind.ToConstantName()} initial={Bool(st.IsInitialState)} end={Bool(st.IsEndState)}"
                            + $" out={Iris(st.OutgoingTransitions)}");
                    }
                    foreach (var t in b.Transitions)
                    {
                        out_.Add($"      transition {t.Iri} kind={t.Kind.ToConstantName()} alps={t.AlpsType.ToConstantName()} source={Iri(t.Source)} target={Iri(t.Target)}"
                            + $" condition={t.Condition?.Kind.ToConstantName() ?? "-"} message={Iri(t.MessageType)} partner={Iri(t.Partner)}"
                            + $" timeout={t.Timeout ?? "-"}");
                    }
                }
            }
            foreach (var ms in m.MessageSpecifications) out_.Add($"  message {ms.Iri}{Label(ms)}");
            foreach (var x in m.MessageExchanges)
            {
                out_.Add($"  exchange {x.Iri} sender={Iri(x.Sender)} receiver={Iri(x.Receiver)} message={Iri(x.MessageType)}");
            }
        }
        return out_;
    }

    public static List<string> Snapshot(ProcessModel model)
    {
        var snap = model.Snapshot();
        var out_ = new List<string> { $"snapshot {model.Iri} size={snap.Size} start={Iris(snap.StartSubjects)}" };
        foreach (var s in snap.Subjects)
        {
            out_.Add($"  subject {s.Iri} kind={s.Kind.ToConstantName()} base={Iri(s.BaseBehavior)} behaviors={Iris(s.Behaviors)}"
                + $" in={Iris(s.IncomingMessageExchanges)} out={Iris(s.OutgoingMessageExchanges)} refs={Iri(s.ReferencedSubject)}");
            foreach (var b in s.Behaviors)
            {
                out_.Add($"    behavior {b.Iri} initial={Iri(b.InitialState)} ends={Iris(b.EndStates)}"
                    + $" states={b.States.Count} transitions={b.Transitions.Count}");
                foreach (var st in b.States)
                {
                    out_.Add($"      state {st.Iri} containing={Iri(st.ContainingState)} inner={Iris(st.InnerStates)}"
                        + $" initialInner={Iri(st.InitialInnerState)} out={Iris(st.OutgoingTransitions)} in={Iris(st.IncomingTransitions)}");
                }
                foreach (var t in b.Transitions)
                {
                    out_.Add($"      transition {t.Iri} source={Iri(t.Source)} target={Iri(t.Target)} message={Iri(t.MessageType)}"
                        + $" partner={Iri(t.Partner)} exchange={Iri(t.MessageExchange)} duration={t.TimeoutDuration?.ToString() ?? "-"}");
                    if (t.IsSend) out_.Add($"        receives={Iris(snap.MatchingReceives(t))}");
                    if (t.IsReceive) out_.Add($"        sends={Iris(snap.MatchingSends(t))}");
                }
            }
        }
        return out_;
    }

    // ---------------------------------------------------------------- helpers

    private static string Local(string name) => name.Substring(Math.Max(name.LastIndexOf('#'), name.LastIndexOf('/')) + 1);

    private static string Text(IEnumerable<string> lines)
    {
        var list = lines.ToList();
        return list.Count > 0 ? string.Join("\n", list) + "\n" : "";
    }

    private static string OneLine(string s) => s.Replace("\r", " ").Replace("\n", " ");

    private static string Label(PassElement e) => e.Label == null ? "" : $" \"{OneLine(e.Label)}\"";

    private static string Iri(PassElement? e) => e?.Iri ?? "-";

    private static string Iri(ElementSnapshot? e) => e?.Iri ?? "-";

    private static string Iris(IEnumerable<PassElement> list) =>
        "[" + string.Join(",", list.Select(e => e.Iri).OrderBy(i => i, StringComparer.Ordinal)) + "]";

    private static string Iris(IEnumerable<ElementSnapshot> list) =>
        "[" + string.Join(",", list.Select(e => e.Iri).OrderBy(i => i, StringComparer.Ordinal)) + "]";

    private static string Num(int? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static string Bool(bool b) => b ? "true" : "false";
}

// Writes the conformance suite's files (FORMAT.md in alps.conformance) with this library, and runs its editing
// scenarios; a port of alps.typescript.api's test/conformance.ts.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Alps.Api.Tests;

public static class Conformance
{
    private static readonly Dictionary<string, string> Prefixes = new()
    {
        ["pass:"] = "http://www.i2pm.net/standard-pass-ont#",
        ["alps:"] = "http://www.imi.kit.edu/abstract-pass-ont#",
        ["xsd:"] = "http://www.w3.org/2001/XMLSchema#",
        ["rdf:"] = "http://www.w3.org/1999/02/22-rdf-syntax-ns#",
        ["rdfs:"] = "http://www.w3.org/2000/01/rdf-schema#",
        ["owl:"] = "http://www.w3.org/2002/07/owl#",
    };

    /// <summary>
    /// The conformance suite: ALPS_CONFORMANCE, else alps.conformance next to this repository (found by going up from
    /// the test assembly to the folder with Alps.Api.sln, then two levels up). Null if there is none.
    /// </summary>
    public static string? Suite { get; } = FindSuite();

    private static string? FindSuite()
    {
        var candidates = new List<string?> { Environment.GetEnvironmentVariable("ALPS_CONFORMANCE") };
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Alps.Api.sln"))) dir = dir.Parent;
        if (dir != null) candidates.Add(Path.GetFullPath(Path.Combine(dir.FullName, "..", "..", "alps.conformance")));
        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && File.Exists(Path.Combine(c!, "FORMAT.md")));
    }

    /// <summary>The suite's files for one model file, by relative path.</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ModelFiles(string path)
    {
        PassDocument doc;
        try
        {
            doc = PassDocument.Load(path);
        }
        catch (UnreadableDocumentException)
        {
            return SuiteFiles.Unreadable;
        }
        return SuiteFiles.DocumentFiles(doc);
    }

    /// <summary>base.*, ours.* or theirs.* of a merge case; an empty file is an empty document without any statement.</summary>
    public static PassDocument MergeInput(string dir, string name)
    {
        var file = Directory.GetFiles(dir).FirstOrDefault(f => Path.GetFileName(f).StartsWith(name + ".", StringComparison.Ordinal))
            ?? throw new FileNotFoundException($"no {name}.* in {dir}");
        return new FileInfo(file).Length == 0 ? PassDocument.Parse("", new ParseOptions { Format = RdfFormat.NTriples }) : PassDocument.Load(file);
    }

    // ---------------------------------------------------------------- editing scenarios

    public static PassDocument RunScenario(string suite, string scenarioFile)
    {
        var steps = (JArray)JObject.Parse(File.ReadAllText(scenarioFile))["steps"]!;
        PassDocument? doc = null;
        foreach (var token in steps)
        {
            var step = (JObject)token;
            var op = (string)step["op"]!;
            string S(string key) => (string)step[key]!;
            string? Opt(string key) => step[key] == null ? null : (string)step[key]!;
            if (op == "create_document") { doc = PassDocument.Create(S("base")); continue; }
            if (op == "load") { doc = PassDocument.Load(Path.Combine(suite, S("file"))); continue; }
            var d = doc ?? throw new InvalidOperationException($"{op}: no document yet");
            E El<E>(string key) where E : PassElement =>
                (E)(d.ElementById(S(key)) ?? throw new InvalidOperationException($"{op}: no element with ID {S(key)}"));
            PassElement Any(string key) => El<PassElement>(key);
            switch (op)
            {
                case "create_process_model": d.CreateProcessModel(S("id")); break;
                case "create_layer":
                    El<ProcessModel>("in").CreateLayer(S("id"), Opt("kind") is { } lk ? KindNames.Parse<LayerKind>(lk) : LayerKind.Standard);
                    break;
                case "create_subject":
                    El<InteractionContainer>("in").CreateSubject(S("id"), Opt("kind") is { } sk ? KindNames.Parse<SubjectKind>(sk) : SubjectKind.FullySpecified);
                    break;
                case "create_message_specification": El<InteractionContainer>("in").CreateMessageSpecification(S("id")); break;
                case "create_message_exchange":
                    El<InteractionContainer>("in").CreateMessageExchange(S("id"), El<Subject>("sender"), El<Subject>("receiver"), El<MessageSpecification>("message"));
                    break;
                case "create_base_behavior": El<Subject>("subject").CreateBaseBehavior(S("id")); break;
                case "create_behavior": El<Subject>("subject").CreateBehavior(S("id"), KindNames.Parse<BehaviorKind>(S("kind"))); break;
                case "create_state": El<SubjectBehavior>("behavior").CreateState(S("id"), KindNames.Parse<StateKind>(S("kind"))); break;
                case "create_transition":
                    El<SubjectBehavior>("behavior").CreateTransition(S("id"), El<State>("source"), El<State>("target"),
                        Opt("kind") is { } tk ? KindNames.Parse<TransitionKind>(tk) : null);
                    break;
                case "set_priority":
                    var priority = (int)step["value"]!;
                    switch (Any("element"))
                    {
                        case ModelLayer layer: layer.Priority = priority; break;
                        case SubjectBehavior behavior: behavior.Priority = priority; break;
                        case Transition transition: transition.Priority = priority; break;
                        default: throw new InvalidOperationException($"{op}: {S("element")} is no layer, behavior or transition");
                    }
                    break;
                case "set_start_subject": El<Subject>("element").IsStartSubject = (bool)step["value"]!; break;
                case "set_maximum_instances": El<Subject>("element").MaximumInstances = (int)step["value"]!; break;
                case "set_extended_subject": El<Subject>("element").ExtendedSubject = El<Subject>("target"); break;
                case "set_referenced_subject": El<Subject>("element").ReferencedSubject = El<Subject>("target"); break;
                case "set_initial_state": El<State>("element").IsInitialState = (bool)step["value"]!; break;
                case "set_end_state": El<State>("element").IsEndState = (bool)step["value"]!; break;
                case "set_source": El<Transition>("element").Source = El<State>("target"); break;
                case "set_target": El<Transition>("element").Target = El<State>("target"); break;
                case "set_message": El<Transition>("transition").SetMessage(El<Subject>("partner"), El<MessageSpecification>("message")); break;
                case "set_timeout": El<Transition>("transition").SetTimeout(S("duration")); break;
                case "set_sender": El<MessageExchange>("element").Sender = El<Subject>("target"); break;
                case "set_receiver": El<MessageExchange>("element").Receiver = El<Subject>("target"); break;
                case "set_message_type": El<MessageExchange>("element").MessageType = El<MessageSpecification>("target"); break;
                case "set_id": Any("element").Id = S("value"); break;
                case "set_label": Any("element").SetLabel(S("text"), Opt("language") ?? ""); break;
                case "set_comment": Any("element").Comment = S("text"); break;
                case "set_value":
                    Any("element").SetValue(Expand(S("property")), S("value"), Opt("datatype") is { } dt ? Expand(dt) : null);
                    break;
                case "add_related": Any("element").AddRelated(Expand(S("property")), Any("target")); break;
                case "remove_related": Any("element").RemoveRelated(Expand(S("property")), Any("target")); break;
                case "add_type": Any("element").AddType(Expand(S("type"))); break;
                case "remove_type": Any("element").RemoveType(Expand(S("type"))); break;
                case "delete": Any("element").Delete(); break;
                default: throw new InvalidOperationException($"unknown operation {op}");
            }
        }
        return doc ?? throw new InvalidOperationException("The scenario has no steps");
    }

    private static string Expand(string text)
    {
        foreach (var p in Prefixes)
        {
            if (text.StartsWith(p.Key, StringComparison.Ordinal)) return p.Value + text.Substring(p.Key.Length);
        }
        return text;
    }

    /// <summary>The statements of an N-Triples text, as canonical strings (scenarios create no blank nodes), parsed with dotNetRDF.</summary>
    public static HashSet<string> Statements(string text)
    {
        var g = new VDS.RDF.Graph();
        new VDS.RDF.Parsing.NTriplesParser(VDS.RDF.Parsing.NTriplesSyntax.Rdf11).Load(g, new StringReader(text));
        string Term(VDS.RDF.INode n) => n switch
        {
            VDS.RDF.IUriNode u => u.Uri.OriginalString,
            VDS.RDF.ILiteralNode l => Newtonsoft.Json.JsonConvert.SerializeObject(new[] { l.Value, l.Language ?? "", l.DataType?.OriginalString ?? "" }),
            _ => n.ToString()!,
        };
        return new HashSet<string>(g.Triples.Select(t => $"{Term(t.Subject)} {Term(t.Predicate)} {Term(t.Object)}"), StringComparer.Ordinal);
    }
}

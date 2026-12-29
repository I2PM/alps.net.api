using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace Alps.Api.Sisi
{
    /// <summary>One SiSi run over a process model: sets up the subjects, recalculates them until all times are known, reports.</summary>
    internal sealed class Simulation
    {
        /// <summary>How many earlier messages to the same subject are tried when looking for the one a message answers.</summary>
        public const int MaximumResponseContextSkips = 5;
        /// <summary>How many steps one path may have; the calculation follows a path recursively.</summary>
        public const int MaximumPathLength = 500;
        private const double NanosPerDay = 24.0 * 60 * 60 * 1_000_000_000;

        public bool ErrorReportRun;
        /// <summary>The findings, each once (the first time it is found decides its section).</summary>
        private readonly OrderedMap<(Severity, string, string, string), Finding> findings = new OrderedMap<(Severity, string, string, string), Finding>();
        /// <summary>The section findings go to: the phase of the run.</summary>
        private Section section = Section.Construction;
        /// <summary>How often the subjects were worked through to determine the times (for the log).</summary>
        private int iterations;
        private readonly OrderedMap<string, SubjectRun> internalSubjects = new OrderedMap<string, SubjectRun>(StringComparer.Ordinal);
        private readonly OrderedMap<string, SubjectRun> interfaceSubjects = new OrderedMap<string, SubjectRun>(StringComparer.Ordinal);
        private readonly List<SubjectRun> macroRuns = new List<SubjectRun>();
        private readonly Dictionary<string, MacroRun> macros = new Dictionary<string, MacroRun>(StringComparer.Ordinal);
        private readonly HashSet<string> macrosInProgress = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Distribution> transmissionTimes = new Dictionary<string, Distribution>(StringComparer.Ordinal);
        private readonly Dictionary<string, SubjectRun> runsByBehavior = new Dictionary<string, SubjectRun>(StringComparer.Ordinal);
        private readonly Func<string, string?> labelOf;
        private readonly OrderedMap<string, MessageCategory> messageCategories = new OrderedMap<string, MessageCategory>(StringComparer.Ordinal);
        private readonly ProcessSnapshot model;
        /// <summary>The steps of all paths built so far.</summary>
        private int pathSteps;
        /// <summary>While a macro is set up: the length of the path to the state calling it.</summary>
        public int CallerPathLength;

        /// <summary>Thrown while building a behavior's paths when they exceed the limits.</summary>
        public sealed class TooManyPathsException : Exception
        {
            public TooManyPathsException(string limit) : base(limit)
            {
            }
        }

        private sealed class MessageCategory
        {
            public MessageCategory(string name) => Name = name;

            public string Name { get; }

            public int Count;

            public readonly Distribution Time = Distribution.KnownZero();
        }

        public Simulation(ProcessSnapshot model, SiSiSettings settings, Func<string, string?>? labelOf = null)
        {
            this.model = model;
            Settings = settings;
            this.labelOf = labelOf ?? (_ => null);
        }

        public SiSiSettings Settings { get; }

        /// <summary>
        /// SiSi's category key of an element, "element type|category name": the ALPS exporter types a categorized
        /// element with a class of the model named &lt;ElementType&gt;_Category_&lt;ID&gt;, labelled with the category's name.
        /// </summary>
        public string CategoryKeyOf(ElementSnapshot e)
        {
            foreach (var typeIri in e.TypeIris.OrderBy(t => t, StringComparer.Ordinal))
            {
                var local = typeIri.Substring(Math.Max(typeIri.LastIndexOf('#'), typeIri.LastIndexOf('/')) + 1);
                var i = local.IndexOf("_Category_", StringComparison.Ordinal);
                if (i > 0)
                {
                    var label = labelOf(typeIri);
                    var name = label ?? local.Substring(i + "_Category_".Length);
                    return local.Substring(0, i) + "|" + JavaMath.Trim(name);
                }
            }
            return "";
        }

        public static string CategoryName(string key)
        {
            var i = key.IndexOf('|');
            return i < 0 ? "" : key.Substring(i + 1);
        }

        /// <summary>Category times grouped by category name: total, and do, send and receive states (as SiSi groups them).</summary>
        public static IReadOnlyList<CategoryTime> GroupCategoryTimes(OrderedMap<string, Distribution> byKey)
        {
            var groups = new OrderedMap<string, Distribution[]>(StringComparer.Ordinal);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in byKey.Entries) AddCategoryTime(groups, names, entry.Key, entry.Value);
            return ToCategoryTimes(groups, names);
        }

        private static IReadOnlyList<CategoryTime> ToCategoryTimes(OrderedMap<string, Distribution[]> groups, Dictionary<string, string> names) =>
            ReadOnly.List(groups.Entries.Select(e => new CategoryTime(names[e.Key], e.Value[0].ToStats(), e.Value[1].ToStats(),
                e.Value[2].ToStats(), e.Value[3].ToStats())));

        private static void AddCategoryTime(OrderedMap<string, Distribution[]> groups, Dictionary<string, string> names, string key,
            Distribution time)
        {
            var i = key.IndexOf('|');
            if (i < 0) return;
            var elementType = key.Substring(0, i);
            var name = JavaMath.Trim(key.Substring(i + 1));
            var groupKey = JavaMath.Lower(name);
            var g = groups.GetOrAdd(groupKey, () => new[] { Distribution.KnownZero(), Distribution.KnownZero(), Distribution.KnownZero(), Distribution.KnownZero() });
            if (!names.ContainsKey(groupKey)) names[groupKey] = name;
            g[0].Add(time);
            if (elementType == "DoState") g[1].Add(time);
            else if (elementType == "SendState") g[2].Add(time);
            else if (elementType == "ReceiveState") g[3].Add(time);
        }

        public SimulationResult Run()
        {
            foreach (var m in model.MessageSpecifications) ReadTransmissionTime(m);
            // create all runs first, so subjects can find the subjects extending them
            var runs = new OrderedMap<SubjectSnapshot, SubjectRun>();
            foreach (var s in model.Subjects)
            {
                var name = Names.NameOf(s);
                var behavior = s.BaseBehavior ?? (s.Behaviors.Count > 0 ? s.Behaviors[0] : null);
                var isInterface = s.Kind == SubjectKind.Interface || s.Kind == SubjectKind.Group;
                runs.Set(s, new SubjectRun(name, s.Iri, s, isInterface ? null : behavior, isInterface, this));
            }
            foreach (var entry in runs.Entries)
            {
                var extended = entry.Key.ExtendedSubject;
                if (extended != null && runs.ContainsKey(extended)) runs.Get(extended)!.ExtendingSubjects.Add(entry.Value);
            }

            var order = new List<SubjectRun>();
            foreach (var run in runs.Values)
            {
                if (run.IsInterface)
                {
                    run.InitializeInterface();
                    Register(interfaceSubjects, run);
                }
                else
                {
                    MacroRun? asMacro = null;
                    if (run.Behavior != null) macros.TryGetValue(run.Behavior.Iri, out asMacro);
                    if (asMacro != null)
                    {
                        // the behavior already ran as a called macro: use that run for the subject too
                        Register(internalSubjects, asMacro);
                        order.Add(asMacro);
                        continue;
                    }
                    run.InitializeSubject();
                    Register(internalSubjects, run);
                    order.Add(run);
                    if (run.Behavior != null) runsByBehavior[run.Behavior.Iri] = run;
                }
            }
            section = Section.Additional;
            ReportGuardBehaviors(order);
            Reiterate();
            var results = ReadOnly.List(order.Select(run => run.Result()));
            var result = new SimulationResult(results, ReadOnly.List(findings.Values), ValueStreamSummary(results), Settings);
            var log = AlpsLogging.Logger(typeof(SiSi));
            if (log.IsEnabled(LogLevel.Debug))
            {
                foreach (var s in results)
                {
                    log.LogDebug("SiSi subject {Subject}: path tree of {Size} nodes, {Depth} deep; active duration {ActiveDuration};"
                        + " end-state chances add up to {Sum}", s.Name, s.PathTreeSize, s.PathTreeDepth, s.ActiveDuration.ToString(),
                        JavaMath.DoubleToString(s.SumOfEndStateChances));
                }
                foreach (var f in result.Findings) log.LogDebug("SiSi finding {Section} {Finding}", f.Section.ToConstantName(), f.ToString());
            }
            log.LogDebug("SiSi worked through the subjects {Iterations} time(s) to determine the times", iterations);
            return result;
        }

        private void ReportGuardBehaviors(List<SubjectRun> subjects)
        {
            var guardFound = false;
            foreach (var s in subjects)
            {
                if (s.Subject == null) continue;
                if (s.Subject.Kind == SubjectKind.GuardExtension)
                {
                    guardFound = true;
                    s.Finding(Severity.Note, null, $"Note: {s.Name} is a guard behavior. Its runtime (once it is"
                        + " triggered) is listed separately, but it is not part of the runtime of the guarded subject.");
                }
                else if (s.Subject.Kind == SubjectKind.Extension)
                {
                    s.Finding(Severity.Note, null, $"Note: {s.Name} is an extension behavior. It is checked from all its"
                        + " entry points (state extensions with outgoing transitions), but its runtime is not"
                        + " meaningful. For a simulation, change the base behavior instead.");
                }
                if (s.Subject.Kind == SubjectKind.GuardExtension) continue;
                foreach (var b in s.Subject.Behaviors)
                {
                    // guards of a guard extension are reported there, even if the extended subject lists them too
                    if (b.Kind != BehaviorKind.Guard || !ReferenceEquals(b.Subject, s.Subject)) continue;
                    guardFound = true;
                    s.Finding(Severity.Note, null, $"Note: {Names.NameOf(b)} is a guard behavior of {s.Name}. Its runtime is not"
                        + " part of the runtime of the subject.");
                }
            }
            if (guardFound)
            {
                Report(Severity.Warning, "", "", "Warning: the model contains guard behaviors (interrupts"
                    + " at an unknown point in time). SimpleSim does not consider them in the runtimes -"
                    + " with guards the calculated runtimes are debatable.");
            }
        }

        private void Register(OrderedMap<string, SubjectRun> into, SubjectRun run)
        {
            if (into.ContainsKey(run.Name))
            {
                Report(Severity.Warning, run.Name, run.Iri, $"The subject name \"{run.Name}\" seems to exist"
                    + " multiple times within your model.  This does cause problems for model check and simulation.");
                return;
            }
            into.Set(run.Name, run);
        }

        private void Reiterate()
        {
            var internal_ = internalSubjects.Values.Concat(macroRuns).ToList();
            var numberOfSubjects = internalSubjects.Count + interfaceSubjects.Count;
            var allKnown = false;
            for (var i = 0; i < numberOfSubjects + 4; i++)
            {
                iterations = i + 1;
                allKnown = true;
                foreach (var s in internal_)
                {
                    if (!s.AllResponsePathsKnown())
                    {
                        allKnown = false;
                        s.TryToCalculateAllResponsePaths();
                    }
                    if (!s.AllFirstSendPathsKnown())
                    {
                        allKnown = false;
                        s.TryToCalculateAllFirstSendPaths();
                    }
                    if (i == 1 && s.Root != null) s.Root.SetPathsWithTriggerUsedToUnknown();
                    if (!s.AllTriggerPathsKnown())
                    {
                        s.RuntimeClear = false;
                        allKnown = false;
                        s.TryToCalculateAllTriggerPaths(null);
                    }
                    if (!s.ActiveDurationKnown() || !s.WaitingUntilActivation.Known)
                    {
                        allKnown = false;
                        s.TryToCalculateAllPaths();
                    }
                }
                if (allKnown) break;
            }
            ErrorReportRun = true;
            foreach (var s in internal_)
            {
                s.CheckAllStatesAndTransitionsInAPath();
                if (!allKnown)
                {
                    if (!s.AllResponsePathsKnown())
                    {
                        s.TryToCalculateAllResponsePaths();
                        if (!s.AllFirstSendPathsKnown()) allKnown = false;
                    }
                    if (!s.AllFirstSendPathsKnown())
                    {
                        allKnown = false;
                        s.TryToCalculateAllFirstSendPaths();
                    }
                    if (!s.AllTriggerPathsKnown())
                    {
                        allKnown = false;
                        s.TryToCalculateAllTriggerPaths(null);
                    }
                    if (!s.ActiveDurationKnown() || !s.WaitingUntilActivation.Known)
                    {
                        allKnown = false;
                        s.TryToCalculateAllPaths();
                    }
                    if (allKnown) break;
                }
            }
            section = Section.RuntimeChance;
            foreach (var s in internal_) s.CalculateActiveDuration();
            ErrorReportRun = false;
        }

        private void ReadTransmissionTime(MessageSpecificationSnapshot m)
        {
            var d = SimpleSimData.TransmissionDuration(m, Settings.SigmasForMinMax);
            var name = Names.NameOf(m);
            if (!transmissionTimes.TryGetValue(name, out var existing))
            {
                transmissionTimes[name] = d;
                var key = CategoryKeyOf(m);
                if (key != "")
                {
                    var category = CategoryName(key);
                    var group = messageCategories.GetOrAdd(JavaMath.Lower(category), () => new MessageCategory(category));
                    group.Time.Add(d);
                    group.Count += 1;
                }
            }
            else if (existing.Mean != d.Mean || existing.StandardDeviation != d.StandardDeviation
                || existing.Min != d.Min || existing.Max != d.Max)
            {
                Report(Severity.Warning, "", m.Iri, $"Warning: the message label > {name} < exists several"
                    + " times with different transmission times. SimpleSim uses the time of the first one"
                    + " found for all of them. Rename the messages to distinguish them.");
            }
        }

        private ValueStreamSummary ValueStreamSummary(IReadOnlyList<SubjectResult> results)
        {
            double mean = 0.0, min = 0.0, max = 0.0, convIn = 0.0, convEx = 0.0, infoIn = 0.0, infoEx = 0.0;
            foreach (var m in model.MessageSpecifications)
            {
                var d = SimpleSimData.TransmissionDuration(m, Settings.SigmasForMinMax);
                mean += d.Mean;
                min += d.Min;
                max += d.Max;
                var vsmType = JavaMath.Trim(m.Value(SimpleSimData.VsmMessageType) ?? "");
                if (vsmType == "Conveyance Time (internal)") convIn += d.Mean;
                else if (vsmType == "Conveyance Time (external)") convEx += d.Mean;
                else if (vsmType == "Information Flow (internal)") infoIn += d.Mean;
                else if (vsmType == "Information Flow (external)") infoEx += d.Mean;
            }
            var main = Distribution.KnownZero();
            var secondary = Distribution.KnownZero();
            var waiting = Distribution.KnownZero();
            foreach (var r in results)
            {
                if (!r.Simulated) continue;
                AddSums(main, r.VsmMainProcessing);
                AddSums(secondary, r.VsmSecondaryProcessing);
                AddSums(waiting, r.VsmWaiting);
            }
            var process = new OrderedMap<string, Distribution[]>(StringComparer.Ordinal);
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var run in internalSubjects.Values)
            {
                if (run.Root == null || !run.RootValid) continue;
                foreach (var entry in run.Root.CategoryDurations.Entries) AddCategoryTime(process, names, entry.Key, entry.Value);
            }
            var processCategories = ToCategoryTimes(process, names);
            var categories = ReadOnly.List(messageCategories.Values.Select(g => new MessageCategoryTime(g.Name, g.Count, g.Time.ToStats())));
            var transmission = Distribution.KnownZero();
            transmission.Mean = mean;
            transmission.Min = min;
            transmission.Max = max;
            return new ValueStreamSummary(transmission.ToStats(), TimeStats.Nanos(convIn), TimeStats.Nanos(convEx), TimeStats.Nanos(infoIn),
                TimeStats.Nanos(infoEx), main.ToStats(), secondary.ToStats(), waiting.ToStats(), categories, processCategories);
        }

        /// <summary>Adds mean, min and max (SiSi adds up the subjects' values without a deviation).</summary>
        private static void AddSums(Distribution total, TimeStats t)
        {
            total.Mean += t.MeanNanos / NanosPerDay;
            total.Min += t.MinNanos / NanosPerDay;
            total.Max += t.MaxNanos / NanosPerDay;
        }

        /// <summary>Counts a step of a path, <paramref name="length"/> steps from its start.</summary>
        public void CountPathStep(int length)
        {
            if (length > MaximumPathLength)
            {
                throw new TooManyPathsException(FormattableString.Invariant($"a path has more than {MaximumPathLength} steps"));
            }
            if (pathSteps >= Settings.MaxPathSteps)
            {
                throw new TooManyPathsException(FormattableString.Invariant(
                    $"the paths of the model have more than {Settings.MaxPathSteps} steps in total"));
            }
            pathSteps++;
        }

        public Distribution? TransmissionTime(string messageName) => transmissionTimes.TryGetValue(messageName, out var d) ? d : null;

        public SubjectRun? Subject(string name) => internalSubjects.Get(name) ?? interfaceSubjects.Get(name);

        /// <summary>Records a finding in the current section, unless the same finding was recorded before.</summary>
        public void Report(Severity severity, string subject, string elementIri, string message)
        {
            var key = (severity, subject, elementIri, message);
            if (!findings.ContainsKey(key)) findings.Set(key, new Finding(section, severity, subject, elementIri, message));
        }

        /// <summary>The run of a macro behavior, set up once; null for a macro that (indirectly) calls itself.</summary>
        public SubjectRun? Macro(SubjectBehaviorSnapshot macro, SubjectRun caller, StateSnapshot callingState, int pathLength)
        {
            if (macros.TryGetValue(macro.Iri, out var done)) return done;
            if (runsByBehavior.TryGetValue(macro.Iri, out var ofSubject) && ofSubject.Root != null) return ofSubject;
            if (macrosInProgress.Contains(macro.Iri))
            {
                caller.Finding(Severity.Warning, callingState, Names.DescribeState(callingState) + " - the macro "
                    + macro.Name + " calls itself; its time is not counted again");
                return null;
            }
            macrosInProgress.Add(macro.Iri);
            var run = new MacroRun(macro, this);
            var outer = CallerPathLength;
            CallerPathLength = pathLength;
            run.InitializeSubject();
            CallerPathLength = outer;
            macrosInProgress.Remove(macro.Iri);
            macros[macro.Iri] = run;
            macroRuns.Add(run);
            return run;
        }
    }
}

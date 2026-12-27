using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Alps.Api.Sisi
{
    /// <summary>Settings of a SiSi run, with the defaults of the Visio add-in. Immutable: the <c>With...</c> methods return changed copies.</summary>
    public sealed class SiSiSettings : IEquatable<SiSiSettings>
    {
        /// <summary>The default of <see cref="MaxPathSteps"/>; the largest real models known need about 16,000 at depth 5.</summary>
        public const int DefaultMaxPathSteps = 200_000;

        private SiSiSettings(int maxRecursionDepth, double sigmasForMinMax, bool useAbsoluteMinMax, double warningLevelForPathChances,
            int maxPathSteps)
        {
            MaxRecursionDepth = maxRecursionDepth;
            SigmasForMinMax = sigmasForMinMax;
            UseAbsoluteMinMax = useAbsoluteMinMax;
            WarningLevelForPathChances = warningLevelForPathChances;
            MaxPathSteps = maxPathSteps;
        }

        /// <summary>The add-in's defaults: recursion depth 3, 6 sigmas, absolute min/max, warning below 90%.</summary>
        public static SiSiSettings Defaults() => new SiSiSettings(3, 6, true, 0.9, DefaultMaxPathSteps);

        /// <summary>
        /// The settings of the Visio add-in's Model Check button: depth 2, 1 sigma, absolute min/max, warning below 90%.
        /// Its times are not meant to be read, only its findings (see <see cref="ModelCheck"/>).
        /// </summary>
        public static SiSiSettings ModelCheck() => new SiSiSettings(2, 1, true, 0.9, DefaultMaxPathSteps);

        /// <summary>How often one state may occur on one path before the path is cut off (loops).</summary>
        public int MaxRecursionDepth { get; }

        /// <summary>Without min or max, they are mean -/+ this many standard deviations.</summary>
        public double SigmasForMinMax { get; }

        /// <summary>Min and max of a state are those of its shortest and longest path, instead of chance-weighted averages.</summary>
        public bool UseAbsoluteMinMax { get; }

        /// <summary>Report a subject whose chances to reach an end state add up to less.</summary>
        public double WarningLevelForPathChances { get; }

        /// <summary>
        /// How many steps (states as visited on one path) all paths of a run may have together. Their number can double
        /// with every choice, so without a limit a small model could use up the memory; a behavior beyond the limit is
        /// reported and not simulated.
        /// </summary>
        public int MaxPathSteps { get; }

        /// <summary>These settings with another recursion depth.</summary>
        public SiSiSettings WithMaxRecursionDepth(int depth) =>
            new SiSiSettings(depth, SigmasForMinMax, UseAbsoluteMinMax, WarningLevelForPathChances, MaxPathSteps);

        /// <summary>These settings with absolute (true) or chance-weighted (false) min/max.</summary>
        public SiSiSettings WithAbsoluteMinMax(bool absolute) =>
            new SiSiSettings(MaxRecursionDepth, SigmasForMinMax, absolute, WarningLevelForPathChances, MaxPathSteps);

        /// <summary>These settings with another number of standard deviations for missing min and max.</summary>
        public SiSiSettings WithSigmasForMinMax(double sigmas) =>
            new SiSiSettings(MaxRecursionDepth, sigmas, UseAbsoluteMinMax, WarningLevelForPathChances, MaxPathSteps);

        /// <summary>These settings with another warning level for the sum of the end state chances.</summary>
        public SiSiSettings WithWarningLevelForPathChances(double level) =>
            new SiSiSettings(MaxRecursionDepth, SigmasForMinMax, UseAbsoluteMinMax, level, MaxPathSteps);

        /// <summary>These settings with another limit of path steps; more need more memory (roughly 1 GB per million).</summary>
        public SiSiSettings WithMaxPathSteps(int steps) =>
            new SiSiSettings(MaxRecursionDepth, SigmasForMinMax, UseAbsoluteMinMax, WarningLevelForPathChances, steps);

        /// <summary>Settings are equal when all their values are.</summary>
        public bool Equals(SiSiSettings? other) => other is not null && other.MaxRecursionDepth == MaxRecursionDepth
            && other.SigmasForMinMax.Equals(SigmasForMinMax) && other.UseAbsoluteMinMax == UseAbsoluteMinMax
            && other.WarningLevelForPathChances.Equals(WarningLevelForPathChances) && other.MaxPathSteps == MaxPathSteps;

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as SiSiSettings);

        /// <inheritdoc />
        public override int GetHashCode() => MaxRecursionDepth * 31 + SigmasForMinMax.GetHashCode();

        /// <summary>A description of the settings.</summary>
        public override string ToString() => $"SiSiSettings[maxRecursionDepth={MaxRecursionDepth}, sigmasForMinMax={JavaMath.DoubleToString(SigmasForMinMax)},"
            + $" useAbsoluteMinMax={(UseAbsoluteMinMax ? "true" : "false")}, warningLevelForPathChances={JavaMath.DoubleToString(WarningLevelForPathChances)},"
            + $" maxPathSteps={MaxPathSteps.ToString(CultureInfo.InvariantCulture)}]";
    }

    /// <summary>
    /// A simulated time: mean, standard deviation, minimum and maximum, and whether SiSi could determine it fully
    /// (<see cref="Known"/> is false while a part, such as the waiting time for an answer, is still unknown). The values
    /// are kept in nanoseconds, as in the Java port, so all ports report the same numbers.
    /// </summary>
    public sealed class TimeStats : IEquatable<TimeStats>
    {
        private const double NanosPerDay = 24.0 * 60 * 60 * 1_000_000_000;

        /// <summary>No time, known.</summary>
        public static readonly TimeStats Zero = new TimeStats(0, 0, 0, 0, true);

        /// <summary>A time from its values in nanoseconds.</summary>
        public TimeStats(long meanNanos, long standardDeviationNanos, long minNanos, long maxNanos, bool known)
        {
            MeanNanos = meanNanos;
            StandardDeviationNanos = standardDeviationNanos;
            MinNanos = minNanos;
            MaxNanos = maxNanos;
            Known = known;
        }

        internal static TimeStats FromDays(double mean, double sd, double min, double max, bool known) =>
            new TimeStats(Nanos(mean), Nanos(sd), Nanos(min), Nanos(max), known);

        internal static long Nanos(double days) => JavaMath.Round(days * NanosPerDay);

        /// <summary>The expected time in nanoseconds.</summary>
        public long MeanNanos { get; }

        /// <summary>Its spread in nanoseconds.</summary>
        public long StandardDeviationNanos { get; }

        /// <summary>The shortest time in nanoseconds (with absolute min/max: the shortest path).</summary>
        public long MinNanos { get; }

        /// <summary>The longest time in nanoseconds.</summary>
        public long MaxNanos { get; }

        /// <summary>Whether all parts of the time are known.</summary>
        public bool Known { get; }

        /// <summary>The mean in hours, as a number (convenient for reports and comparisons).</summary>
        public double MeanHours => MeanNanos / 3_600_000_000_000d;

        /// <summary>The mean in milliseconds.</summary>
        public double MeanMilliseconds => MeanNanos / 1_000_000d;

        /// <summary>The mean as a TimeSpan (to 100 ns).</summary>
        public TimeSpan Mean => TimeSpan.FromTicks(MeanNanos / 100);

        /// <summary>Like SiSi's hour format: hours and minutes, e.g. <c>26:05 h</c>.</summary>
        public static string FormatHours(long nanoseconds)
        {
            var minutes = JavaMath.Round(nanoseconds / 60_000_000_000d);
            var hours = minutes / 60; // truncates toward zero, as in Java
            return hours.ToString(CultureInfo.InvariantCulture) + ":"
                + Math.Abs(minutes - hours * 60).ToString(CultureInfo.InvariantCulture).PadLeft(2, '0') + " h";
        }

        /// <summary>Times are equal when all their values are.</summary>
        public bool Equals(TimeStats? other) => other is not null && other.MeanNanos == MeanNanos
            && other.StandardDeviationNanos == StandardDeviationNanos && other.MinNanos == MinNanos
            && other.MaxNanos == MaxNanos && other.Known == Known;

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as TimeStats);

        /// <inheritdoc />
        public override int GetHashCode() => MeanNanos.GetHashCode() * 31 + MaxNanos.GetHashCode();

        /// <summary><c>mean 2:30 h, sd 0:00 h, min 2:30 h, max 2:30 h</c>, with <c>(not fully known)</c> if it is not.</summary>
        public override string ToString() => $"mean {FormatHours(MeanNanos)}, sd {FormatHours(StandardDeviationNanos)},"
            + $" min {FormatHours(MinNanos)}, max {FormatHours(MaxNanos)}" + (Known ? "" : " (not fully known)");
    }

    /// <summary>Simulated costs per execution, in the currency of the model.</summary>
    public sealed class CostStats
    {
        /// <summary>No costs.</summary>
        public static readonly CostStats Zero = new CostStats(0, 0, 0, 0);

        /// <summary>Costs from their values.</summary>
        public CostStats(double mean, double standardDeviation, double min, double max)
        {
            Mean = mean;
            StandardDeviation = standardDeviation;
            Min = min;
            Max = max;
        }

        /// <summary>The expected costs.</summary>
        public double Mean { get; }

        /// <summary>Their spread.</summary>
        public double StandardDeviation { get; }

        /// <summary>The lowest costs.</summary>
        public double Min { get; }

        /// <summary>The highest costs.</summary>
        public double Max { get; }
    }

    /// <summary>The simulated time spent in states of one element category, in total and by kind of state.</summary>
    public sealed class CategoryTime
    {
        internal CategoryTime(string name, TimeStats total, TimeStats doStates, TimeStats sendStates, TimeStats receiveStates)
        {
            Name = name;
            Total = total;
            DoStates = doStates;
            SendStates = sendStates;
            ReceiveStates = receiveStates;
        }

        /// <summary>The category's name.</summary>
        public string Name { get; }

        /// <summary>The time in all states of the category.</summary>
        public TimeStats Total { get; }

        /// <summary>The time in its do states.</summary>
        public TimeStats DoStates { get; }

        /// <summary>The time in its send states.</summary>
        public TimeStats SendStates { get; }

        /// <summary>The time in its receive states.</summary>
        public TimeStats ReceiveStates { get; }
    }

    /// <summary>How serious a finding of SiSi is. The constant names (<see cref="KindNames.ToConstantName"/>) are NOTE, WARNING and ERROR.</summary>
    public enum Severity
    {
        /// <summary>A hint.</summary>
        Note,
        /// <summary>Probably a modelling mistake.</summary>
        Warning,
        /// <summary>The model is broken.</summary>
        Error,
    }

    /// <summary>
    /// The sections of the Visio add-in's model check report, in the order of a run. Construction problems come first
    /// and should be fixed first: the findings of the later sections are often consequences of them. The constant names
    /// are CONSTRUCTION, ADDITIONAL and RUNTIME_CHANCE.
    /// </summary>
    public enum Section
    {
        /// <summary>Found while setting up the subjects and building their paths: the structure of the model is broken.</summary>
        Construction,
        /// <summary>Found while working out the communication between the subjects (responses, triggers, guards).</summary>
        Additional,
        /// <summary>Found while calculating each subject's runtime: chances of paths and end states.</summary>
        RuntimeChance,
    }

    /// <summary>One finding of SiSi's model check, as the Visio add-in reports it while building the paths.</summary>
    public sealed class Finding : IEquatable<Finding>
    {
        internal Finding(Section section, Severity severity, string subject, string elementIri, string message)
        {
            Section = section;
            Severity = severity;
            Subject = subject;
            ElementIri = elementIri;
            Message = message;
        }

        /// <summary>Where the Visio add-in lists it: the phase of the run in which SiSi found it.</summary>
        public Section Section { get; }

        /// <summary>How serious it is.</summary>
        public Severity Severity { get; }

        /// <summary>The subject whose behavior the finding is in (its name), or empty.</summary>
        public string Subject { get; }

        /// <summary>The element it is about, or empty.</summary>
        public string ElementIri { get; }

        /// <summary>What was found.</summary>
        public string Message { get; }

        /// <summary>Findings are equal when all their parts are.</summary>
        public bool Equals(Finding? other) => other is not null && other.Section == Section && other.Severity == Severity
            && other.Subject == Subject && other.ElementIri == ElementIri && other.Message == Message;

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as Finding);

        /// <inheritdoc />
        public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Message) * 31 + (int)Severity;

        /// <summary><c>SEVERITY [subject] message</c>.</summary>
        public override string ToString() => $"{Severity.ToConstantName()} [{Subject}] {Message}";
    }

    /// <summary>What SiSi computed for one subject (what the add-in writes into the subject shape and its Excel report).</summary>
    public sealed class SubjectResult
    {
        internal SubjectResult(string name, string iri, bool simulated, TimeStats activeDuration, TimeStats waitingDuration,
            TimeStats waitingUntilActivation, TimeStats billedDuration, CostStats costs, TimeStats vsmMainProcessing,
            TimeStats vsmSecondaryProcessing, TimeStats vsmWaiting, string category, IReadOnlyList<CategoryTime> categoryTimes,
            IReadOnlyDictionary<string, string> vsmProperties, bool responsePathsKnown, bool firstSendPathsKnown,
            IReadOnlyDictionary<string, double> endStateChances, double sumOfEndStateChances, int pathTreeSize, int pathTreeDepth)
        {
            Name = name;
            Iri = iri;
            Simulated = simulated;
            ActiveDuration = activeDuration;
            WaitingDuration = waitingDuration;
            WaitingUntilActivation = waitingUntilActivation;
            BilledDuration = billedDuration;
            Costs = costs;
            VsmMainProcessing = vsmMainProcessing;
            VsmSecondaryProcessing = vsmSecondaryProcessing;
            VsmWaiting = vsmWaiting;
            Category = category;
            CategoryTimes = categoryTimes;
            VsmProperties = vsmProperties;
            ResponsePathsKnown = responsePathsKnown;
            FirstSendPathsKnown = firstSendPathsKnown;
            EndStateChances = endStateChances;
            SumOfEndStateChances = sumOfEndStateChances;
            PathTreeSize = pathTreeSize;
            PathTreeDepth = pathTreeDepth;
        }

        /// <summary>SiSi's name of the subject: its label (whitespace collapsed), else its ID.</summary>
        public string Name { get; }

        /// <summary>The subject's IRI.</summary>
        public string Iri { get; }

        /// <summary>Whether a path tree could be built (a start state exists and a path ends).</summary>
        public bool Simulated { get; }

        /// <summary>The time of one run of the subject's behavior, including waiting for messages.</summary>
        public TimeStats ActiveDuration { get; }

        /// <summary>The part of it spent waiting for messages (inactive time).</summary>
        public TimeStats WaitingDuration { get; }

        /// <summary>For a subject that starts by receiving: the time until its first message arrives.</summary>
        public TimeStats WaitingUntilActivation { get; }

        /// <summary>The billed time.</summary>
        public TimeStats BilledDuration { get; }

        /// <summary>The costs per execution.</summary>
        public CostStats Costs { get; }

        /// <summary>The value stream (VSM) main processing time.</summary>
        public TimeStats VsmMainProcessing { get; }

        /// <summary>The VSM secondary processing time.</summary>
        public TimeStats VsmSecondaryProcessing { get; }

        /// <summary>The VSM internal waiting time.</summary>
        public TimeStats VsmWaiting { get; }

        /// <summary>The subject's element category, or empty.</summary>
        public string Category { get; }

        /// <summary>The times per element category of the subject's states.</summary>
        public IReadOnlyList<CategoryTime> CategoryTimes { get; }

        /// <summary>The subject's VSM values (subjectType, qualityRate, processQuantity, availability, inventory) as stated.</summary>
        public IReadOnlyDictionary<string, string> VsmProperties { get; }

        /// <summary>Whether the times of all response paths of the subject are known.</summary>
        public bool ResponsePathsKnown { get; }

        /// <summary>Whether the times of all its first-send paths are known.</summary>
        public bool FirstSendPathsKnown { get; }

        /// <summary>The chance to end in each end state, by state name (ID), in the order SiSi found them.</summary>
        public IReadOnlyDictionary<string, double> EndStateChances { get; }

        /// <summary>The sum of the end state chances.</summary>
        public double SumOfEndStateChances { get; }

        /// <summary>The number of nodes of the subject's path tree.</summary>
        public int PathTreeSize { get; }

        /// <summary>The depth of the subject's path tree.</summary>
        public int PathTreeDepth { get; }
    }

    /// <summary>Transmission times of the messages of one element category.</summary>
    public sealed class MessageCategoryTime
    {
        internal MessageCategoryTime(string name, int messages, TimeStats time)
        {
            Name = name;
            Messages = messages;
            Time = time;
        }

        /// <summary>The category's name.</summary>
        public string Name { get; }

        /// <summary>The number of message types in the category.</summary>
        public int Messages { get; }

        /// <summary>Their transmission times added up.</summary>
        public TimeStats Time { get; }
    }

    /// <summary>SiSi's value stream (VSM) summary of a process model.</summary>
    public sealed class ValueStreamSummary
    {
        internal ValueStreamSummary(TimeStats messageTransmission, long conveyanceInternal, long conveyanceExternal,
            long informationFlowInternal, long informationFlowExternal, TimeStats mainProcessing, TimeStats secondaryProcessing,
            TimeStats waiting, IReadOnlyList<MessageCategoryTime> messageCategories, IReadOnlyList<CategoryTime> processCategories)
        {
            MessageTransmission = messageTransmission;
            ConveyanceInternalNanos = conveyanceInternal;
            ConveyanceExternalNanos = conveyanceExternal;
            InformationFlowInternalNanos = informationFlowInternal;
            InformationFlowExternalNanos = informationFlowExternal;
            MainProcessing = mainProcessing;
            SecondaryProcessing = secondaryProcessing;
            Waiting = waiting;
            MessageCategories = messageCategories;
            ProcessCategories = processCategories;
        }

        /// <summary>The transmission times of all messages added up.</summary>
        public TimeStats MessageTransmission { get; }

        /// <summary>Conveyance time (internal) of the messages, in nanoseconds.</summary>
        public long ConveyanceInternalNanos { get; }

        /// <summary>Conveyance time (external), in nanoseconds.</summary>
        public long ConveyanceExternalNanos { get; }

        /// <summary>Information flow (internal), in nanoseconds.</summary>
        public long InformationFlowInternalNanos { get; }

        /// <summary>Information flow (external), in nanoseconds.</summary>
        public long InformationFlowExternalNanos { get; }

        /// <summary>The main processing time of all subjects.</summary>
        public TimeStats MainProcessing { get; }

        /// <summary>The secondary processing time of all subjects.</summary>
        public TimeStats SecondaryProcessing { get; }

        /// <summary>The waiting time of all subjects.</summary>
        public TimeStats Waiting { get; }

        /// <summary>Transmission times by message category.</summary>
        public IReadOnlyList<MessageCategoryTime> MessageCategories { get; }

        /// <summary>Times by element category of all subjects' states.</summary>
        public IReadOnlyList<CategoryTime> ProcessCategories { get; }
    }

    /// <summary>The result of a SiSi run: the times and chances per subject and the findings of the model check.</summary>
    public sealed class SimulationResult
    {
        internal SimulationResult(IReadOnlyList<SubjectResult> subjects, IReadOnlyList<Finding> findings,
            ValueStreamSummary? valueStream, SiSiSettings settings)
        {
            Subjects = subjects;
            Findings = findings;
            ValueStream = valueStream;
            Settings = settings;
        }

        /// <summary>The results per subject, in the order of the model's subjects (by IRI).</summary>
        public IReadOnlyList<SubjectResult> Subjects { get; }

        /// <summary>All findings, each once, section by section in the order SiSi found them.</summary>
        public IReadOnlyList<Finding> Findings { get; }

        /// <summary>The value stream summary.</summary>
        public ValueStreamSummary? ValueStream { get; }

        /// <summary>The settings of the run.</summary>
        public SiSiSettings Settings { get; }

        /// <summary>The result for a subject, by name (label or ID); null if there is none.</summary>
        public SubjectResult? Subject(string name) => Subjects.FirstOrDefault(s => s.Name == name);

        /// <summary>The findings of one severity.</summary>
        public IReadOnlyList<Finding> FindingsOf(Severity severity) => Findings.Where(f => f.Severity == severity).ToList();

        /// <summary>The findings of one section of the model check, such as the construction problems.</summary>
        public IReadOnlyList<Finding> FindingsIn(Section section) => Findings.Where(f => f.Section == section).ToList();

        /// <summary>A plain-text report like SiSi's: results per subject, then the model check.</summary>
        public string Report()
        {
            var lines = new List<string>();
            foreach (var s in Subjects)
            {
                lines.Add($"#### {s.Name}");
                if (!s.Simulated)
                {
                    lines.Add("  not simulated");
                    continue;
                }
                lines.Add($"  active duration:  {s.ActiveDuration}");
                lines.Add($"  waiting:          {s.WaitingDuration}");
                lines.Add($"  until activation: {s.WaitingUntilActivation}");
                lines.Add($"  billed:           {s.BilledDuration}");
                lines.Add($"  costs:            mean {JavaMath.Fixed(s.Costs.Mean, 2)}, min {JavaMath.Fixed(s.Costs.Min, 2)},"
                    + $" max {JavaMath.Fixed(s.Costs.Max, 2)}");
                lines.Add($"  VSM main/secondary/waiting: {TimeStats.FormatHours(s.VsmMainProcessing.MeanNanos)} /"
                    + $" {TimeStats.FormatHours(s.VsmSecondaryProcessing.MeanNanos)} / {TimeStats.FormatHours(s.VsmWaiting.MeanNanos)}");
                foreach (var c in s.CategoryTimes) lines.Add($"  category {c.Name}: {TimeStats.FormatHours(c.Total.MeanNanos)}");
                foreach (var p in s.EndStateChances) lines.Add($"  end state {p.Key}: {JavaMath.Fixed(p.Value * 100, 2)}%");
                lines.Add($"  sum of end state chances: {JavaMath.Fixed(s.SumOfEndStateChances * 100, 2)}%");
            }
            var v = ValueStream;
            if (v != null)
            {
                lines.Add($"#### Value stream: messages {TimeStats.FormatHours(v.MessageTransmission.MeanNanos)}, main"
                    + $" processing {TimeStats.FormatHours(v.MainProcessing.MeanNanos)}, secondary"
                    + $" {TimeStats.FormatHours(v.SecondaryProcessing.MeanNanos)}, waiting {TimeStats.FormatHours(v.Waiting.MeanNanos)}");
            }
            lines.Add($"#### Model check: {Findings.Count} finding(s)");
            var sb = new StringBuilder(string.Join("\n", lines)).Append('\n');
            sb.Append(string.Join("\n", Findings.Select(f => $"  {f}")));
            return sb.ToString();
        }
    }

    /// <summary>A read-only map that keeps the order of its entries.</summary>
    internal sealed class OrderedReadOnlyDictionary<TValue> : IReadOnlyDictionary<string, TValue>
    {
        private readonly List<KeyValuePair<string, TValue>> entries;
        private readonly Dictionary<string, TValue> lookup;

        public OrderedReadOnlyDictionary(IEnumerable<KeyValuePair<string, TValue>> entries)
        {
            this.entries = new List<KeyValuePair<string, TValue>>();
            lookup = new Dictionary<string, TValue>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                if (lookup.ContainsKey(e.Key))
                {
                    var i = this.entries.FindIndex(x => x.Key == e.Key);
                    this.entries[i] = e;
                }
                else
                {
                    this.entries.Add(e);
                }
                lookup[e.Key] = e.Value;
            }
        }

        public TValue this[string key] => lookup[key];

        public IEnumerable<string> Keys => entries.Select(e => e.Key);

        public IEnumerable<TValue> Values => entries.Select(e => e.Value);

        public int Count => entries.Count;

        public bool ContainsKey(string key) => lookup.ContainsKey(key);

        public bool TryGetValue(string key, out TValue value) => lookup.TryGetValue(key, out value!);

        public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator() => entries.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal static class ReadOnly
    {
        public static IReadOnlyList<T> List<T>(IEnumerable<T> items) => new ReadOnlyCollection<T>(items.ToList());
    }
}

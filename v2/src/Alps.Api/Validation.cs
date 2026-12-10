using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api
{
    /// <summary>Groups of checks. Later versions may add groups.</summary>
    public enum Check
    {
        /// <summary>
        /// What an element must have, and how many: a transition has one source and one target state, a send
        /// transition a send condition naming the message, a behavior one initial state, and so on (SHACL shapes
        /// derived from the ontologies' restrictions, read strictly). Also: types in the PASS namespaces that the
        /// ontologies do not define.
        /// </summary>
        Structure,
        /// <summary>Types the ontologies declare disjoint on one element, such as a state that is a send and an end state.</summary>
        Contradictions,
        /// <summary>Links to the wrong kind of element (by the ranges in the ontologies), and links to undescribed elements.</summary>
        LinkTypes,
        /// <summary>Inside each behavior: unreachable states, dead ends, transitions that do not fit their source state.</summary>
        Behavior,
        /// <summary>Between subjects: sends and receives match, message exchanges are used, the model has a start subject.</summary>
        Interaction,
    }

    /// <summary>How serious a finding is. The constant names (<see cref="KindNames.ToConstantName"/>) are INFO, WARNING and ERROR.</summary>
    public enum Severity
    {
        /// <summary>The model is unusual, but may well be intended.</summary>
        Info,
        /// <summary>Probably a modelling mistake, or the model is incomplete.</summary>
        Warning,
        /// <summary>The model breaks a rule of PASS or ALPS.</summary>
        Error,
    }

    /// <summary>One finding of validation. Created by the library.</summary>
    public sealed class ValidationIssue : IEquatable<ValidationIssue>
    {
        internal ValidationIssue(Severity severity, string rule, Check check, string elementIri, string message)
        {
            Severity = severity;
            Rule = rule;
            Check = check;
            ElementIri = elementIri;
            Message = message;
        }

        /// <summary>How serious the finding is.</summary>
        public Severity Severity { get; }

        /// <summary>The rule that found it, such as <c>transition-source</c>; stable, so it can be used to disable a rule.</summary>
        public string Rule { get; }

        /// <summary>The group of checks the rule belongs to.</summary>
        public Check Check { get; }

        /// <summary>The IRI of the element the finding is about.</summary>
        public string ElementIri { get; }

        /// <summary>What was found, starting with the element (e.g. <c>State 'A': ...</c>).</summary>
        public string Message { get; }

        /// <summary>The element the finding is about, as a view of <paramref name="document"/>; null if it has none there.</summary>
        public PassElement? Element(PassDocument document) => document.Element(ElementIri);

        /// <summary>Issues are equal when all their parts are.</summary>
        public bool Equals(ValidationIssue? other) => other is not null && other.Severity == Severity && other.Rule == Rule
            && other.Check == Check && other.ElementIri == ElementIri && other.Message == Message;

        /// <inheritdoc />
        public override bool Equals(object? obj) => Equals(obj as ValidationIssue);

        /// <inheritdoc />
        public override int GetHashCode()
        {
            unchecked
            {
                var h = (int)Severity * 31 + (int)Check;
                h = h * 31 + StringComparer.Ordinal.GetHashCode(Rule);
                h = h * 31 + StringComparer.Ordinal.GetHashCode(ElementIri);
                return h * 31 + StringComparer.Ordinal.GetHashCode(Message);
            }
        }

        /// <summary><c>SEVERITY [rule] message (element IRI)</c>.</summary>
        public override string ToString() => $"{Severity.ToConstantName()} [{Rule}] {Message} ({ElementIri})";
    }

    /// <summary>All findings of a validation, ordered by severity (errors first), rule and element. Immutable.</summary>
    public sealed class ValidationReport
    {
        internal ValidationReport(IReadOnlyList<ValidationIssue> issues)
        {
            Issues = issues;
            Errors = issues.Where(i => i.Severity == Severity.Error).ToList().AsReadOnly();
            Warnings = issues.Where(i => i.Severity == Severity.Warning).ToList().AsReadOnly();
        }

        /// <summary>All findings.</summary>
        public IReadOnlyList<ValidationIssue> Issues { get; }

        /// <summary>Whether no rule reported an error. Warnings and information do not count.</summary>
        public bool Conforms => Errors.Count == 0;

        /// <summary>The findings of severity <see cref="Severity.Error"/>.</summary>
        public IReadOnlyList<ValidationIssue> Errors { get; }

        /// <summary>The findings of severity <see cref="Severity.Warning"/>.</summary>
        public IReadOnlyList<ValidationIssue> Warnings { get; }

        /// <summary>The findings about one element.</summary>
        public IReadOnlyList<ValidationIssue> About(PassElement element) => Issues.Where(i => i.ElementIri == element.Iri).ToList();

        /// <summary>The findings of one rule.</summary>
        public IReadOnlyList<ValidationIssue> OfRule(string rule) => Issues.Where(i => i.Rule == rule).ToList();

        /// <summary>How many findings each rule reported, sorted by rule.</summary>
        public IReadOnlyDictionary<string, int> CountByRule()
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var i in Issues) counts[i.Rule] = counts.TryGetValue(i.Rule, out var n) ? n + 1 : 1;
            return counts;
        }

        /// <summary>A summary line and one line per finding, or <c>No findings</c>.</summary>
        public override string ToString()
        {
            if (Issues.Count == 0) return "No findings";
            return string.Join("\n", new[] { $"{Issues.Count} finding(s): {Errors.Count} error(s), {Warnings.Count} warning(s)" }
                .Concat(Issues.Select(i => $"  {i}")));
        }
    }

    /// <summary>
    /// Which checks <see cref="PassDocument.Validate()"/> runs, and whether validation also runs when a document is
    /// loaded or saved. Immutable: the <c>With...</c> methods return changed copies.
    /// </summary>
    /// <example>
    /// <code>
    /// // validate every loaded document and log the findings
    /// PassDocument.Load(path, new LoadOptions { Validation = ValidationOptions.Defaults().WithValidateOnLoad(true).WithOnReport(r => Console.WriteLine(r)) });
    /// // refuse to save a document with errors; skip the interaction checks and one rule
    /// doc.ValidationOptions = ValidationOptions.Defaults().WithRejectSaveWithErrors(true).Without(Check.Interaction).Disable("behavior-priority");
    /// // switch validation off entirely
    /// doc.ValidationOptions = ValidationOptions.Off();
    /// </code>
    /// </example>
    public sealed class ValidationOptions
    {
        private static readonly Action<ValidationReport> Ignore = _ => { };
        private readonly HashSet<Check> checks;
        private readonly HashSet<string> disabledRules;

        private ValidationOptions(IEnumerable<Check> checks, IEnumerable<string> disabledRules, Severity minimumSeverity,
            bool validateOnLoad, bool validateOnSave, bool rejectSaveWithErrors, Action<ValidationReport>? onReport)
        {
            this.checks = new HashSet<Check>(checks);
            this.disabledRules = new HashSet<string>(disabledRules, StringComparer.Ordinal);
            MinimumSeverity = minimumSeverity;
            ValidateOnLoad = validateOnLoad;
            RejectSaveWithErrors = rejectSaveWithErrors;
            ValidateOnSave = validateOnSave || rejectSaveWithErrors;
            OnReport = onReport ?? Ignore;
        }

        /// <summary>All checks, all severities, run only when Validate() is called.</summary>
        public static ValidationOptions Defaults() => new ValidationOptions(AllChecks(), Array.Empty<string>(), Severity.Info,
            false, false, false, null);

        /// <summary>No checks: Validate() reports nothing, and nothing runs on load or save.</summary>
        public static ValidationOptions Off() => new ValidationOptions(Array.Empty<Check>(), Array.Empty<string>(), Severity.Info,
            false, false, false, null);

        /// <summary>The groups of checks that run (in the order of <see cref="Check"/>); empty switches validation off.</summary>
        public IReadOnlyList<Check> Checks => checks.OrderBy(c => c).ToList();

        /// <summary>The rules not run (by <see cref="ValidationIssue.Rule"/>), sorted.</summary>
        public IReadOnlyList<string> DisabledRules => disabledRules.OrderBy(r => r, StringComparer.Ordinal).ToList();

        /// <summary>Findings below this severity are left out. Default <see cref="Severity.Info"/>.</summary>
        public Severity MinimumSeverity { get; }

        /// <summary>Whether a document is validated right after loading (the report goes to <see cref="OnReport"/>).</summary>
        public bool ValidateOnLoad { get; }

        /// <summary>Whether a document is validated before saving (the report goes to <see cref="OnReport"/>).</summary>
        public bool ValidateOnSave { get; }

        /// <summary>Whether saving is refused (with an exception) if validation before saving finds errors; implies <see cref="ValidateOnSave"/>.</summary>
        public bool RejectSaveWithErrors { get; }

        /// <summary>Told about every report produced on load or save.</summary>
        public Action<ValidationReport> OnReport { get; }

        /// <summary>Whether any check runs.</summary>
        public bool Enabled => checks.Count > 0;

        /// <summary>Whether a group of checks runs.</summary>
        public bool Runs(Check check) => checks.Contains(check);

        /// <summary>Whether a rule is disabled.</summary>
        public bool IsDisabled(string rule) => disabledRules.Contains(rule);

        /// <summary>These options, running only the given groups of checks.</summary>
        public ValidationOptions Only(params Check[] groups) => WithChecks(groups);

        /// <summary>These options, without the given groups of checks.</summary>
        public ValidationOptions Without(params Check[] groups) => WithChecks(checks.Where(c => !groups.Contains(c)));

        /// <summary>These options, not running the given rules (in addition to those disabled already).</summary>
        public ValidationOptions Disable(params string[] rules) =>
            Copy(disabledRules: disabledRules.Concat(rules));

        /// <summary>These options with other groups of checks.</summary>
        public ValidationOptions WithChecks(IEnumerable<Check> groups) => Copy(checks: groups);

        /// <summary>These options with another minimum severity.</summary>
        public ValidationOptions WithMinimumSeverity(Severity severity) => Copy(minimumSeverity: severity);

        /// <summary>These options, validating (or not) when a document is loaded.</summary>
        public ValidationOptions WithValidateOnLoad(bool value) => Copy(validateOnLoad: value);

        /// <summary>These options, validating (or not) before a document is saved.</summary>
        public ValidationOptions WithValidateOnSave(bool value) => Copy(validateOnSave: value);

        /// <summary>These options, refusing (or not) to save a document with errors; true implies validating on save.</summary>
        public ValidationOptions WithRejectSaveWithErrors(bool value) => Copy(rejectSaveWithErrors: value);

        /// <summary>These options with another receiver of the reports made on load and save; null receives nothing.</summary>
        public ValidationOptions WithOnReport(Action<ValidationReport>? onReport) =>
            new ValidationOptions(checks, disabledRules, MinimumSeverity, ValidateOnLoad, ValidateOnSave, RejectSaveWithErrors, onReport);

        /// <summary>Whether two options make validation report the same: the same checks, disabled rules and minimum severity.</summary>
        internal bool SameChecks(ValidationOptions other) =>
            checks.SetEquals(other.checks) && disabledRules.SetEquals(other.disabledRules) && MinimumSeverity == other.MinimumSeverity;

        private ValidationOptions Copy(IEnumerable<Check>? checks = null, IEnumerable<string>? disabledRules = null,
            Severity? minimumSeverity = null, bool? validateOnLoad = null, bool? validateOnSave = null, bool? rejectSaveWithErrors = null) =>
            new ValidationOptions(checks ?? this.checks, disabledRules ?? this.disabledRules, minimumSeverity ?? MinimumSeverity,
                validateOnLoad ?? ValidateOnLoad, validateOnSave ?? ValidateOnSave, rejectSaveWithErrors ?? RejectSaveWithErrors, OnReport);

        private static IEnumerable<Check> AllChecks() => (Check[])Enum.GetValues(typeof(Check));

        /// <summary>A description of the settings.</summary>
        public override string ToString() =>
            $"ValidationOptions(checks=[{string.Join(",", Checks.Select(c => c.ToConstantName()))}], disabled=[{string.Join(",", DisabledRules)}],"
            + $" minimum={MinimumSeverity.ToConstantName()}, onLoad={ValidateOnLoad}, onSave={ValidateOnSave}, rejectSaveWithErrors={RejectSaveWithErrors})";
    }
}

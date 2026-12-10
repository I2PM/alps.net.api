using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// The model check: SiSi run with the settings of the Visio add-in's Model Check button (recursion depth 2),
    /// reporting only its findings, sorted into the add-in's sections. Optionally the library's ontology validation runs
    /// first.
    /// </summary>
    /// <remarks>
    /// The three checks build on each other: the ontology validation (<see cref="PassDocument.Validate()"/>) checks the
    /// structure against the ontologies; SiSi's construction problems are its own structural findings; its additional
    /// and runtime chance findings are only meaningful for a model without such errors. A validation made after the
    /// document's last change is reused (see <see cref="PassDocument.CurrentValidation"/>).
    /// <code>
    /// var check = ModelCheck.Run(model);                                             // SiSi's findings, depth 2
    /// check.ConstructionProblems;                                                    // fix these first
    /// check.FindingsIn(Section.RuntimeChance);                                       // one section, or check.Findings for all
    /// ModelCheck.Run(model, ModelCheckOptions.Defaults().WithValidation());          // validation (or its current result) + SiSi
    /// Console.WriteLine(check);                                                      // text for people; check.ToJson() for agents
    /// </code>
    /// </remarks>
    public static class ModelCheck
    {
        /// <summary>Runs the model check on a process model of a document (by default: SiSi only, depth 2).</summary>
        public static ModelCheckReport Run(ProcessModel model, ModelCheckOptions? options = null)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            var o = options ?? ModelCheckOptions.Defaults();
            var settings = SiSiSettings.ModelCheck().WithMaxRecursionDepth(o.Depth);
            ValidationReport? validation = null;
            var reused = false;
            if (o.Validates)
            {
                var log = AlpsLogging.Logger(typeof(SiSi));
                var doc = model.Document;
                var current = doc.CurrentValidation;
                reused = current != null;
                validation = current ?? doc.Validate();
                log.LogInformation("Model check of {Model}: validation {How}: {Errors} error(s), {Warnings} warning(s)", model.Iri,
                    reused ? "reused (the document has not changed since)" : "run", validation.Errors.Count, validation.Warnings.Count);
                if (!validation.Conforms && !o.SimulatesDespiteValidationErrors)
                {
                    log.LogInformation("Model check of {Model}: SiSi not run because of the validation errors", model.Iri);
                    return new ModelCheckReport(model.Iri, o.Depth, validation, reused, false, null);
                }
            }
            return new ModelCheckReport(model.Iri, o.Depth, validation, reused, true, SiSi.Run(model, settings).Findings);
        }

        /// <summary>
        /// Runs the model check on a snapshot: SiSi only, as a snapshot cannot be validated.
        /// </summary>
        /// <exception cref="ArgumentException">The options ask for the validation (<see cref="ModelCheckOptions.WithValidation"/>).</exception>
        public static ModelCheckReport Run(ProcessSnapshot model, ModelCheckOptions? options = null)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            var o = options ?? ModelCheckOptions.Defaults();
            if (o.Validates) throw new ArgumentException("A snapshot cannot be validated: check the process model instead", nameof(options));
            var settings = SiSiSettings.ModelCheck().WithMaxRecursionDepth(o.Depth);
            return new ModelCheckReport(model.Iri, o.Depth, null, false, true, SiSi.Run(model, settings).Findings);
        }
    }

    /// <summary>
    /// What <see cref="ModelCheck"/> does: the recursion depth of its SiSi run, and whether the library's ontology
    /// validation runs first. Immutable: the <c>With...</c> methods return changed copies.
    /// </summary>
    /// <example>
    /// <code>
    /// ModelCheckOptions.Defaults()                              // SiSi only, depth 2 (the Model Check button)
    /// ModelCheckOptions.Defaults().WithDepth(1)                 // faster: enough for construction problems
    /// ModelCheckOptions.Defaults().WithValidation()             // validation first (or its still current result), then SiSi
    /// ModelCheckOptions.Defaults().WithValidation().SimulatingDespiteValidationErrors()
    /// </code>
    /// </example>
    public sealed class ModelCheckOptions
    {
        private ModelCheckOptions(int depth, bool validates, bool simulatesDespiteValidationErrors)
        {
            Depth = depth;
            Validates = validates;
            SimulatesDespiteValidationErrors = simulatesDespiteValidationErrors;
        }

        /// <summary>The Visio add-in's Model Check button: SiSi with recursion depth 2, without the ontology validation.</summary>
        public static ModelCheckOptions Defaults() => new ModelCheckOptions(2, false, false);

        /// <summary>The recursion depth of the SiSi run, 1 to 5.</summary>
        public int Depth { get; }

        /// <summary>Whether the ontology validation runs before SiSi.</summary>
        public bool Validates { get; }

        /// <summary>Whether SiSi runs even if the validation found errors.</summary>
        public bool SimulatesDespiteValidationErrors { get; }

        /// <summary>
        /// These options with another recursion depth, 1 to 5: 1 already reaches every element (enough for construction
        /// problems), 2 or 3 give reliable runtime chances; time and memory grow exponentially with it.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">The depth is not 1 to 5.</exception>
        public ModelCheckOptions WithDepth(int depth)
        {
            if (depth < 1 || depth > 5)
            {
                throw new ArgumentOutOfRangeException(nameof(depth), depth, $"The model check's depth must be 1 to 5, not {depth.ToString(CultureInfo.InvariantCulture)}");
            }
            return new ModelCheckOptions(depth, Validates, SimulatesDespiteValidationErrors);
        }

        /// <summary>
        /// These options, running the library's ontology validation before SiSi, with the document's validation
        /// options. If the document was validated after its last change, that result is used instead of validating
        /// again. With validation errors SiSi does not run, as its results would not be meaningful (see
        /// <see cref="SimulatingDespiteValidationErrors"/>).
        /// </summary>
        public ModelCheckOptions WithValidation() => new ModelCheckOptions(Depth, true, SimulatesDespiteValidationErrors);

        /// <summary>These options, running SiSi even if the validation found errors.</summary>
        public ModelCheckOptions SimulatingDespiteValidationErrors() => new ModelCheckOptions(Depth, Validates, true);

        /// <summary>A description of the options.</summary>
        public override string ToString() => $"ModelCheckOptions[depth={Depth.ToString(CultureInfo.InvariantCulture)}, validation={Bool(Validates)},"
            + $" simulateDespiteValidationErrors={Bool(SimulatesDespiteValidationErrors)}]";

        private static string Bool(bool b) => b ? "true" : "false";
    }

    /// <summary>
    /// What <see cref="ModelCheck"/> found: SiSi's findings in the Visio add-in's sections, the ontology validation if
    /// it ran, and advice what to do next. <see cref="ToString"/> is a text report for people, <see cref="ToJson"/> the
    /// same for programs and agents (its format is fixed: see FORMAT.md of alps.conformance).
    /// </summary>
    public sealed class ModelCheckReport
    {
        internal ModelCheckReport(string modelIri, int depth, ValidationReport? validation, bool validationReused, bool simulated,
            IReadOnlyList<Finding>? findings)
        {
            ModelIri = modelIri;
            Depth = depth;
            Validation = validation;
            ValidationReused = validationReused;
            Simulated = simulated;
            Findings = ReadOnly.List(findings ?? Array.Empty<Finding>());
        }

        /// <summary>The IRI of the checked process model.</summary>
        public string ModelIri { get; }

        /// <summary>The recursion depth of the SiSi run.</summary>
        public int Depth { get; }

        /// <summary>The ontology validation, if the check included it.</summary>
        public ValidationReport? Validation { get; }

        /// <summary>Whether the validation was taken from an earlier validation of the unchanged document.</summary>
        public bool ValidationReused { get; }

        /// <summary>Whether SiSi ran; it does not if the validation found errors (unless the options say otherwise).</summary>
        public bool Simulated { get; }

        /// <summary>All of SiSi's findings, section by section in the order SiSi found them.</summary>
        public IReadOnlyList<Finding> Findings { get; }

        /// <summary>The findings of one section.</summary>
        public IReadOnlyList<Finding> FindingsIn(Section section) => Findings.Where(f => f.Section == section).ToList();

        /// <summary>The findings to fix first: the structure of the model is broken.</summary>
        public IReadOnlyList<Finding> ConstructionProblems => FindingsIn(Section.Construction);

        /// <summary>The findings about the communication between the subjects.</summary>
        public IReadOnlyList<Finding> AdditionalProblems => FindingsIn(Section.Additional);

        /// <summary>The findings about the chances of paths and end states.</summary>
        public IReadOnlyList<Finding> RuntimeChanceProblems => FindingsIn(Section.RuntimeChance);

        /// <summary>Whether nothing was found: no validation errors and no SiSi findings. Validation warnings do not count.</summary>
        public bool IsClean => (Validation == null || Validation.Conforms) && Simulated && Findings.Count == 0;

        /// <summary>What to do next, as the Visio add-in tells its agents.</summary>
        public string Advice
        {
            get
            {
                var validation = Validation;
                if (validation != null && !validation.Conforms && !Simulated)
                {
                    return $"The ontology validation found {Count(validation.Errors.Count)} error(s), so SiSi did not run: its"
                        + " results would not be meaningful. Fix the validation errors first, then check again.";
                }
                var prefix = validation != null && !validation.Conforms
                    ? $"The ontology validation found {Count(validation.Errors.Count)} error(s): fix them first. " : "";
                if (ConstructionProblems.Count > 0)
                {
                    return prefix + "Fix the construction problems first (structure: messages of the SID that a behavior never"
                        + " sends or receives, missing start states, transitions without partner or message), then check"
                        + " again. The other findings are often consequences of them: ignore them until there are no"
                        + " construction problems.";
                }
                var depth = Depth;
                if (Findings.Count > 0)
                {
                    return prefix + "No construction problems. The other findings are hints of the simulation (responses that"
                        + " never come, chances of paths and end states)"
                        + (depth < 3 ? "; for more reliable runtime chances check again with depth " + (depth < 2 ? "2 or 3" : "3")
                            + " (slower)" : "") + ". Fix those that point to a real modelling error (e.g. subjects waiting for each"
                        + " other). A sum of chances to reach an end state of 0 is normal for a behavior that runs in a cycle.";
                }
                if (depth < 2)
                {
                    return prefix + "The simulation found no problems at depth 1. For the runtime chances check again with depth"
                        + " 2 or 3 (slower).";
                }
                return prefix + "The simulation found no problems.";
            }
        }

        /// <summary>A text report: the validation if it ran, then SiSi's findings section by section, then the advice.</summary>
        public override string ToString()
        {
            var out_ = new StringBuilder($"Model check of {ModelIri} (depth {Count(Depth)})\n");
            var validation = Validation;
            if (validation != null)
            {
                out_.Append($"#### Ontology validation{(ValidationReused ? " (reused)" : "")}: {Count(validation.Errors.Count)}")
                    .Append($" error(s), {Count(validation.Warnings.Count)} warning(s)\n");
                foreach (var i in validation.Issues) out_.Append($"  {i}\n");
            }
            if (!Simulated)
            {
                out_.Append("#### SiSi did not run\n");
            }
            else
            {
                foreach (var (title, section) in new[] { ("Construction Problems", Section.Construction),
                             ("Additional Problems", Section.Additional), ("Runtime Chance Problems", Section.RuntimeChance) })
                {
                    var list = FindingsIn(section);
                    out_.Append($"#### {title} ({Count(list.Count)})\n");
                    foreach (var f in list) out_.Append($"  {f}\n");
                }
            }
            return out_.Append($"Advice: {Advice}\n").ToString();
        }

        /// <summary>The report as JSON, in the format all PASS libraries write (FORMAT.md of alps.conformance).</summary>
        public string ToJson()
        {
            var out_ = new StringBuilder("{\n");
            out_.Append($"  \"model\": {SisiJson.Quote(ModelIri)},\n");
            out_.Append($"  \"depth\": {Count(Depth)},\n");
            var validation = Validation;
            if (validation == null)
            {
                out_.Append("  \"validation\": null,\n");
            }
            else
            {
                out_.Append($"  \"validation\": {{\"reused\": {Bool(ValidationReused)}, \"errors\": {Count(validation.Errors.Count)}, \"warnings\": ")
                    .Append($"{Count(validation.Warnings.Count)}, \"issues\": [");
                var issues = validation.Issues;
                for (var i = 0; i < issues.Count; i++)
                {
                    var v = issues[i];
                    out_.Append($"\n    {{\"severity\": {SisiJson.Quote(v.Severity.ToConstantName())}, \"rule\": {SisiJson.Quote(v.Rule)}, \"check\": ")
                        .Append($"{SisiJson.Quote(v.Check.ToConstantName())}, \"element\": {SisiJson.Quote(v.ElementIri)}, \"message\": {SisiJson.Quote(v.Message)}}}")
                        .Append(i < issues.Count - 1 ? "," : "\n  ");
                }
                out_.Append("]},\n");
            }
            out_.Append($"  \"simulated\": {Bool(Simulated)},\n");
            out_.Append($"  \"counts\": {{\"construction\": {Count(ConstructionProblems.Count)}, \"additional\": ")
                .Append($"{Count(AdditionalProblems.Count)}, \"runtimeChance\": {Count(RuntimeChanceProblems.Count)}}},\n");
            out_.Append($"  \"advice\": {SisiJson.Quote(Advice)},\n");
            out_.Append("  \"findings\": [");
            for (var i = 0; i < Findings.Count; i++)
            {
                var f = Findings[i];
                out_.Append($"\n    {{\"section\": {SisiJson.Quote(f.Section.ToConstantName())}, \"severity\": {SisiJson.Quote(f.Severity.ToConstantName())}, \"subject\": ")
                    .Append($"{SisiJson.Quote(f.Subject)}, \"element\": {SisiJson.Quote(f.ElementIri)}, \"message\": {SisiJson.Quote(f.Message)}}}")
                    .Append(i < Findings.Count - 1 ? "," : "\n  ");
            }
            return out_.Append("]\n}\n").ToString();
        }

        private static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);

        private static string Bool(bool b) => b ? "true" : "false";
    }
}

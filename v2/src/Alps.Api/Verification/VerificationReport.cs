using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Alps.Api.Verification
{
    /// <summary>The overall result of a verification.</summary>
    public enum VerificationResult
    {
        /// <summary>The model keeps all rules of the specification.</summary>
        Valid,
        /// <summary>The model breaks a rule.</summary>
        NotValid,
        /// <summary>No broken rule was found, but not everything could be checked.</summary>
        NotFullyChecked,
    }

    /// <summary>The result of a verification.</summary>
    public sealed class VerificationReport
    {
        internal VerificationReport(Finding.Element specification, Finding.Element implementation, Mode mode, IEnumerable<Finding> findings)
        {
            Specification = specification;
            Implementation = implementation;
            Mode = mode;
            Findings = findings.OrderBy(f => f.Severity).ToList().AsReadOnly();
        }

        /// <summary>The specification.</summary>
        public Finding.Element Specification { get; }

        /// <summary>The implementing model.</summary>
        public Finding.Element Implementation { get; }

        /// <summary>How unknown things were treated.</summary>
        public Mode Mode { get; }

        /// <summary>All findings, most serious first.</summary>
        public IReadOnlyList<Finding> Findings { get; }

        /// <summary>The overall result: never <see cref="VerificationResult.Valid"/> if something was skipped or the specification contradicts itself.</summary>
        public VerificationResult Result => Has(Severity.Error) ? VerificationResult.NotValid
            : Has(Severity.SpecificationError) || Has(Severity.NotChecked) ? VerificationResult.NotFullyChecked : VerificationResult.Valid;

        /// <summary>The findings of one severity.</summary>
        public IReadOnlyList<Finding> FindingsOf(Severity severity) => Findings.Where(f => f.Severity == severity).ToList();

        private bool Has(Severity severity) => Findings.Any(f => f.Severity == severity);

        /// <summary>The report as text, the same in all PASS libraries.</summary>
        public override string ToString()
        {
            var sb = new StringBuilder().Append('"').Append(Implementation.Name).Append("\" implements \"").Append(Specification.Name)
                .Append("\": ").Append(Result.Text()).Append(Mode == Mode.Strict ? " (strict)\n" : " (open world)\n");
            foreach (var f in Findings) sb.Append("  ").Append(f).Append('\n');
            return sb.ToString();
        }

        /// <summary>The report as JSON, the same text in all PASS libraries.</summary>
        public string ToJson()
        {
            var sb = new StringBuilder("{\n  \"specification\": ").Append(Json(Specification))
                .Append(",\n  \"implementation\": ").Append(Json(Implementation))
                .Append(",\n  \"mode\": ").Append(Json(Mode == Mode.Strict ? "strict" : "open world"))
                .Append(",\n  \"result\": ").Append(Json(Result.Text())).Append(",\n  \"findings\": [");
            for (var i = 0; i < Findings.Count; i++)
            {
                var f = Findings[i];
                sb.Append(i == 0 ? "\n" : ",\n").Append("    {\"rule\": ").Append(Json(f.Rule))
                    .Append(", \"severity\": ").Append(Json(f.Severity.Text()))
                    .Append(", \"inSpecification\": ").Append(Json(f.InSpecification))
                    .Append(", \"inImplementation\": ").Append(Json(f.InImplementation))
                    .Append(", \"message\": ").Append(Json(f.Message))
                    .Append(", \"path\": [").Append(string.Join(", ", f.Path.Select(Json)))
                    .Append("]}");
            }
            return sb.Append(Findings.Count == 0 ? "]\n}\n" : "\n  ]\n}\n").ToString();
        }

        private static string Json(Finding.Element? e) =>
            e == null ? "null" : "{\"name\": " + Json(e.Name) + ", \"iri\": " + Json(e.Iri) + "}";

        /// <summary>A string as Java's report writes it; other than <see cref="Internal.JsonText"/>, all control characters as \u....</summary>
        private static string Json(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (var c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }
}

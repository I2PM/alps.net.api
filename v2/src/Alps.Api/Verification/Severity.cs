namespace Alps.Api.Verification
{
    /// <summary>How serious a <see cref="Finding"/> is, most serious first.</summary>
    public enum Severity
    {
        /// <summary>The implementing model breaks a rule of the specification.</summary>
        Error,
        /// <summary>The specification contradicts itself.</summary>
        SpecificationError,
        /// <summary>A model uses something the verifier does not support yet, or a rule depends on something unknown.</summary>
        NotChecked,
        /// <summary>Something unknown, or something probably unintended.</summary>
        Warning,
        /// <summary>Allowed, but good to know.</summary>
        Note,
    }

    /// <summary>The names of severities and results in reports, the same in all PASS libraries.</summary>
    public static class ReportNames
    {
        /// <summary>The name used in reports, such as "specification error".</summary>
        public static string Text(this Severity severity) => Names.OfKind(severity);

        /// <summary>The name used in reports, such as "not valid".</summary>
        public static string Text(this VerificationResult result) => Names.OfKind(result);
    }
}

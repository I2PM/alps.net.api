namespace Alps.Api.Verification
{
    /// <summary>How to treat what neither model describes (rule M5).</summary>
    public enum Mode
    {
        /// <summary>Unknown things stay unknown: they give a warning, or "not checked" where a rule depends on them.</summary>
        OpenWorld,
        /// <summary>Everything must be available: unknown things are errors.</summary>
        Strict,
    }
}

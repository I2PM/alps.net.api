using System;
using System.Text.RegularExpressions;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// Reads the SimpleSim values the ALPS ontology defines from snapshot elements (port of SimpleSimData). Durations
    /// become fractions of a day, as in SiSi; chances are fractions (0..1).
    /// </summary>
    internal static class SimpleSimData
    {
        private const string Alps = "http://www.imi.kit.edu/abstract-pass-ont#";
        public const string DurationMean = Alps + "hasSimpleSimDurationMeanValue";
        public const string DurationDeviation = Alps + "hasSimpleSimDurationDeviation";
        public const string DurationMin = Alps + "hasSimpleSimDurationMinValue";
        public const string DurationMax = Alps + "hasSimpleSimDurationMaxValue";
        public const string TransmissionMean = Alps + "hasSimpleSimTransmissionDurationMeanValue";
        public const string TransmissionDeviation = Alps + "hasSimpleSimTransmissionDurationDeviation";
        public const string TransmissionMin = Alps + "hasSimpleSimTransmissionDurationMinValue";
        public const string TransmissionMax = Alps + "hasSimpleSimTransmissionDurationMaxValue";
        public const string ChoiceChance = Alps + "hasSimpleSimChoiceChance";
        public const string EndStayChance = Alps + "hasSimpleSimEndStayChance";
        public const string BilledWaitingTime = Alps + "hasSimpleSimBilledWaitingTime";
        public const string CostPerExecutionIri = Alps + "hasSimpleSimCostPerExecution";
        public const string VsmTimeCategory = Alps + "hasSimpleSimVSMTimeCategory";
        public const string VsmMessageType = Alps + "hasSimpleSimVSMMessageType";
        public const string VsmSubjectType = Alps + "hasSimpleSimVSMSubjectType";
        public const string VsmQualityRate = Alps + "hasSimpleSimVSMQualityRate";
        public const string VsmProcessQuantity = Alps + "hasSimpleSimVSMProcessQuantity";
        public const string VsmAvailability = Alps + "hasSimpleSimVSMAvailability";
        public const string VsmInventory = Alps + "hasSimpleSimVSMInventory";
        public const string OptionalToStart = "http://www.i2pm.net/standard-pass-ont#isOptionalToStartChoiceSegmentPath";
        public const string InterfaceResponses = Alps + "hasSimpleSimInterfaceSubjectResponseDefinition";

        public const int VsmStandard = 0;
        public const int VsmMain = 1;
        public const int VsmSecondary = 2;
        public const int VsmWaiting = 3;

        /// <summary>The chance SiSi uses for a transition without a choice chance: almost 0, to avoid a true 0.</summary>
        public const double DefaultChoiceChance = 0.0000001;

        private const string N = "([0-9]+(?:[.,][0-9]+)?)";
        private static readonly Regex DayTime = new Regex(
            "^(-)?P(?:" + N + "Y)?(?:" + N + "M)?(?:" + N + "D)?(?:T(?:" + N + "H)?(?:" + N + "M)?(?:" + N + "S)?)?\\z",
            RegexOptions.CultureInvariant);
        private static readonly Regex OneDigitCategory = new Regex("^[0-3]\\z", RegexOptions.CultureInvariant);

        /// <summary>
        /// The duration of a state as SiSi reads it: mean and deviation; without them but with a max, a uniform
        /// distribution between min and max; else min and max default to mean -/+ sigmas deviations (min not below 0).
        /// </summary>
        public static Distribution StateDuration(ElementSnapshot e, double sigmas) =>
            Duration(e, DurationMean, DurationDeviation, DurationMin, DurationMax, sigmas);

        public static Distribution TransmissionDuration(ElementSnapshot e, double sigmas) =>
            Duration(e, TransmissionMean, TransmissionDeviation, TransmissionMin, TransmissionMax, sigmas);

        private static Distribution Duration(ElementSnapshot e, string meanIri, string deviationIri, string minIri, string maxIri,
            double sigmas)
        {
            var d = new Distribution
            {
                Mean = Days(e, meanIri),
                StandardDeviation = Days(e, deviationIri),
            };
            if (d.Mean <= 0 && d.StandardDeviation <= 0)
            {
                var uniformMax = Days(e, maxIri);
                var uniformMin = JavaMath.Max(0, Days(e, minIri));
                if (uniformMax > 0 && uniformMax >= uniformMin)
                {
                    d.Min = uniformMin;
                    d.Max = uniformMax;
                    d.Mean = (uniformMin + uniformMax) / 2;
                    d.StandardDeviation = (uniformMax - uniformMin) / Math.Sqrt(12);
                    d.Known = true;
                    return d;
                }
            }
            d.Max = Days(e, maxIri);
            if (!(d.Max > 0)) d.Max = d.Mean + d.StandardDeviation * sigmas;
            d.Min = Days(e, minIri);
            if (!(d.Min > 0)) d.Min = JavaMath.Max(0, d.Mean - d.StandardDeviation * sigmas);
            d.Known = true;
            return d;
        }

        public static int TimeCategory(ElementSnapshot e)
        {
            var value = JavaMath.Lower(JavaMath.Trim(e.Value(VsmTimeCategory) ?? ""));
            if (value.StartsWith("main", StringComparison.Ordinal)) return VsmMain;
            if (value.StartsWith("secondary", StringComparison.Ordinal)) return VsmSecondary;
            if (value.StartsWith("waiting", StringComparison.Ordinal) || value.IndexOf("waiting", StringComparison.Ordinal) >= 0) return VsmWaiting;
            if (OneDigitCategory.IsMatch(value)) return value[0] - '0';
            return VsmStandard;
        }

        /// <summary>A chance (0..1) or number stated for the element, if any.</summary>
        public static double? Chance(ElementSnapshot e, string propertyIri)
        {
            var value = e.Value(propertyIri);
            return value != null ? Number(value) : null;
        }

        public static double CostPerExecution(ElementSnapshot e) => Chance(e, CostPerExecutionIri) ?? 0;

        /// <summary>The timeout of a time transition in fractions of a day (0 if it has none or it cannot be read).</summary>
        public static double Timeout(TransitionSnapshot t) => t.Timeout == null ? 0 : ParseDays(t.Timeout) ?? 0;

        /// <summary>Whether a time transition is a timeout of the duration type, the only type SimpleSim can evaluate.</summary>
        public static bool IsDurationTimeout(TransitionSnapshot t)
        {
            if (t.Kind != TransitionKind.Time) return false;
            foreach (var iri in t.TypeIris)
            {
                if (iri.IndexOf("Reminder", StringComparison.Ordinal) >= 0) return false;
            }
            return true;
        }

        private static double Days(ElementSnapshot e, string propertyIri)
        {
            var value = e.Value(propertyIri);
            return (value != null ? ParseDays(value) : null) ?? 0;
        }

        /// <summary>
        /// Reads an xsd duration into fractions of a day. Lenient like the Visio add-in, whose exports can contain a
        /// decimal comma (PT5M2,4S). Years count 365 days and months 30.
        /// </summary>
        public static double? ParseDays(string lexical)
        {
            var text = JavaMath.Trim(lexical);
            var m = DayTime.Match(text);
            if (!m.Success || text == "P" || text.EndsWith("T", StringComparison.Ordinal)) return null;
            var result = Part(m.Groups[2]) * 365 + Part(m.Groups[3]) * 30 + Part(m.Groups[4])
                + Part(m.Groups[5]) / 24 + Part(m.Groups[6]) / (24 * 60) + Part(m.Groups[7]) / (24 * 60 * 60);
            return m.Groups[1].Success ? -result : result;
        }

        private static double Part(Group g) => g.Success ? JavaMath.ParseDecimal(g.Value.Replace(",", ".")) : 0;

        private static double? Number(string lexical) => JavaMath.ParseDouble(JavaMath.Trim(lexical).Replace(",", "."));
    }
}

using System;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// A duration as SiSi describes it (port of Distribution of the Java SiSi). Durations are in fractions of a day, as in
    /// the Visio add-in (1.0 = 24 hours). Mutable: the simulation builds results by adding to them.
    /// </summary>
    internal sealed class Distribution
    {
        public double Mean;
        public double StandardDeviation;
        public double Max;
        public double Min;
        public bool Known;
        private double baseVariance;
        private double weightedMean;
        private double weightedSecondMoment;

        public static Distribution KnownZero() => new Distribution { Known = true };

        public static Distribution Exactly(double days)
        {
            var d = KnownZero();
            d.Mean = days;
            d.Min = days;
            d.Max = days;
            return d;
        }

        /// <summary>Sequence: this, then other.</summary>
        public void Add(Distribution other)
        {
            Mean += other.Mean;
            StandardDeviation = Math.Sqrt(StandardDeviation * StandardDeviation + other.StandardDeviation * other.StandardDeviation);
            Max += other.Max;
            Min += other.Min;
            if (Known) Known = other.Known;
        }

        /// <summary>Adds weight times other (e.g. the usable share of a waiting time).</summary>
        public void AddWeighted(Distribution other, double weight)
        {
            Mean += other.Mean * weight;
            StandardDeviation = Math.Sqrt(StandardDeviation * StandardDeviation
                + other.StandardDeviation * weight * other.StandardDeviation * weight);
            Max += other.Max * weight;
            Min += other.Min * weight;
            if (Known) Known = other.Known;
        }

        /// <summary>Subtracts a duration; no value becomes negative. The deviation stays 0, the result is not known.</summary>
        public Distribution Minus(Distribution other) => new Distribution
        {
            Mean = JavaMath.Max(0, Mean - other.Mean),
            Min = JavaMath.Max(0, Min - other.Min),
            Max = JavaMath.Max(0, Max - other.Max),
        };

        public void Subtract(Distribution other)
        {
            Mean = JavaMath.Max(0, Mean - other.Mean);
            Min = JavaMath.Max(0, Min - other.Min);
            Max = JavaMath.Max(0, Max - other.Max);
        }

        /// <summary>Starts combining alternatives (the child paths of a state); the current deviation is kept as base.</summary>
        public void BeginAlternatives()
        {
            baseVariance = StandardDeviation * StandardDeviation;
            weightedMean = 0;
            weightedSecondMoment = 0;
        }

        /// <summary>Adds one alternative with its chance (mixture).</summary>
        public void AddAlternative(Distribution other, double chance)
        {
            Mean += other.Mean * chance;
            Max += other.Max * chance;
            Min += other.Min * chance;
            weightedMean += chance * other.Mean;
            weightedSecondMoment += chance * (other.StandardDeviation * other.StandardDeviation + other.Mean * other.Mean);
            var mixtureVariance = JavaMath.Max(0, weightedSecondMoment - weightedMean * weightedMean);
            StandardDeviation = Math.Sqrt(baseVariance + mixtureVariance);
            if (Known) Known = other.Known;
        }

        public Distribution Copy() => new Distribution
        {
            Mean = Mean, StandardDeviation = StandardDeviation, Min = Min, Max = Max, Known = Known,
        };

        public TimeStats ToStats() => TimeStats.FromDays(Mean, StandardDeviation, Min, Max, Known);
    }

    /// <summary>Costs per execution as SiSi describes them (port of CostDistribution of the Java SiSi).</summary>
    internal sealed class CostDistribution
    {
        public double Mean;
        public double StandardDeviation;
        public double Max;
        public double Min;
        public bool Known;
        private double baseVariance;
        private double weightedMean;
        private double weightedSecondMoment;

        public static CostDistribution Of(double costPerExecution) => new CostDistribution
        {
            Mean = costPerExecution, Min = costPerExecution, Max = costPerExecution, Known = true,
        };

        public void Add(CostDistribution other)
        {
            Mean += other.Mean;
            StandardDeviation = Math.Sqrt(StandardDeviation * StandardDeviation + other.StandardDeviation * other.StandardDeviation);
            Max += other.Max;
            Min += other.Min;
            if (Known) Known = other.Known;
        }

        public void BeginAlternatives()
        {
            baseVariance = StandardDeviation * StandardDeviation;
            weightedMean = 0;
            weightedSecondMoment = 0;
        }

        public void AddAlternative(CostDistribution other, double chance)
        {
            Mean += other.Mean * chance;
            Max += other.Max * chance;
            Min += other.Min * chance;
            weightedMean += chance * other.Mean;
            weightedSecondMoment += chance * (other.StandardDeviation * other.StandardDeviation + other.Mean * other.Mean);
            var mixtureVariance = JavaMath.Max(0, weightedSecondMoment - weightedMean * weightedMean);
            StandardDeviation = Math.Sqrt(baseVariance + mixtureVariance);
            if (Known) Known = other.Known;
        }

        public CostStats ToStats() => new CostStats(Mean, StandardDeviation, Min, Max);
    }
}

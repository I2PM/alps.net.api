using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// SiSi's results as CSV tables and as a self-contained HTML page (the same format as the Java port's Reports and
    /// FORMAT.md of alps.conformance). Numbers are written with a decimal point whatever the machine's culture.
    /// </summary>
    public static class Reports
    {
        /// <summary>One row per subject: all times (hours), costs, chances and whether the times are known.</summary>
        public static string SubjectsCsv(SimulationResult result)
        {
            var header = new List<string> { "subject", "simulated", "activeKnown", "responsesKnown", "firstSendsKnown" };
            foreach (var t in new[] { "active", "waiting", "untilActivation", "billed", "vsmMain", "vsmSecondary", "vsmWaiting" })
            {
                header.AddRange(new[] { t + "MeanH", t + "SdH", t + "MinH", t + "MaxH" });
            }
            header.AddRange(new[] { "costMean", "costMin", "costMax", "sumOfEndStateChances", "category" });
            var lines = new List<string> { string.Join(";", header) };
            foreach (var s in result.Subjects)
            {
                var row = new List<string> { Csv(s.Name), Bool(s.Simulated), Bool(s.ActiveDuration.Known), Bool(s.ResponsePathsKnown),
                    Bool(s.FirstSendPathsKnown) };
                foreach (var t in new[] { s.ActiveDuration, s.WaitingDuration, s.WaitingUntilActivation, s.BilledDuration,
                             s.VsmMainProcessing, s.VsmSecondaryProcessing, s.VsmWaiting })
                {
                    row.AddRange(new[] { Hours(t.MeanNanos), Hours(t.StandardDeviationNanos), Hours(t.MinNanos), Hours(t.MaxNanos) });
                }
                row.AddRange(new[] { Number(s.Costs.Mean), Number(s.Costs.Min), Number(s.Costs.Max), Number(s.SumOfEndStateChances),
                    Csv(s.Category) });
                lines.Add(string.Join(";", row));
            }
            return string.Join("\n", lines) + "\n";
        }

        /// <summary>One row per end state of each subject with its chance (end states sorted by name).</summary>
        public static string EndStatesCsv(SimulationResult result)
        {
            var lines = new List<string> { "subject;endState;chance" };
            foreach (var s in result.Subjects)
            {
                foreach (var p in SortedChances(s.EndStateChances)) lines.Add($"{Csv(s.Name)};{Csv(p.Key)};{Number(p.Value)}");
            }
            return string.Join("\n", lines) + "\n";
        }

        /// <summary>One row per finding of the model check.</summary>
        public static string FindingsCsv(SimulationResult result)
        {
            var lines = new List<string> { "section;severity;subject;element;message" };
            foreach (var f in result.Findings)
            {
                lines.Add($"{f.Section.ToConstantName()};{f.Severity.ToConstantName()};{Csv(f.Subject)};{Csv(f.ElementIri)};{Csv(f.Message)}");
            }
            return string.Join("\n", lines) + "\n";
        }

        /// <summary>A self-contained HTML page: overview, subjects, value stream summary, categories and the model check.</summary>
        public static string Html(SimulationResult result, string title)
        {
            var out_ = new StringBuilder();
            out_.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>").Append(Esc(title))
                .Append("</title>\n<style>body{font-family:system-ui,sans-serif;margin:2rem;color:#222;max-width:1200px}")
                .Append("table{border-collapse:collapse;margin:.5rem 0 1.5rem}")
                .Append("th,td{border:1px solid #ccc;padding:.25rem .5rem;text-align:right}")
                .Append("th{background:#f2f2f2}td.l,th.l{text-align:left}")
                .Append(".unknown{color:#a60}.ERROR{color:#b00}.WARNING{color:#a60}.NOTE{color:#555}")
                .Append("</style></head><body>\n").Append("<h1>").Append(Esc(title)).Append("</h1>\n");
            var st = result.Settings;
            out_.Append($"<p>SiSi (SimpleSim) for .NET. Recursion depth {st.MaxRecursionDepth}, min/max at")
                .Append($" {JavaMath.DoubleToString(st.SigmasForMinMax)} sigmas, {(st.UseAbsoluteMinMax ? "absolute" : "weighted")} min/max.")
                .Append(" Times in hours; <span class=\"unknown\">orange</span> times are not fully known.</p>\n");
            out_.Append("<h2>Subjects</h2>\n<table><tr><th class=\"l\">Subject</th><th>Active (mean)</th><th>sd</th>")
                .Append("<th>min</th><th>max</th><th>Waiting</th><th>Until activation</th><th>Billed</th>")
                .Append("<th>Costs</th><th>End state chances</th></tr>\n");
            foreach (var s in result.Subjects)
            {
                out_.Append($"<tr><td class=\"l\">{Esc(s.Name)}</td>");
                if (!s.Simulated)
                {
                    out_.Append("<td colspan=\"9\" class=\"l\">not simulated (see the model check)</td></tr>\n");
                    continue;
                }
                var a = s.ActiveDuration;
                var cls = a.Known ? "" : " class=\"unknown\"";
                foreach (var v in new[] { a.MeanNanos, a.StandardDeviationNanos, a.MinNanos, a.MaxNanos }) out_.Append($"<td{cls}>{Hours(v)}</td>");
                out_.Append(Cell(s.WaitingDuration)).Append(Cell(s.WaitingUntilActivation)).Append(Cell(s.BilledDuration));
                out_.Append($"<td>{Number(s.Costs.Mean)}</td><td>{Percent(s.SumOfEndStateChances)}</td></tr>\n");
            }
            out_.Append("</table>\n");
            foreach (var s in result.Subjects)
            {
                if (!s.Simulated) continue;
                out_.Append($"<h3>{Esc(s.Name)}</h3>\n<table><tr><th class=\"l\">Time</th><th>mean</th><th>sd</th>")
                    .Append("<th>min</th><th>max</th></tr>\n");
                foreach (var (label, t) in new[] { ("Overall active time", s.ActiveDuration), ("Inactive/waiting time", s.WaitingDuration),
                             ("Time until first activation", s.WaitingUntilActivation), ("Billed time", s.BilledDuration),
                             ("VSM main processing time", s.VsmMainProcessing), ("VSM secondary processing time", s.VsmSecondaryProcessing),
                             ("VSM internal waiting time", s.VsmWaiting) })
                {
                    out_.Append(Row(label, t));
                }
                out_.Append("</table>\n<table><tr><th class=\"l\">End state</th><th>Chance</th></tr>\n");
                foreach (var p in SortedChances(s.EndStateChances))
                {
                    out_.Append($"<tr><td class=\"l\">{Esc(p.Key)}</td><td>{Percent(p.Value)}</td></tr>\n");
                }
                out_.Append("</table>\n");
                if (s.CategoryTimes.Count > 0) out_.Append(Categories(s.CategoryTimes));
            }
            var vs = result.ValueStream;
            if (vs != null)
            {
                out_.Append("<h2>Value stream summary</h2>\n<table><tr><th class=\"l\">Time</th><th>mean</th><th>min</th>")
                    .Append("<th>max</th></tr>\n");
                foreach (var (label, t) in new[] { ("Message transmission (all messages)", vs.MessageTransmission),
                             ("Main processing (all subjects)", vs.MainProcessing), ("Secondary processing (all subjects)", vs.SecondaryProcessing),
                             ("Waiting (all subjects)", vs.Waiting) })
                {
                    out_.Append($"<tr><td class=\"l\">{Esc(label)}</td><td>{Hours(t.MeanNanos)}</td>")
                        .Append($"<td>{Hours(t.MinNanos)}</td><td>{Hours(t.MaxNanos)}</td></tr>\n");
                }
                foreach (var (label, ns) in new[] { ("Conveyance (internal)", vs.ConveyanceInternalNanos),
                             ("Conveyance (external)", vs.ConveyanceExternalNanos), ("Information flow (internal)", vs.InformationFlowInternalNanos),
                             ("Information flow (external)", vs.InformationFlowExternalNanos) })
                {
                    out_.Append($"<tr><td class=\"l\">{label}</td><td>{Hours(ns)}</td><td></td><td></td></tr>\n");
                }
                out_.Append("</table>\n");
                if (vs.ProcessCategories.Count > 0) out_.Append("<h3>Element categories of the process</h3>\n").Append(Categories(vs.ProcessCategories));
                if (vs.MessageCategories.Count > 0)
                {
                    out_.Append("<h3>Message categories</h3>\n<table><tr><th class=\"l\">Category</th><th>Messages</th>")
                        .Append("<th>Transmission (mean)</th></tr>\n");
                    foreach (var m in vs.MessageCategories)
                    {
                        out_.Append($"<tr><td class=\"l\">{Esc(m.Name)}</td><td>{m.Messages.ToString(CultureInfo.InvariantCulture)}</td>")
                            .Append($"<td>{Hours(m.Time.MeanNanos)}</td></tr>\n");
                    }
                    out_.Append("</table>\n");
                }
            }
            out_.Append($"<h2>Model check ({result.Findings.Count.ToString(CultureInfo.InvariantCulture)})</h2>\n<table><tr><th class=\"l\">Severity</th>")
                .Append("<th class=\"l\">Subject</th><th class=\"l\">Finding</th></tr>\n");
            foreach (var f in result.Findings)
            {
                var severity = f.Severity.ToConstantName();
                out_.Append($"<tr class=\"{severity}\"><td class=\"l\">{severity}</td><td class=\"l\">")
                    .Append($"{Esc(f.Subject)}</td><td class=\"l\">{Esc(f.Message)}</td></tr>\n");
            }
            out_.Append("</table>\n</body></html>\n");
            return out_.ToString();
        }

        /// <summary>The end state chances sorted by state name (ordinal; the names are unique).</summary>
        private static IEnumerable<KeyValuePair<string, double>> SortedChances(IReadOnlyDictionary<string, double> chances) =>
            chances.OrderBy(p => p.Key, StringComparer.Ordinal);

        private static string Categories(IReadOnlyList<CategoryTime> list)
        {
            var out_ = new StringBuilder("<table><tr><th class=\"l\">Category</th><th>Total (mean)</th><th>Do states</th><th>Send states</th>"
                + "<th>Receive states</th></tr>\n");
            foreach (var c in list)
            {
                out_.Append($"<tr><td class=\"l\">{Esc(c.Name)}</td><td>{Hours(c.Total.MeanNanos)}</td>")
                    .Append($"<td>{Hours(c.DoStates.MeanNanos)}</td><td>{Hours(c.SendStates.MeanNanos)}</td>")
                    .Append($"<td>{Hours(c.ReceiveStates.MeanNanos)}</td></tr>\n");
            }
            out_.Append("</table>\n");
            return out_.ToString();
        }

        private static string Row(string label, TimeStats t)
        {
            var cls = t.Known ? "" : " class=\"unknown\"";
            var cells = string.Concat(new[] { t.MeanNanos, t.StandardDeviationNanos, t.MinNanos, t.MaxNanos }.Select(v => $"<td{cls}>{Hours(v)}</td>"));
            return $"<tr><td class=\"l\">{Esc(label)}</td>{cells}</tr>\n";
        }

        private static string Cell(TimeStats t) => $"<td{(t.Known ? "" : " class=\"unknown\"")}>{Hours(t.MeanNanos)}</td>";

        private static string Hours(long nanoseconds) => JavaMath.Fixed(nanoseconds / 3_600_000_000_000d, 2);

        private static string Number(double v) => JavaMath.Fixed(v, 4);

        private static string Percent(double v) => JavaMath.Fixed(v * 100, 1) + "%";

        private static string Bool(bool b) => b ? "true" : "false";

        private static string Csv(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            // a spreadsheet would run a text that starts like this as a formula; the apostrophe makes it a text
            if ("=+-@\t\r".IndexOf(s![0]) >= 0) s = "'" + s;
            if (s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0) return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }

        private static string Esc(string? s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}

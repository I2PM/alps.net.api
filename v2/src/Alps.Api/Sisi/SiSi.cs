using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace Alps.Api.Sisi
{
    /// <summary>
    /// SiSi (SimpleSim) for .NET: the model check and time/chance simulation of the ALPS Visio add-in, working on Alps.Api
    /// models instead of Visio drawings. Experimental, like the Java, Python and TypeScript ports it follows.
    /// </summary>
    /// <remarks>
    /// It computes, for each subject, the time of one run of its behavior (including waiting for messages from others),
    /// its waiting and billed times, costs, the chances to end in each end state, value stream (VSM) times and the times
    /// per element category; and it reports modelling problems it finds while building the paths, in the sections of
    /// the add-in's model check report. The results are identical to the Java port (alps-sisi) and the Python and
    /// TypeScript ports, which port the Visio add-in's VBA.
    /// <para>
    /// Logging (category <c>Alps.Api.Sisi.SiSi</c>, see <see cref="AlpsLogging"/>): a summary of every run at
    /// Information; the subjects, the findings and the number of iterations at Debug.
    /// </para>
    /// <code>
    /// var result = SiSi.Run(doc.ProcessModels[0]);
    /// Console.WriteLine(result.Report());
    /// Console.WriteLine(Reports.SubjectsCsv(result));
    /// var check = ModelCheck.Run(doc.ProcessModels[0]);   // the Model Check button: findings by section, advice
    /// Console.WriteLine(check);                            // or check.ToJson()
    /// </code>
    /// </remarks>
    public static class SiSi
    {
        /// <summary>
        /// The stack of the thread a simulation runs on: path trees are built recursively and can be deep (the default
        /// stack of 1 MB is not always enough).
        /// </summary>
        private static int StackSize => Environment.Is64BitProcess ? 256 * 1024 * 1024 : 64 * 1024 * 1024;

        /// <summary>
        /// Runs SiSi on a process model of a document, with the add-in's default settings (or the given ones). The
        /// document also gives the names of element categories.
        /// </summary>
        public static SimulationResult Run(ProcessModel model, SiSiSettings? settings = null)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            var s = settings ?? SiSiSettings.Defaults();
            var document = model.Document;
            var snapshot = model.Snapshot();
            return Logged(model.Iri, s, () => new Simulation(snapshot, s, document.LabelOf).Run());
        }

        /// <summary>
        /// Runs SiSi on a snapshot; element categories are then named by their IDs, because a snapshot does not hold
        /// the labels of the category classes.
        /// </summary>
        public static SimulationResult Run(ProcessSnapshot model, SiSiSettings? settings = null)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            var s = settings ?? SiSiSettings.Defaults();
            return Logged(model.Iri, s, () => new Simulation(model, s).Run());
        }

        private static SimulationResult Logged(string model, SiSiSettings settings, Func<SimulationResult> run)
        {
            var started = Stopwatch.StartNew();
            var result = OnLargeStack(run);
            var log = AlpsLogging.Logger(typeof(SiSi));
            if (log.IsEnabled(LogLevel.Information))
            {
                log.LogInformation("SiSi on {Model} (depth {Depth}): {Subjects} subject(s), {Findings} finding(s): {Construction} construction,"
                    + " {Additional} additional, {RuntimeChance} runtime chance; {Milliseconds} ms", model, settings.MaxRecursionDepth,
                    result.Subjects.Count, result.Findings.Count, result.FindingsIn(Section.Construction).Count,
                    result.FindingsIn(Section.Additional).Count, result.FindingsIn(Section.RuntimeChance).Count, started.ElapsedMilliseconds);
            }
            return result;
        }

        /// <summary>Runs a function on a thread with a large stack and returns its result (or throws its exception).</summary>
        private static T OnLargeStack<T>(Func<T> work)
        {
            T result = default!;
            ExceptionDispatchInfo? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    result = work();
                }
                catch (Exception e)
                {
                    failure = ExceptionDispatchInfo.Capture(e);
                }
            }, StackSize)
            {
                Name = "SiSi",
                IsBackground = true,
            };
            thread.Start();
            thread.Join();
            failure?.Throw();
            return result;
        }
    }
}

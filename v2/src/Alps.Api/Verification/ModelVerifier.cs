using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// Checks whether a PASS model keeps the rules of the abstract model (specification) it implements. Every
    /// <see cref="Finding"/> names its rule. Experimental, like the Java module alps-verification it follows, with the
    /// same results.
    /// </summary>
    /// <remarks>
    /// What implements what is taken only from <c>abstract-pass-ont:implements</c>, messages from <c>rdfs:subClassOf</c>.
    /// The models may come from several documents or from the same one. None is changed.
    /// <code>
    /// var specification = ModelVerifier.Choose(PassDocument.Load("specification.owl"));
    /// var implementation = ModelVerifier.Choose(PassDocument.Load("implementation.owl"));
    /// var report = ModelVerifier.Verify(specification, implementation);
    /// Console.WriteLine(report);                           // or report.ToJson(), report.Result, report.Findings
    /// </code>
    /// </remarks>
    public static class ModelVerifier
    {
        /// <summary>
        /// Checks a model against one specification. Normally all extension layers of a model apply together;
        /// <paramref name="without"/> is for variants that are never used at the same time.
        /// </summary>
        /// <param name="specification">The specification.</param>
        /// <param name="implementation">The implementing model.</param>
        /// <param name="mode">How to treat what neither model describes.</param>
        /// <param name="without">The IRI, ID or label of each layer to leave out, in either model.</param>
        /// <exception cref="ArgumentException">Neither model has such a layer, or both models are the same.</exception>
        public static VerificationReport Verify(ProcessModel specification, ProcessModel implementation, Mode mode = Mode.OpenWorld,
            IReadOnlyCollection<string>? without = null) =>
            VerifyAll(new[] { specification ?? throw new ArgumentNullException(nameof(specification)) }, implementation, mode, without)[0];

        /// <summary>
        /// Checks a model against several specifications, which may implement each other (rule C1). Links count through the
        /// models between: if I implements C, and C implements B, then I is checked against B as well.
        /// </summary>
        /// <param name="specifications">The specifications.</param>
        /// <param name="implementation">The implementing model.</param>
        /// <param name="mode">How to treat what none of the models describes.</param>
        /// <param name="without">The IRI, ID or label of each layer to leave out, in any of the models.</param>
        /// <returns>
        /// The reports of the implementing model, one per specification in the given order, and then those of every
        /// specification that implements another one of them.
        /// </returns>
        /// <exception cref="ArgumentException">No specification is given, a model is given twice, or no model has such a layer.</exception>
        public static IReadOnlyList<VerificationReport> VerifyAll(IReadOnlyList<ProcessModel> specifications, ProcessModel implementation,
            Mode mode = Mode.OpenWorld, IReadOnlyCollection<string>? without = null)
        {
            if (specifications == null) throw new ArgumentNullException(nameof(specifications));
            if (implementation == null) throw new ArgumentNullException(nameof(implementation));
            without ??= Array.Empty<string>();
            var given = new List<ProcessModel>(specifications) { implementation };
            for (var i = 0; i < given.Count; i++)
            {
                if (given.IndexOf(given[i]) != i) throw new ArgumentException("The same model is given twice: " + given[i].Iri);
            }
            if (specifications.Count == 0) throw new ArgumentException("No specification is given");
            foreach (var name in without)
            {
                if (!given.SelectMany(m => m.Layers).Any(l => IsNamed(l, name))) throw new ArgumentException("No such layer: " + name);
            }
            var documents = new LinkedHashMap<PassDocument, List<ProcessModel>>();
            foreach (var m in given) documents.ComputeIfAbsent(m.Document, () => new List<ProcessModel>()).Add(m);
            var combined = new LinkedHashMap<PassDocument, Extensions.Result>();
            foreach (var d in documents) combined[d.Key] = Extensions.Combine(d.Key, d.Value, without, new Dictionary<string, string>());
            // Links may lead to elements that extensions of a model in another document have replaced.
            var renamed = new Dictionary<PassDocument, Extensions.Result>();
            foreach (var d in documents)
            {
                var names = new Dictionary<string, string>();
                foreach (var other in combined)
                {
                    if (ReferenceEquals(other.Key, d.Key)) continue;
                    foreach (var n in other.Value.Names) names[n.Key] = n.Value;
                }
                renamed[d.Key] = names.Count == 0 ? combined[d.Key] : Extensions.Combine(d.Key, d.Value, without, names);
            }
            var ready = new Dictionary<PassDocument, PassDocument>();
            foreach (var d in documents) ready[d.Key] = Extensions.WithOpenTargets(renamed[d.Key].Document, d.Value, specifications);
            var all = Current(given, ready);
            if (specifications.Count > 1)
            {
                var links = LinksThroughOthers(all);
                if (links.Count > 0)
                {
                    foreach (var d in documents.Keys)
                    {
                        var copy = ready[d];
                        var own = links.Where(l => copy.Element(l.Key) != null).ToList();
                        if (own.Count > 0) ready[d] = Extensions.WithLinks(copy, own);
                    }
                    all = Current(given, ready);
                }
            }
            var remarks = given.Select(m =>
            {
                var own = Iris(m);
                return renamed[m.Document].Remarks.Where(r => own.Contains(r.Element.Iri)).ToList();
            }).ToList();
            var result = new List<VerificationReport>();
            var last = given.Count - 1;
            for (var y = last; y >= 0; y--)
            {
                for (var x = 0; x < last; x++)
                {
                    if (x == y || y != last && !ImplementsPartOf(all[y], all[x])) continue;
                    var others = all.Take(last).Where(m => !m.Equals(all[x]) && !m.Equals(all[y])).ToList();
                    var context = new Context(all[x], all[y], mode, others);
                    foreach (var r in remarks[x]) context.Add(r, true);
                    foreach (var r in remarks[y]) context.Add(r, false);
                    context.CheckOwnSpecifications();
                    new SubjectCheck(context).Run();
                    result.Add(new VerificationReport(Finding.Element.Of(given[x]), Finding.Element.Of(given[y]), mode, context.Findings));
                }
            }
            return result.AsReadOnly();
        }

        private static bool IsNamed(PassElement e, string name) => name == e.Iri || name == e.Id || e.Labels.Values.Contains(name);

        private static List<ProcessModel> Current(List<ProcessModel> given, Dictionary<PassDocument, PassDocument> ready) =>
            given.Select(m => Extensions.Same(ready[m.Document], new[] { m })[0]).ToList();

        private static HashSet<string> Iris(ProcessModel m) => new HashSet<string>(m.Elements().Select(e => e.Iri));

        private static bool ImplementsPartOf(ProcessModel y, ProcessModel x)
        {
            var own = Iris(x);
            return y.Elements().Any(e => Context.Implemented(e).Any(own.Contains));
        }

        /// <summary>For every element what it implements only through elements of the other models.</summary>
        private static LinkedHashMap<string, LinkedHashSet<string>> LinksThroughOthers(List<ProcessModel> all)
        {
            var direct = new LinkedHashMap<string, LinkedHashSet<string>>();
            foreach (var e in all.SelectMany(m => m.Elements()))
            {
                var targets = Context.Implemented(e);
                if (targets.Count > 0) direct.ComputeIfAbsent(e.Iri, () => new LinkedHashSet<string>()).AddAll(targets);
            }
            var result = new LinkedHashMap<string, LinkedHashSet<string>>();
            foreach (var d in direct)
            {
                var seen = new LinkedHashSet<string>();
                var todo = new Queue<string>(d.Value);
                while (todo.Count > 0)
                {
                    var next = todo.Dequeue();
                    if (!seen.Add(next) || direct.Get(next) is not { } further) continue;
                    foreach (var f in further) todo.Enqueue(f);
                }
                seen.RemoveWhere(iri => d.Value.Contains(iri) || iri == d.Key);
                if (seen.Count > 0) result[d.Key] = seen;
            }
            return result;
        }

        /// <summary>
        /// The model of a document with the given IRI, ID or label. The name may be null if the document holds only one
        /// model.
        /// </summary>
        /// <exception cref="ArgumentException">There is no such model, or the choice is not clear.</exception>
        public static ProcessModel Choose(PassDocument document, string? name = null)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            var all = document.ProcessModels;
            var found = name == null ? all : all.Where(m => IsNamed(m, name)).ToList();
            if (found.Count == 1) return found[0];
            throw new ArgumentException((found.Count == 0 ? "No such process model" : "Several process models, name one")
                + "; the file holds: " + Names.List(all.Select(m => Names.Quoted(m) + " <" + m.Iri + ">")));
        }
    }
}

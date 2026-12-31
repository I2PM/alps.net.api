using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// Rule B25: where X says <c>additionalGuardsAllowed = false</c> (at a state, behavior or subject), only the guards of X
    /// may interrupt. That counts for guards that always return too, and for the macros that a state calls.
    /// </summary>
    internal sealed class AdditionalGuards
    {
        /// <summary>A guard of Y that X does not have in some place, or for which that is not known.</summary>
        private sealed record Intruder(Guard Guard, bool Known);

        private sealed record Conflict(Intruder Intruder, PassElement Source);

        /// <summary>The guard that the checked states belong to, or none: a guard of X and the one of Y that implements it.</summary>
        private sealed record Host(Guard? X, Guard? Y);

        private readonly Context context;
        private readonly Subject xSubject;
        private readonly SubjectBehavior xBehavior;
        private readonly IReadOnlyList<Guard> xGuards;
        /// <summary>IRI of a state of X to the state with the property: itself or one around it.</summary>
        private readonly Dictionary<string, PassElement> protectedStates = new Dictionary<string, PassElement>();
        private readonly LinkedHashMap<Conflict, LinkedHashSet<string>> conflicts = new LinkedHashMap<Conflict, LinkedHashSet<string>>();
        private readonly HashSet<string> visited = new HashSet<string>();
        private IReadOnlyList<Guard> yGuards = new List<Guard>();

        public AdditionalGuards(Context context, Subject xSubject, SubjectBehavior xBehavior, IReadOnlyList<Guard> xGuards)
        {
            this.context = context;
            this.xSubject = xSubject;
            this.xBehavior = xBehavior;
            this.xGuards = xGuards;
            foreach (var s in context.X.Elements<State>())
            {
                if (!IsForbidden(s)) continue;
                protectedStates[s.Iri] = s;
                foreach (var inner in Segments.Within(s))
                {
                    if (!protectedStates.ContainsKey(inner.Iri)) protectedStates[inner.Iri] = s;
                }
            }
        }

        public static bool IsForbidden(PassElement e) => e.Values(Alps.additionalGuardsAllowed).Any(v => v == "false" || v == "0");

        /// <summary>Checks a behavior of Y that implements the one of X, with the guards of its subject.</summary>
        public void Check(SubjectBehavior yBehavior, IReadOnlyList<Guard> guards)
        {
            yGuards = guards;
            var segments = Segments.Of(yBehavior);
            var forbidden = IsForbidden(xBehavior) ? xBehavior : null;
            foreach (var s in BehaviorCheck.States(yBehavior))
            {
                var links = Links(s);
                foreach (var p in segments.PathsAround(s))
                {
                    links.AddAll(Links(p.State));
                    links.AddAll(Links(segments.SegmentOf(p)));
                }
                var intruders = yGuards.Where(g => (g.Whole || g.States.Contains(s)) && !IsUnreadable(g) && !InX(g).Any(x => Guards(x, links)))
                    .Select(g => new Intruder(g, true)).ToList();
                Check(s, links, forbidden, intruders, new Host(null, null));
            }
            foreach (var g in yGuards)
            {
                foreach (var x in InX(g))
                {
                    var host = new Host(x, g);
                    var intruders = yGuards.Where(o => o.Whole).Select(o => IntruderOf(o, host, new LinkedHashSet<string>())).OfType<Intruder>().ToList();
                    CheckInside(g.Behavior, intruders, host, null);
                }
            }
            Report();
        }

        private static bool Guards(Guard x, LinkedHashSet<string> links) => x.Whole || x.States.Any(t => links.Contains(t.Iri));

        /// <summary>
        /// This guard, if it can interrupt states inside a guard or macro (B24) and X does not have it there.
        /// </summary>
        /// <param name="g">The guard.</param>
        /// <param name="host">What it interrupts.</param>
        /// <param name="links">What the interrupted state implements, if the guard is limited to certain states.</param>
        private Intruder? IntruderOf(Guard g, Host host, LinkedHashSet<string> links)
        {
            if (g.Equals(host.Y) || IsUnreadable(g)) return null;
            var same = InX(g).Where(x => Guards(x, links)).ToList();
            if (host.Y == null) return same.Count == 0 ? new Intruder(g, true) : null;
            var above = g.IsAbove(host.Y, context.Y);
            if (above == false) return null;
            var known = same.Select(x => x.IsAbove(host.X!, context.X)).ToList();
            if (known.Contains(true)) return null;
            return new Intruder(g, above != null && !known.Contains(null));
        }

        /// <summary>
        /// A macro or guard: all its states are interrupted by the same guards, and by those that name them.
        /// </summary>
        /// <param name="provided">The macro or guard.</param>
        /// <param name="intruders">The guards that interrupt all its states.</param>
        /// <param name="host">The guard the states belong to.</param>
        /// <param name="around">What protects the state that calls the macro, or null.</param>
        private void CheckInside(SubjectBehavior provided, IReadOnlyList<Intruder> intruders, Host host, PassElement? around)
        {
            var key = new List<string> { provided.Iri, host.X?.Behavior.Iri ?? "", host.Y?.Behavior.Iri ?? "", around?.Iri ?? "" };
            foreach (var i in intruders) key.Add(i.Guard.Behavior.Iri + " " + i.Known);
            if (!visited.Add(string.Join("\n", key))) return;
            var links = new LinkedHashSet<string>(context.ImplementedProvided(provided)) { provided.Iri };
            var source = links.Select(context.InX).FirstOrDefault(e => e != null && IsForbidden(e)) ?? around;
            foreach (var s in BehaviorCheck.States(provided))
            {
                var all = new LinkedHashSet<Intruder>(intruders);
                var own = Links(s);
                all.AddAll(yGuards.Where(g => !g.Whole && g.States.Contains(s)).Select(g => IntruderOf(g, host, own)).OfType<Intruder>());
                Check(s, own, source, all.ToList(), host);
            }
        }

        private void Check(State s, LinkedHashSet<string> links, PassElement? behavior, IReadOnlyList<Intruder> intruders, Host host)
        {
            var source = links.Select(l => protectedStates.GetOr(l, null!)).FirstOrDefault(p => p != null)
                ?? behavior ?? (IsForbidden(xSubject) ? xSubject : null);
            if (source != null)
            {
                foreach (var i in intruders) conflicts.ComputeIfAbsent(new Conflict(i, source), () => new LinkedHashSet<string>()).Add(Names.Quoted(s));
            }
            if (s.MacroBehavior is { } own) CheckInside(own, intruders, host, source);
            // Y can also call the macro of X itself.
            foreach (var m in s.Related(StandardPass.referencesMacroBehavior))
            {
                if (context.InX(m.Iri) is SubjectBehavior macro) CheckInside(macro, intruders, host, source);
            }
        }

        private void Report()
        {
            foreach (var c in conflicts)
            {
                var guard = c.Key.Intruder.Guard.Behavior;
                var what = "interrupt " + string.Join(", ", c.Value);
                if (c.Key.Intruder.Known)
                {
                    context.Error("B25", c.Key.Source, guard, "The guard " + Names.Quoted(guard) + " can " + what + ", but "
                        + Names.Quoted(c.Key.Source) + " allows no additional guards.");
                }
                else
                {
                    context.NotSupported(false, guard, "Whether the guard " + Names.Quoted(guard) + " can " + what
                        + " is not known, because a layer or its priority number is missing. " + Names.Quoted(c.Key.Source)
                        + " allows no additional guards.");
                }
            }
        }

        private static LinkedHashSet<string> Links(State s)
        {
            var result = Context.Implemented(s);
            result.Add(s.Iri);
            return result;
        }

        private List<Guard> InX(Guard y)
        {
            var links = context.ImplementedProvided(y.Behavior);
            return xGuards.Where(x => links.Contains(x.Behavior.Iri)).ToList();
        }

        /// <summary>Whether it implements a guard of X that cannot be checked, which is reported elsewhere.</summary>
        private bool IsUnreadable(Guard y)
        {
            var links = context.ImplementedProvided(y.Behavior);
            return Guard.Of(xSubject, context.X).Any(b => links.Contains(b.Iri) && !xGuards.Any(g => g.Behavior.Equals(b)));
        }

        /// <summary>A subject of X without a behavior can forbid guards as well.</summary>
        public static void CheckWithoutBehavior(Context context, Subject x, Subject y)
        {
            if (!IsForbidden(x)) return;
            var own = new HashSet<string>(Guard.Of(x, context.X).Select(b => b.Iri));
            foreach (var b in Guard.Of(y, context.Y))
            {
                if (context.ImplementedProvided(b).Any(own.Contains)) continue;
                context.Error("B25", x, b, Names.Quoted(y) + " has the guard " + Names.Quoted(b) + ", but " + Names.Quoted(x)
                    + " allows no additional guards.");
            }
        }

        /// <summary>Reports where the property stands in X without being understood.</summary>
        public static void CheckPlaces(Context context, ICollection<string> subjects, ICollection<SubjectBehavior> behaviors)
        {
            foreach (var e in context.X.Elements())
            {
                if (!IsForbidden(e) || e is State || e is Subject && subjects.Contains(e.Iri)) continue;
                if (e is SubjectBehavior b && (Context.IsProvided(b) || behaviors.Contains(b))) continue;
                context.NotSupported(true, e, "additionalGuardsAllowed at " + Names.Quoted(e)
                    + " is not supported. It can stand at a state, a behavior or a subject that is not an extension.");
            }
        }
    }
}

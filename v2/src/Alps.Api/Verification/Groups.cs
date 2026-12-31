using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>
    /// Who stands for whom, including subject groups and system interfaces (rule S9). A message of a group counts for every
    /// subject in it.
    /// </summary>
    internal sealed class Groups
    {
        private static readonly IReadOnlyList<Subject> None = new List<Subject>();

        /// <summary>IRI of a subject of X to the subjects of Y that have a link to it.</summary>
        private readonly LinkedHashMap<string, List<Subject>> implementers;
        /// <summary>IRI of a subject of Y to the subjects of X it has a link to.</summary>
        private readonly LinkedHashMap<string, List<Subject>> implemented;
        /// <summary>IRIs of the subjects of X that several subjects of Y share, so that each does only a part (rule S10).</summary>
        private readonly LinkedHashSet<string> split;
        private readonly Dictionary<string, LinkedHashSet<Subject>> xGroups;
        private readonly Dictionary<string, LinkedHashSet<Subject>> yGroups;

        public Groups(IEnumerable<Subject> xSubjects, IEnumerable<Subject> ySubjects, LinkedHashMap<string, List<Subject>> implementers,
            LinkedHashMap<string, List<Subject>> implemented, LinkedHashSet<string> split)
        {
            this.split = split;
            this.implementers = implementers;
            this.implemented = implemented;
            xGroups = GroupsOf(xSubjects);
            yGroups = GroupsOf(ySubjects);
        }

        public static bool IsGroup(PassElement s) => s is Subject && (s.HasType(Alps.SubjectGroup) || s.HasType(Alps.SystemInterfaceSubject));

        /// <summary>Everything inside a group, also in groups inside it.</summary>
        public static LinkedHashSet<Subject> Content(PassElement group)
        {
            var result = new LinkedHashSet<Subject>();
            if (!IsGroup(group)) return result;
            var todo = new Queue<Subject>(((Subject)group).Members);
            while (todo.Count > 0)
            {
                var s = todo.Dequeue();
                if (s.Equals(group) || !result.Add(s) || !IsGroup(s)) continue;
                foreach (var m in s.Members) todo.Enqueue(m);
            }
            return result;
        }

        /// <summary>IRI of a subject to the groups it is in.</summary>
        private static Dictionary<string, LinkedHashSet<Subject>> GroupsOf(IEnumerable<Subject> subjects)
        {
            var result = new Dictionary<string, LinkedHashSet<Subject>>();
            foreach (var g in subjects)
            {
                foreach (var s in Content(g)) result.ComputeIfAbsent(s.Iri, () => new LinkedHashSet<Subject>()).Add(g);
            }
            return result;
        }

        private static IEnumerable<Subject> GroupsAround(Dictionary<string, LinkedHashSet<Subject>> groups, Subject s) =>
            groups.TryGetValue(s.Iri, out var around) ? around : (IEnumerable<Subject>)None;

        private static IEnumerable<Subject> Linked(LinkedHashMap<string, List<Subject>> links, PassElement s) => links.Get(s.Iri) ?? None;

        /// <summary>The exchanges with one for every subject that is or is in the sender or receiver.</summary>
        public static List<Exchange> Expand(IEnumerable<Exchange> exchanges)
        {
            var result = new List<Exchange>();
            foreach (var e in exchanges)
            {
                foreach (var from in WithContent(e.Sender))
                {
                    foreach (var to in WithContent(e.Receiver))
                    {
                        if (!from.Equals(to) || e.Sender.Equals(e.Receiver)) result.Add(new Exchange(e.Element, e.Type, from, to, e.Message));
                    }
                }
            }
            return result;
        }

        private static LinkedHashSet<PassElement> WithContent(PassElement s)
        {
            var result = new LinkedHashSet<PassElement> { s };
            result.AddAll(Content(s));
            return result;
        }

        /// <summary>
        /// The subjects of Y that have to do what a subject of X does. In each of the sets one subject is enough: every
        /// implementer of a normal subject is a set of its own. All that stand for a group or share a subject are one set.
        /// </summary>
        public List<LinkedHashSet<Subject>> Units(PassElement x)
        {
            var result = new List<LinkedHashSet<Subject>>();
            foreach (var y in Linked(implementers, x))
            {
                var unit = new LinkedHashSet<Subject> { y };
                unit.AddAll(Content(y));
                result.Add(unit);
            }
            if (!IsGroup(x) && !split.Contains(x.Iri)) return result;
            var all = new LinkedHashSet<Subject>();
            foreach (var unit in result) all.AddAll(unit);
            foreach (var s in Content(x))
            {
                if (!IsGroup(s))
                {
                    foreach (var unit in Units(s)) all.AddAll(unit);
                    continue;
                }
                foreach (var y in Linked(implementers, s))
                {
                    all.Add(y);
                    all.AddAll(Content(y));
                }
            }
            return all.Count == 0 ? new List<LinkedHashSet<Subject>>() : new List<LinkedHashSet<Subject>> { all };
        }

        /// <summary>All subjects of Y that stand for a subject or group of X.</summary>
        public LinkedHashSet<Subject> Implementers(PassElement x)
        {
            var result = new LinkedHashSet<Subject>();
            foreach (var unit in Units(x)) result.AddAll(unit);
            return result;
        }

        /// <summary>For every subject of X the subjects and groups of Y that may be the partner of a message in its place.</summary>
        public Dictionary<string, List<Subject>> Partners(IEnumerable<Subject> xSubjects)
        {
            var result = new Dictionary<string, List<Subject>>();
            foreach (var x in xSubjects)
            {
                var all = Implementers(x);
                foreach (var y in all.ToList()) all.AddAll(GroupsAround(yGroups, y));
                result[x.Iri] = all.ToList();
            }
            return result;
        }

        /// <summary>What a subject of Y stands for in X: by its links, by those of the groups it is in, and the groups around that.</summary>
        public List<Subject> Covered(PassElement y)
        {
            var result = new LinkedHashSet<Subject>(Linked(implemented, y));
            if (yGroups.TryGetValue(y.Iri, out var around))
            {
                foreach (var g in around) result.AddAll(Linked(implemented, g));
            }
            foreach (var x in result.ToList()) result.AddAll(GroupsAround(xGroups, x));
            return result.ToList();
        }
    }
}

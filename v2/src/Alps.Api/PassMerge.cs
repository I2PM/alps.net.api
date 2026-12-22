using System;
using System.Collections.Generic;
using System.Linq;
using Alps.Api.Internal;

namespace Alps.Api
{
    /// <summary>The kind of a <see cref="MergeConflict"/>.</summary>
    public enum MergeConflictKind
    {
        /// <summary>Both sides changed a single-valued property differently.</summary>
        Value,
        /// <summary>One side deleted an element the other side changed.</summary>
        Deleted,
        /// <summary>The merge produced a validation error neither side had.</summary>
        Invalid,
    }

    /// <summary>A conflict of a three-way merge; <see cref="Text"/> is its line in the conformance suite's <c>conflicts.txt</c>.</summary>
    public sealed class MergeConflict
    {
        internal MergeConflict(MergeConflictKind kind, string text)
        {
            Kind = kind;
            Text = text;
        }

        /// <summary>What kind of conflict it is.</summary>
        public MergeConflictKind Kind { get; }

        /// <summary>
        /// The conflict as one line, e.g. <c>VALUE &lt;...#Customer&gt; &lt;...#hasModelComponentLabel&gt; @en | base: ... | ours: ... | theirs: ...</c>.
        /// </summary>
        public string Text { get; }

        /// <summary>The <see cref="Text"/>.</summary>
        public override string ToString() => Text;
    }

    /// <summary>The result of a three-way merge: the merged document and the conflicts, sorted by their text.</summary>
    public sealed class MergeResult
    {
        internal MergeResult(PassDocument merged, IReadOnlyList<MergeConflict> conflicts)
        {
            Merged = merged;
            Conflicts = conflicts;
        }

        /// <summary>The merged document; it always exists, also with conflicts (then with both values where they collide).</summary>
        public PassDocument Merged { get; }

        /// <summary>The conflicts, sorted by their text (ordinally).</summary>
        public IReadOnlyList<MergeConflict> Conflicts { get; }

        /// <summary>Whether the merge needs no decision.</summary>
        public bool IsClean => Conflicts.Count == 0;
    }

    /// <summary>
    /// Three-way merge of PASS documents: two edits (<c>ours</c>, <c>theirs</c>) of a common earlier version
    /// (<c>base</c>) are combined into one document, and the places where both edits collide are reported as
    /// conflicts. The rules are those of alps.conformance's FORMAT.md, the same in every PASS library:
    /// <list type="bullet">
    /// <item>What either side removed is removed, what either side added is added. The documents are compared by the
    /// statements of their canonical form, so the direction in which a tool wrote a link does not matter.</item>
    /// <item><see cref="MergeConflictKind.Value"/>: both sides changed a value that can only have one (a label in one
    /// language, a transition's target, a behavior's initial state, a duration, ...) differently. The merged document
    /// then has both values.</item>
    /// <item><see cref="MergeConflictKind.Deleted"/>: one side deleted an element that the other side changed.</item>
    /// <item><see cref="MergeConflictKind.Invalid"/>: the merged document has a validation error that neither side had.</item>
    /// </list>
    /// </summary>
    /// <example>
    /// <code>
    /// var r = PassMerge.ThreeWay(baseDoc, ours, theirs);
    /// r.Merged.Save("model.ttl", RdfFormat.CanonicalTurtle);
    /// foreach (var c in r.Conflicts) Console.WriteLine(c);
    /// </code>
    /// </example>
    public static class PassMerge
    {
        /// <summary>The properties the validation shapes allow at most once per element, and alps:extends.</summary>
        private static readonly HashSet<string> SingleValued = new HashSet<string>(new[]
            {
                "hasModelComponentID", "hasPriorityNumber", "hasInitialState", "hasSourceState", "hasTargetState",
                "hasTransitionCondition", "hasMessageType", "hasSender", "hasReceiver", "containsPayloadDescription",
                "hasFunctionSpecification", "hasMaximumSubjectInstanceRestriction", "references",
                "referencesMacroBehavior", "requiresMessageSentFrom", "requiresMessageSentTo",
                "requiresPerformedMessageExchange", "requiresReceptionOfMessage", "requiresSendingOfMessage",
            }.Select(n => CanonicalTurtle.IriTerm("http://www.i2pm.net/standard-pass-ont#" + n))
            .Concat(new[] { CanonicalTurtle.IriTerm("http://www.imi.kit.edu/abstract-pass-ont#extends") }), StringComparer.Ordinal);

        /// <summary>
        /// Merges <paramref name="ours"/> and <paramref name="theirs"/>, two edits of <paramref name="baseDocument"/>.
        /// The documents are not changed. The merged document has ours' base IRI.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// The canonical form refuses one of the documents (see <see cref="RdfFormat.CanonicalTurtle"/>).
        /// </exception>
        public static MergeResult ThreeWay(PassDocument baseDocument, PassDocument ours, PassDocument theirs)
        {
            if (baseDocument == null) throw new ArgumentNullException(nameof(baseDocument));
            if (ours == null) throw new ArgumentNullException(nameof(ours));
            if (theirs == null) throw new ArgumentNullException(nameof(theirs));
            var b = baseDocument.CanonicalTerms();
            var o = ours.CanonicalTerms();
            var t = theirs.CanonicalTerms();
            var bLines = Lines(b);
            var oLines = Lines(o);
            var tLines = Lines(t);

            // (B - ((B - O) u (B - T))) u (O - B) u (T - B)
            var merged = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var l in bLines) if (oLines.Contains(l) && tLines.Contains(l)) merged.Add(l);
            foreach (var l in oLines) if (!bLines.Contains(l)) merged.Add(l);
            foreach (var l in tLines) if (!bLines.Contains(l)) merged.Add(l);

            PassDocument result;
            try
            {
                result = PassDocument.Parse(string.Join("\n", merged) + "\n",
                    new ParseOptions { Format = RdfFormat.NTriples, BaseIri = ours.BaseIri });
            }
            catch (UnreadableDocumentException e)
            {
                throw new InvalidOperationException("The merged statements could not be read: " + e.Message, e);
            }

            var conflicts = new List<MergeConflict>();
            ValueConflicts(b, o, t, conflicts);
            DeleteConflicts(b, o, t, bLines, conflicts);
            InvalidConflicts(result, ours, theirs, conflicts);
            return new MergeResult(result, conflicts.OrderBy(c => c.Text, StringComparer.Ordinal).ToList());
        }

        private static HashSet<string> Lines(List<CanonicalTurtle.Terms> terms) =>
            new HashSet<string>(terms.Select(s => s.Line), StringComparer.Ordinal);

        // ---------------------------------------------------------------- VALUE

        private static void ValueConflicts(List<CanonicalTurtle.Terms> b, List<CanonicalTurtle.Terms> o,
            List<CanonicalTurtle.Terms> t, List<MergeConflict> conflicts)
        {
            var vb = ByKey(b);
            var vo = ByKey(o);
            var vt = ByKey(t);
            var empty = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in vb.Keys.Concat(vo.Keys).Concat(vt.Keys).Distinct(StringComparer.Ordinal))
            {
                var sb = vb.TryGetValue(key, out var x) ? x : empty;
                var so = vo.TryGetValue(key, out var y) ? y : empty;
                var st = vt.TryGetValue(key, out var z) ? z : empty;
                if (so.SetEquals(sb) || st.SetEquals(sb) || so.SetEquals(st)) continue;
                var predicate = key.Split(new[] { ' ' }, 3)[1];
                var single = SingleValued.Contains(predicate)
                    || sb.Concat(so).Concat(st).All(v => v.StartsWith("\"", StringComparison.Ordinal));
                if (single)
                {
                    conflicts.Add(new MergeConflict(MergeConflictKind.Value, "VALUE " + key + " | base: " + Values(sb)
                        + " | ours: " + Values(so) + " | theirs: " + Values(st)));
                }
            }
        }

        /// <summary>Objects by key: subject, predicate and, for a literal with a language tag, " @tag".</summary>
        private static Dictionary<string, HashSet<string>> ByKey(List<CanonicalTurtle.Terms> statements)
        {
            var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var s in statements)
            {
                var key = s.Subject + " " + s.Predicate;
                var language = Language(s.Object);
                if (language != null) key += " @" + language;
                if (!result.TryGetValue(key, out var set)) result[key] = set = new HashSet<string>(StringComparer.Ordinal);
                set.Add(s.Object);
            }
            return result;
        }

        /// <summary>The language tag of a literal term, or null.</summary>
        private static string? Language(string term)
        {
            if (!term.StartsWith("\"", StringComparison.Ordinal)) return null;
            var close = term.LastIndexOf('"');
            return close + 1 < term.Length && term[close + 1] == '@' ? term.Substring(close + 2) : null;
        }

        private static string Values(HashSet<string> values) =>
            values.Count == 0 ? "-" : string.Join(" ", values.OrderBy(v => v, StringComparer.Ordinal));

        // ---------------------------------------------------------------- DELETED

        private static void DeleteConflicts(List<CanonicalTurtle.Terms> b, List<CanonicalTurtle.Terms> o,
            List<CanonicalTurtle.Terms> t, HashSet<string> bLines, List<MergeConflict> conflicts)
        {
            var oSubjects = Subjects(o);
            var tSubjects = Subjects(t);
            var oChanged = MentionedInAdded(o, bLines);
            var tChanged = MentionedInAdded(t, bLines);
            foreach (var s in Subjects(b))
            {
                if (!s.StartsWith("<", StringComparison.Ordinal)) continue; // blank nodes get new names when they change
                if (!oSubjects.Contains(s) && tChanged.Contains(s))
                {
                    conflicts.Add(new MergeConflict(MergeConflictKind.Deleted, "DELETED " + s + " | deleted in ours, changed in theirs"));
                }
                if (!tSubjects.Contains(s) && oChanged.Contains(s))
                {
                    conflicts.Add(new MergeConflict(MergeConflictKind.Deleted, "DELETED " + s + " | deleted in theirs, changed in ours"));
                }
            }
        }

        private static HashSet<string> Subjects(List<CanonicalTurtle.Terms> statements) =>
            new HashSet<string>(statements.Select(s => s.Subject), StringComparer.Ordinal);

        private static HashSet<string> MentionedInAdded(List<CanonicalTurtle.Terms> side, HashSet<string> bLines)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in side)
            {
                if (bLines.Contains(s.Line)) continue;
                result.Add(s.Subject);
                result.Add(s.Object);
            }
            return result;
        }

        // ---------------------------------------------------------------- INVALID

        private static void InvalidConflicts(PassDocument merged, PassDocument ours, PassDocument theirs, List<MergeConflict> conflicts)
        {
            var defaults = ValidationOptions.Defaults();
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var side in new[] { ours, theirs })
            {
                foreach (var i in side.Validate(defaults).Issues) known.Add(Key(i));
            }
            foreach (var i in merged.Validate(defaults).Errors)
            {
                if (known.Contains(Key(i))) continue;
                conflicts.Add(new MergeConflict(MergeConflictKind.Invalid, "INVALID " + i.Rule + " " + i.ElementIri + " | "
                    + i.Message.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ')));
            }
        }

        private static string Key(ValidationIssue i) => i.Rule + "\n" + i.ElementIri + "\n" + i.Message;
    }
}

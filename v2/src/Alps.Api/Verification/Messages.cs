using System;
using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    /// <summary>Whether a message counts as another one.</summary>
    internal enum Match
    {
        Yes,
        No,
        Unknown,
    }

    /// <summary>
    /// Which message counts as which (rules N1 and N2): the same one, one that implements it, or a sub-class of such a
    /// message. Sub-classes are stated on the message itself or on its payload definition.
    /// </summary>
    internal sealed class Messages
    {
        private const string SubClassOf = "http://www.w3.org/2000/01/rdf-schema#subClassOf";

        private readonly Context context;
        /// <summary>Payload IRI to the IRI of the message it describes.</summary>
        private readonly Dictionary<string, string> payloadOwner = new Dictionary<string, string>();

        public Messages(Context context)
        {
            this.context = context;
            foreach (var model in Models())
            {
                // also the stubs of messages of other models
                foreach (var m in model.Document.Elements<MessageSpecification>())
                {
                    foreach (var p in m.Payloads)
                    {
                        if (!payloadOwner.ContainsKey(p.Iri)) payloadOwner[p.Iri] = m.Iri;
                    }
                }
            }
        }

        /// <summary>All models that can say what a message is derived from.</summary>
        private List<ProcessModel> Models()
        {
            var result = new List<ProcessModel> { context.X, context.Y };
            result.AddRange(context.Others);
            return result;
        }

        /// <summary>Whether a message of Y counts as a message of X. A null message of X allows every message.</summary>
        public Match Match(PassElement? inY, PassElement? inX)
        {
            if (inX == null) return Verification.Match.Yes;
            if (inY == null) return Verification.Match.No;
            var wanted = WithPayloads(inX);
            var unknown = false;
            var seen = new HashSet<string>();
            var todo = new Queue<string>(WithPayloads(inY));
            while (todo.Count > 0)
            {
                var iri = todo.Dequeue();
                if (!seen.Add(iri)) continue;
                if (wanted.Contains(iri)) return Verification.Match.Yes;
                foreach (var p in Parents(iri)) todo.Enqueue(p);
                // A link to a specification that is not available says nothing about this one, but M5 reports it.
                foreach (var i in Implemented(iri).Where(IsDescribed)) todo.Enqueue(i);
                if (!IsDescribed(iri)) unknown = true;
            }
            return unknown ? Verification.Match.Unknown : Verification.Match.No;
        }

        /// <summary>Rule N2: at most one parent message.</summary>
        public void CheckParents()
        {
            foreach (var model in new[] { context.X, context.Y })
            {
                var spec = model.Equals(context.X);
                foreach (var m in model.MessageSpecifications)
                {
                    var parents = new LinkedHashSet<string>();
                    // The relation between the messages leads; a payload that belongs to no known message adds nothing to it.
                    var stated = Parents(m.Iri).Count > 0;
                    foreach (var iri in WithPayloads(m))
                    {
                        parents.AddAll(Parents(iri).Where(p => !stated || iri == m.Iri || payloadOwner.ContainsKey(p))
                            .Select(p => payloadOwner.GetOr(p, p)));
                    }
                    parents.Remove(m.Iri);
                    // A parent that another parent already has is only a repetition.
                    var indirect = new HashSet<string>();
                    foreach (var p in parents) indirect.UnionWith(Ancestors(p));
                    parents.RemoveWhere(p => indirect.Contains(p) && !Ancestors(p).Contains(p));
                    if (parents.Count > 1)
                    {
                        context.Add("N2", spec ? Severity.SpecificationError : Severity.Error, spec ? m : null, spec ? null : m,
                            "Message " + Names.Quoted(m) + " has several parent messages: "
                            + string.Join(", ", parents.Select(Names.Local)) + ".");
                    }
                }
            }
        }

        private LinkedHashSet<string> Implemented(string iri)
        {
            var result = new LinkedHashSet<string>();
            foreach (var model in Models())
            {
                var e = model.Document.Element(iri);
                if (e != null) result.AddAll(Context.Implemented(e));
            }
            return result;
        }

        private HashSet<string> Ancestors(string message)
        {
            var result = new HashSet<string>();
            var todo = new Queue<string>();
            todo.Enqueue(message);
            while (todo.Count > 0)
            {
                var iri = todo.Dequeue();
                var own = new LinkedHashSet<string> { iri };
                own.AddAll(payloadOwner.Where(p => p.Value == iri).Select(p => p.Key));
                foreach (var o in own)
                {
                    foreach (var p in Parents(o))
                    {
                        var parent = payloadOwner.GetOr(p, p);
                        if (result.Add(parent)) todo.Enqueue(parent);
                    }
                }
            }
            return result;
        }

        private static LinkedHashSet<string> WithPayloads(PassElement message)
        {
            var result = new LinkedHashSet<string> { message.Iri };
            result.AddAll(message.Related(StandardPass.containsPayloadDescription).Select(p => p.Iri));
            return result;
        }

        /// <summary>The direct parent classes in either model, without the classes of the ontologies and class expressions.</summary>
        private LinkedHashSet<string> Parents(string iri)
        {
            var result = new LinkedHashSet<string>();
            foreach (var model in Models())
            {
                var e = model.Document.Element(iri);
                if (e == null) continue;
                result.AddAll(e.Related(SubClassOf).Select(p => p.Iri).Where(p => p != iri && !StartsWith(p, "_:")
                    && !StartsWith(p, StandardPass.NS) && !StartsWith(p, Alps.NS) && !StartsWith(p, "http://www.w3.org/")));
            }
            return result;
        }

        private static bool StartsWith(string s, string start) => s.StartsWith(start, StringComparison.Ordinal);

        /// <summary>
        /// Whether one of the models describes a message, so that all its parents are known. An element of another namespace
        /// that no model contains is only a stub, the way Visio writes messages of other models.
        /// </summary>
        private bool IsDescribed(string iri)
        {
            foreach (var model in Models())
            {
                if (model.Document.Element(iri) != null && (Names.Namespace(iri) == Names.Namespace(model.Iri)
                    || model.MessageSpecifications.Any(m => WithPayloads(m).Contains(iri)))) return true;
            }
            return false;
        }
    }
}

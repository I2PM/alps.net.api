using System;
using System.Collections.Generic;
using System.Text;

namespace Alps.Api
{
    /// <summary>Kinds of subjects. When a subject has several of the classes, the first kind in this order wins.</summary>
    public enum SubjectKind
    {
        /// <summary>alps:GuardExtension</summary>
        GuardExtension,
        /// <summary>alps:MacroExtension</summary>
        MacroExtension,
        /// <summary>alps:SubjectExtension</summary>
        Extension,
        /// <summary>pass:InterfaceSubject</summary>
        Interface,
        /// <summary>alps:SubjectGroup</summary>
        Group,
        /// <summary>alps:StandAloneMacroSubject</summary>
        StandAloneMacro,
        /// <summary>pass:FullySpecifiedSubject</summary>
        FullySpecified,
        /// <summary>Any other pass:Subject.</summary>
        Other,
    }

    /// <summary>Kinds of subject behaviors.</summary>
    public enum BehaviorKind
    {
        /// <summary>pass:GuardBehavior</summary>
        Guard,
        /// <summary>pass:MacroBehavior</summary>
        Macro,
        /// <summary>alps:ExtensionBehavior</summary>
        Extension,
        /// <summary>pass:SubjectBaseBehavior (or the behavior a subject names with containsBaseBehavior)</summary>
        Base,
        /// <summary>Any other pass:SubjectBehavior.</summary>
        Other,
    }

    /// <summary>Kinds of states.</summary>
    public enum StateKind
    {
        /// <summary>pass:DoState</summary>
        Do,
        /// <summary>pass:SendState</summary>
        Send,
        /// <summary>pass:ReceiveState</summary>
        Receive,
        /// <summary>pass:MacroState</summary>
        Macro,
        /// <summary>pass:ChoiceSegmentPath</summary>
        ChoiceSegmentPath,
        /// <summary>pass:ChoiceSegment</summary>
        ChoiceSegment,
        /// <summary>pass:GenericReturnToOriginReference</summary>
        ReturnToOrigin,
        /// <summary>pass:StateReference</summary>
        Reference,
        /// <summary>alps:GroupState</summary>
        Group,
        /// <summary>alps:StatePlaceHolder</summary>
        Placeholder,
        /// <summary>Any other pass:State (cannot be created).</summary>
        Other,
    }

    /// <summary>Kinds of transitions.</summary>
    public enum TransitionKind
    {
        /// <summary>pass:SendTransition</summary>
        Send,
        /// <summary>pass:ReceiveTransition</summary>
        Receive,
        /// <summary>pass:DoTransition</summary>
        Do,
        /// <summary>pass:TimeTransition (created as a pass:DayTimeTimerTransition)</summary>
        Time,
        /// <summary>pass:SendingFailedTransition</summary>
        SendingFailed,
        /// <summary>pass:UserCancelTransition</summary>
        UserCancel,
        /// <summary>Any other pass:Transition.</summary>
        Other,
    }

    /// <summary>The ALPS transition types.</summary>
    public enum AlpsTransitionType
    {
        /// <summary>alps:AdviceTransitionType</summary>
        Advice,
        /// <summary>alps:FinalizedTransitionType</summary>
        Finalized,
        /// <summary>alps:PrecedenceTransitionType</summary>
        Precedence,
        /// <summary>alps:TriggerTransitionType</summary>
        Trigger,
        /// <summary>alps:FlowRestrictor</summary>
        FlowRestrictor,
        /// <summary>None of them.</summary>
        None,
    }

    /// <summary>Kinds of transition conditions.</summary>
    public enum ConditionKind
    {
        /// <summary>pass:SendTransitionCondition</summary>
        Send,
        /// <summary>pass:ReceiveTransitionCondition</summary>
        Receive,
        /// <summary>pass:DoTransitionCondition</summary>
        Do,
        /// <summary>pass:SendingFailedCondition</summary>
        SendingFailed,
        /// <summary>pass:TimeTransitionCondition</summary>
        Time,
        /// <summary>Any other pass:TransitionCondition.</summary>
        Other,
    }

    /// <summary>Kinds of ALPS model layers.</summary>
    public enum LayerKind
    {
        /// <summary>alps:GuardLayer</summary>
        Guard,
        /// <summary>alps:MacroLayer</summary>
        Macro,
        /// <summary>alps:ExtensionLayer</summary>
        Extension,
        /// <summary>alps:AbstractLayer</summary>
        Abstract,
        /// <summary>alps:BaseLayer</summary>
        Base,
        /// <summary>A plain alps:ModelLayer.</summary>
        Standard,
    }

    /// <summary>
    /// The names of kinds as the other PASS libraries (Java, Python, TypeScript) and the conformance suite write them:
    /// <c>SubjectKind.FullySpecified</c> is <c>FULLY_SPECIFIED</c>, <c>LoadIssueKind.IriRepaired</c> is
    /// <c>IRI_REPAIRED</c>.
    /// </summary>
    public static class KindNames
    {
        /// <summary>The constant name of an enum value: its PascalCase name in UPPER_SNAKE_CASE.</summary>
        public static string ToConstantName(this Enum kind)
        {
            var name = kind.ToString();
            var sb = new StringBuilder(name.Length + 8);
            for (var i = 0; i < name.Length; i++)
            {
                var c = name[i];
                if (i > 0 && char.IsUpper(c)) sb.Append('_');
                sb.Append(char.ToUpperInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>The enum value with a constant name (e.g. <c>FULLY_SPECIFIED</c>) or C# name; throws if there is none.</summary>
        public static T Parse<T>(string name) where T : struct, Enum
        {
            foreach (T value in Enum.GetValues(typeof(T)))
            {
                if (value.ToConstantName() == name || value.ToString() == name) return value;
            }
            throw new ArgumentException($"No {typeof(T).Name} named {name}", nameof(name));
        }
    }

    /// <summary>The ontology class of each kind, in reading order (most specific first).</summary>
    public static class KindClasses
    {
        /// <summary>Subject kinds and their classes.</summary>
        public static readonly IReadOnlyList<KeyValuePair<SubjectKind, string>> Subject = Table(
            (SubjectKind.GuardExtension, Alps.GuardExtension), (SubjectKind.MacroExtension, Alps.MacroExtension),
            (SubjectKind.Extension, Alps.SubjectExtension), (SubjectKind.Interface, StandardPass.InterfaceSubject),
            (SubjectKind.Group, Alps.SubjectGroup), (SubjectKind.StandAloneMacro, Alps.StandAloneMacroSubject),
            (SubjectKind.FullySpecified, StandardPass.FullySpecifiedSubject), (SubjectKind.Other, StandardPass.Subject));

        /// <summary>Behavior kinds and their classes.</summary>
        public static readonly IReadOnlyList<KeyValuePair<BehaviorKind, string>> Behavior = Table(
            (BehaviorKind.Guard, StandardPass.GuardBehavior), (BehaviorKind.Macro, StandardPass.MacroBehavior),
            (BehaviorKind.Extension, Alps.ExtensionBehavior), (BehaviorKind.Base, StandardPass.SubjectBaseBehavior),
            (BehaviorKind.Other, StandardPass.SubjectBehavior));

        /// <summary>State kinds and their classes.</summary>
        public static readonly IReadOnlyList<KeyValuePair<StateKind, string>> State = Table(
            (StateKind.Do, StandardPass.DoState), (StateKind.Send, StandardPass.SendState),
            (StateKind.Receive, StandardPass.ReceiveState), (StateKind.Macro, StandardPass.MacroState),
            (StateKind.ChoiceSegmentPath, StandardPass.ChoiceSegmentPath), (StateKind.ChoiceSegment, StandardPass.ChoiceSegment),
            (StateKind.ReturnToOrigin, StandardPass.GenericReturnToOriginReference), (StateKind.Reference, StandardPass.StateReference),
            (StateKind.Group, Alps.GroupState), (StateKind.Placeholder, Alps.StatePlaceHolder), (StateKind.Other, StandardPass.State));

        /// <summary>Transition kinds and their classes.</summary>
        public static readonly IReadOnlyList<KeyValuePair<TransitionKind, string>> Transition = Table(
            (TransitionKind.Send, StandardPass.SendTransition), (TransitionKind.Receive, StandardPass.ReceiveTransition),
            (TransitionKind.Do, StandardPass.DoTransition), (TransitionKind.Time, StandardPass.TimeTransition),
            (TransitionKind.SendingFailed, StandardPass.SendingFailedTransition),
            (TransitionKind.UserCancel, StandardPass.UserCancelTransition), (TransitionKind.Other, StandardPass.Transition));

        /// <summary>ALPS transition types and their classes.</summary>
        public static readonly IReadOnlyList<KeyValuePair<AlpsTransitionType, string>> AlpsType = Table(
            (AlpsTransitionType.Advice, Alps.AdviceTransitionType), (AlpsTransitionType.Finalized, Alps.FinalizedTransitionType),
            (AlpsTransitionType.Precedence, Alps.PrecedenceTransitionType), (AlpsTransitionType.Trigger, Alps.TriggerTransitionType),
            (AlpsTransitionType.FlowRestrictor, Alps.FlowRestrictor));

        /// <summary>Condition kinds and their classes.</summary>
        public static readonly IReadOnlyList<KeyValuePair<ConditionKind, string>> Condition = Table(
            (ConditionKind.Send, StandardPass.SendTransitionCondition), (ConditionKind.Receive, StandardPass.ReceiveTransitionCondition),
            (ConditionKind.Do, StandardPass.DoTransitionCondition), (ConditionKind.SendingFailed, StandardPass.SendingFailedCondition),
            (ConditionKind.Time, StandardPass.TimeTransitionCondition), (ConditionKind.Other, StandardPass.TransitionCondition));

        /// <summary>Layer kinds and their classes.</summary>
        public static readonly IReadOnlyList<KeyValuePair<LayerKind, string>> Layer = Table(
            (LayerKind.Guard, Alps.GuardLayer), (LayerKind.Macro, Alps.MacroLayer), (LayerKind.Extension, Alps.ExtensionLayer),
            (LayerKind.Abstract, Alps.AbstractLayer), (LayerKind.Base, Alps.BaseLayer), (LayerKind.Standard, Alps.ModelLayer));

        internal static string ClassOf<K>(IReadOnlyList<KeyValuePair<K, string>> table, K kind) where K : struct, Enum
        {
            foreach (var pair in table)
            {
                if (EqualityComparer<K>.Default.Equals(pair.Key, kind)) return pair.Value;
            }
            throw new ArgumentException($"{kind} has no ontology class", nameof(kind));
        }

        private static IReadOnlyList<KeyValuePair<K, string>> Table<K>(params (K Kind, string Class)[] entries)
        {
            var list = new List<KeyValuePair<K, string>>();
            foreach (var (k, c) in entries) list.Add(new KeyValuePair<K, string>(k, c));
            return list;
        }
    }
}

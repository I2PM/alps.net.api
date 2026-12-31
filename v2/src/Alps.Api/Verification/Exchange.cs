using System.Collections.Generic;
using System.Linq;

namespace Alps.Api.Verification
{
    internal enum ExchangeType
    {
        Standard,
        Abstract,
        Finalized,
    }

    /// <summary>A message exchange with its sender, receiver and message.</summary>
    internal sealed class Exchange
    {
        private readonly PassElement? sender;
        private readonly PassElement? receiver;

        public Exchange(PassElement element, ExchangeType type, PassElement? sender, PassElement? receiver, PassElement? message)
        {
            Element = element;
            Type = type;
            this.sender = sender;
            this.receiver = receiver;
            Message = message;
        }

        public PassElement Element { get; }

        public ExchangeType Type { get; }

        /// <summary>The sender; only for complete exchanges.</summary>
        public PassElement Sender => sender!;

        /// <summary>The receiver; only for complete exchanges.</summary>
        public PassElement Receiver => receiver!;

        /// <summary>Null if the model leaves it out.</summary>
        public PassElement? Message { get; }

        public static List<Exchange> Of(ProcessModel model)
        {
            var result = new List<Exchange>();
            foreach (var e in model.Elements())
            {
                var type = LegacyType(e);
                if (type == null)
                {
                    if (e is not MessageExchange) continue;
                    type = e.HasType(Alps.FinalizedMessageExchange) ? ExchangeType.Finalized
                        : e.HasType(Alps.AbstractMessageExchange) ? ExchangeType.Abstract : ExchangeType.Standard;
                }
                result.Add(new Exchange(e, type.Value, First(e, StandardPass.hasSender), First(e, StandardPass.hasReceiver),
                    First(e, StandardPass.hasMessageType)));
            }
            return result;
        }

        /// <summary>The type of an exchange as older Visio exports wrote it, with names the ontology does not have; else null.</summary>
        public static ExchangeType? LegacyType(PassElement e)
        {
            foreach (var t in e.TypeIris)
            {
                if (t == StandardPass.NS + "AbstractMessageExchange" || t == StandardPass.NS + "AbstractMessageConnector"
                    || t == Alps.NS + "AbstractMessageConnector") return ExchangeType.Abstract;
                if (t == StandardPass.NS + "FinalizedMessageExchange" || t == StandardPass.NS + "FinalizedMessageConnector"
                    || t == Alps.NS + "FinalizedMessageConnector") return ExchangeType.Finalized;
            }
            return null;
        }

        private static PassElement? First(PassElement e, string property) => e.Related(property).FirstOrDefault();

        public bool IsComplete => sender != null && receiver != null;

        public bool Connects(string oneIri, string otherIri) => IsComplete && (Sender.Iri == oneIri && Receiver.Iri == otherIri
            || Sender.Iri == otherIri && Receiver.Iri == oneIri);

        public string MessageName => Message == null ? "a message" : Names.Quoted(Message);
    }
}

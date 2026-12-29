// Snapshots (a port of the snapshot part of alps.typescript.api's test/api.test.ts). That snapshots equal the other
// libraries' is checked by ConformanceTests (snapshot.txt).

using System;
using System.Linq;
using System.Numerics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class SnapshotTests
{
    [TestMethod]
    public void CopiesTheModelIntoLinkedImmutableObjects()
    {
        var doc = ApiTests.ParseTtl();
        var snap = doc.ProcessModels[0].Snapshot();
        var subject = snap.Subject("S")!;
        var a = subject.BaseBehavior!.State("A")!;
        Assert.AreEqual("E", a.OutgoingTransitions[0].Target?.Id);
        Assert.AreEqual(5, snap.Size);
        Assert.AreSame(subject, a.Behavior!.Subject);
        Assert.AreSame(a, snap.Element<StateSnapshot>("http://example.org/m#A"));
        Assert.IsNull(snap.Element<TransitionSnapshot>("http://example.org/m#A"));
        Assert.AreEqual("State A", a.ToString());

        // nothing can be changed from outside: no public setters, read-only lists
        var settable = typeof(ProcessSnapshot).Assembly.GetTypes().Where(t => typeof(ElementSnapshot).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties()).Where(p => p.SetMethod?.IsPublic == true).ToList();
        Assert.AreEqual(0, settable.Count, string.Join(", ", settable.Select(p => p.Name)));
        Assert.ThrowsException<NotSupportedException>(() => ((System.Collections.Generic.IList<StateSnapshot>)subject.BaseBehavior.States).Add(a));

        // the snapshot does not follow later changes
        ((State)doc.Element("http://example.org/m#A")!).Id = "A2";
        Assert.AreEqual("A", a.Id);
        Assert.AreEqual("A2", doc.ProcessModels[0].Snapshot().Subject("S")!.BaseBehavior!.States[0].Id);
    }

    [TestMethod]
    public void ReadsAndWritesDurationsLikeJava()
    {
        Assert.AreEqual("PT26H30M", DayTimeDuration.Parse("P1DT2H30M")?.ToString());
        Assert.AreEqual(1500, DayTimeDuration.Parse("PT1.5S")?.Milliseconds);
        Assert.IsNull(DayTimeDuration.Parse("P1M"));
        Assert.IsNull(DayTimeDuration.Parse("PT"));
        Assert.IsNull(DayTimeDuration.Parse("P1DT"));
        Assert.IsNull(DayTimeDuration.Parse("PT1.0123456789S"));
        Assert.AreEqual("PT0S", DayTimeDuration.Parse("P0D")?.ToString());
        Assert.AreEqual("PT48H", DayTimeDuration.Parse("p2d")?.ToString());
        Assert.AreEqual("PT-0.5S", DayTimeDuration.Parse("PT-0.5S")?.ToString());
        Assert.AreEqual("PT-1H-30M", DayTimeDuration.Parse("-PT1H30M")?.ToString());
        Assert.AreEqual("PT59S", DayTimeDuration.Parse("PT+1M-1S")?.ToString());
        Assert.AreEqual("PT0.000000001S", DayTimeDuration.Parse("PT0,000000001S")?.ToString());
        Assert.AreEqual(new BigInteger(1), DayTimeDuration.Parse("PT0.000000001S")?.Nanoseconds);
        Assert.AreEqual(TimeSpan.FromMinutes(90), DayTimeDuration.Parse("PT1H30M")?.ToTimeSpan());
        // as Java: up to a long of seconds, beyond any long number of nanoseconds; no duration beyond that
        var huge = DayTimeDuration.Parse("PT9223372036854775807.999999999S")!;
        Assert.AreEqual("PT2562047788015215H30M7.999999999S", huge.ToString());
        Assert.ThrowsException<OverflowException>(() => huge.ToTimeSpan());
        Assert.IsNull(DayTimeDuration.Parse("PT9223372036854775808S"));
        Assert.IsNull(DayTimeDuration.Parse("PT99999999999999999999H"));
        Assert.IsNull(DayTimeDuration.Parse("PT2562047788015216H"));
        Assert.IsNull(DayTimeDuration.Parse("PT-9223372036854775808.5S"));
        Assert.AreEqual("PT-2562047788015215H-30M-8S", DayTimeDuration.Parse("PT-9223372036854775808S")?.ToString());
        Assert.IsNull(DayTimeDuration.Parse("-PT-9223372036854775808S"));
        Assert.AreEqual("PT2562047788015215H30M7.5S", DayTimeDuration.Parse("-PT-9223372036854775807.5S")?.ToString());
        Assert.AreEqual(DayTimeDuration.Parse("PT60M"), DayTimeDuration.Parse("PT1H"));
    }

    /// <summary>Tools list the behavior of an extension in the extended subject too, for tools that only know standard PASS.</summary>
    [TestMethod]
    [DataRow("A_Guard")] // sorted before the shop
    [DataRow("Z_Guard")] // and after it
    public void BehaviorsListedTwiceBelongToTheExtension(string name)
    {
        var model = PassDocument.Create("http://example.org/twice").CreateProcessModel("M");
        var customer = model.CreateSubject("Customer");
        var shop = model.CreateSubject("Shop");
        var order = model.CreateMessageSpecification("Order");
        var c = customer.CreateBaseBehavior("SBD_Customer");
        c.CreateTransition("Send", c.CreateState("C1", StateKind.Send), c.CreateState("C2", StateKind.Do)).SetMessage(shop, order);
        var guard = model.CreateSubject(name, SubjectKind.GuardExtension);
        guard.ExtendedSubject = shop;
        var behavior = guard.CreateBehavior("SBD_Guard", BehaviorKind.Guard);
        shop.AddRelated(StandardPass.containsBehavior, behavior);
        Assert.AreEqual(guard, behavior.Subject);
        Assert.AreEqual(behavior, shop.Behaviors.Single());

        var receive = behavior.CreateTransition("Receive", behavior.CreateState("G1", StateKind.Receive), behavior.CreateState("G2", StateKind.Do));
        receive.SetMessage(customer, order);
        Assert.AreEqual(1, model.MessageExchanges.Count, "the exchange with the shop serves the guard too");
        var snap = model.Snapshot();
        var send = snap.MatchingSends(snap.Element<TransitionSnapshot>(receive.Iri)!).Single();
        Assert.AreEqual("Send", send.Id);
        Assert.AreEqual("Receive", snap.MatchingReceives(send).Single().Id);
    }
}

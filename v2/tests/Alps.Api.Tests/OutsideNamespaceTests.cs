// Code in a namespace outside Alps, as an application writes it: there "Alps" means the namespace Alps, so the
// vocabulary class Alps.Api.Alps is reached as AlpsTerms. That this file compiles is half the test.

using System.Linq;
using System.Reflection;
using Alps.Api;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ApplicationCode;

[TestClass]
public class OutsideNamespaceTests
{
    [TestMethod]
    public void AlpsTermsIsTheAlpsVocabulary()
    {
        var doc = PassDocument.Create("http://example.org/new");
        var behavior = doc.CreateProcessModel("Model").CreateLayer("Base").CreateSubject("S").CreateBaseBehavior("SBD");
        var state = behavior.CreateState("A", StateKind.Do);
        state.SetValue(AlpsTerms.hasSimpleSimDurationMeanValue, "PT10M", "http://www.w3.org/2001/XMLSchema#dayTimeDuration");
        Assert.AreEqual("PT10M", doc.ElementById<State>("A")!.Value(AlpsTerms.hasSimpleSimDurationMeanValue));
        Assert.AreEqual(Alps.Api.Alps.hasSimpleSimDurationMeanValue, AlpsTerms.hasSimpleSimDurationMeanValue);
        Assert.AreEqual(Alps.Api.Alps.NS, AlpsTerms.NS);
        Assert.AreEqual(Alps.Api.Alps.extends, AlpsTerms.extends);
        // exactly the same constants
        static string[] Constants(System.Type type) => type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => f.Name + "=" + f.GetRawConstantValue()).OrderBy(x => x, System.StringComparer.Ordinal).ToArray();
        CollectionAssert.AreEqual(Constants(typeof(Alps.Api.Alps)), Constants(typeof(AlpsTerms)));
        Assert.IsTrue(Constants(typeof(AlpsTerms)).Length > 100);
    }
}

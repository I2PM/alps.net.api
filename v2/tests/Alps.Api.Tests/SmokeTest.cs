using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Alps.Api.Tests;

[TestClass]
public class SmokeTest
{
    [TestMethod]
    public void DotNetRdfParsesTurtle()
    {
        var g = new VDS.RDF.Graph();
        new VDS.RDF.Parsing.TurtleParser().Load(g, new System.IO.StringReader("<http://a> <http://b> \"c\" ."));
        Assert.AreEqual(1, g.Triples.Count);
    }
}

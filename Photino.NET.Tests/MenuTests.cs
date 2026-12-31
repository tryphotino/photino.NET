using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Photino.NET.Tests;

[TestClass]
public class MenuTests
{
    private const string Definition = """
        [{"id":"file","title":"File","items":[
            {"id":"open","title":"Open"},
            {"separator":true},
            {"id":"recent","title":"Recent","items":[]}
        ]}]
        """;

    [TestMethod]
    public void ChangesRoundTripThroughJson()
    {
        var menu = new PhotinoMenu(Definition);
        menu.Add("recent", """{"id":"a","title":"Résumé"}""");
        menu.SetEnabled("a", false);
        var copy = new PhotinoMenu(menu.ToJson());
        var child = JsonNode.Parse(copy.ToJson())[0]["items"][2]["items"][0];
        Assert.AreEqual("Résumé", child["title"].GetValue<string>());
        Assert.IsFalse(child["enabled"].GetValue<bool>());

        copy.SetEnabled("a", true);
        Assert.IsTrue(JsonNode.Parse(copy.ToJson())[0]["items"][2]["items"][0]["enabled"].GetValue<bool>());
        copy.Remove("recent");
        Assert.ThrowsExactly<KeyNotFoundException>(() => copy.Remove("a"));
        copy.Add(null, """{"id":"tools","title":"Tools","items":[]}""");
        Assert.AreEqual("tools", JsonNode.Parse(copy.ToJson())[1]["id"].GetValue<string>());
    }

    [TestMethod]
    public void InvalidChangesPreservePreviousMenu()
    {
        var menu = new PhotinoMenu(Definition);
        var original = menu.ToJson();
        Assert.ThrowsExactly<JsonException>(() => menu.Add("recent", """{"id":"open","title":"Duplicate"}"""));
        Assert.ThrowsExactly<InvalidOperationException>(() => menu.Add("open", """{"separator":true}"""));
        Assert.ThrowsExactly<JsonException>(() => menu.Add(null, """{"separator":true}"""));
        Assert.ThrowsExactly<KeyNotFoundException>(() => menu.SetEnabled("missing", false));
        Assert.ThrowsExactly<JsonException>(() => menu.Add("recent", """{"id":"bad","title":"hidden\u0000suffix"}"""));
        Assert.AreEqual(original, menu.ToJson());
    }
}

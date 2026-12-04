using FWO.Basics;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class TreeItemTest
    {
        [Test]
        public void ToJson_SerializesTheStructureIndentedFromThisItem()
        {
            TreeItem<string> root = new() { Identifier = "root", IsRoot = true, Header = "Rulebase" };
            root.Children.Add(new TreeItem<string> { Identifier = "child", Parent = root });

            string json = root.ToJson();

            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement rootNode = document.RootElement;
            Assert.Multiple(() =>
            {
                Assert.That(json, Does.Contain(Environment.NewLine));
                Assert.That(rootNode.GetProperty("Identifier").GetString(), Is.EqualTo("root"));
                Assert.That(rootNode.GetProperty("IsRoot").GetBoolean(), Is.True);
                Assert.That(rootNode.GetProperty("Header").GetString(), Is.EqualTo("Rulebase"));
                Assert.That(rootNode.GetProperty("Children")[0].GetProperty("Identifier").GetString(), Is.EqualTo("child"));
            });
        }
    }
}

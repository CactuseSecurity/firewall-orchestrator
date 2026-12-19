using FWO.Data.Labelling;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the actor sets of Illumio rules: label groups become label actors without the App label of the scope, IP
    /// lists stay one set, and groups are merged only where the PCE's OR within a key keeps the meaning.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class IllumioActorSetTest
    {
        private static readonly DynamicIpLabel kScope = new("App", "APP-1");

        private static IllumioActorSet Labels(params string[] labels) => IllumioActorSet.OfLabels(string.Join(" & ", labels), [.. labels], kScope, "Task 1");

        /// <summary>
        /// Four groups of two keys whose values form a full cross product merge into one set, which takes two rounds: no
        /// single pass finds a partner for each group.
        /// </summary>
        [Test]
        public void CrossProductOfTwoKeys_MergesIntoOneSet()
        {
            List<IllumioActorSet> merged = IllumioActorSet.Merged([Labels("OS: Linux", "Stage: Test"), Labels("OS: Windows", "Stage: Prod"),
                Labels("OS: Linux", "Stage: Prod"), Labels("OS: Windows", "Stage: Test")]);

            Assert.Multiple(() =>
            {
                Assert.That(merged, Has.Count.EqualTo(1));
                Assert.That(merged[0].ToJson(), Is.EqualTo("""[{"label":{"key":"OS","value":"Linux"}},{"label":{"key":"OS","value":"Windows"}},""" +
                    """{"label":{"key":"Stage","value":"Prod"}},{"label":{"key":"Stage","value":"Test"}}]"""));
                Assert.That(merged[0].InScope, Is.False);
            });
        }

        /// <summary>Groups that differ in two keys, have other keys or another scope, and IP lists are not merged.</summary>
        [Test]
        public void SetsThatWouldWidenTheRule_AreNotMerged()
        {
            List<IllumioActorSet> merged = IllumioActorSet.Merged([Labels("OS: Linux", "Stage: Test"), Labels("OS: Windows", "Stage: Prod"),
                Labels("OS: Linux"), Labels("OS: Linux", "Stage: Test", "App: APP-1"), IllumioActorSet.OfIpLists(["AppRole: AR1"]),
                IllumioActorSet.OfIpLists(["AppRole: AR2"])]);

            Assert.That(merged, Has.Count.EqualTo(6));
        }

        /// <summary>The App label of the scope is left out; alone it stands for all workloads of the scope.</summary>
        [Test]
        public void AppLabelOfTheScope_IsNoActor()
        {
            IllumioActorSet withOs = Labels("App: APP-1", "OS: Linux");
            IllumioActorSet appOnly = Labels("App: APP-1");
            IllumioActorSet otherApp = Labels("App: APP-2");
            Assert.Multiple(() =>
            {
                Assert.That(withOs.ToJson(), Is.EqualTo("""[{"label":{"key":"OS","value":"Linux"}}]"""));
                Assert.That(withOs.InScope, Is.True);
                Assert.That(appOnly.ToJson(), Is.EqualTo("""[{"actors":"ams"}]"""));
                Assert.That(otherApp.ToJson(), Is.EqualTo("""[{"label":{"key":"App","value":"APP-2"}}]"""));
                Assert.That(otherApp.InScope, Is.False);
                Assert.That(otherApp.NeedsUnscopedConsumers, Is.True);
                Assert.That(withOs.NeedsUnscopedConsumers, Is.False);
            });
        }

        [Test]
        public void IpLists_AreNamedOnceAndLieOutsideTheScope()
        {
            IllumioActorSet ipLists = IllumioActorSet.OfIpLists(["AppRole: AR1", "FWOC1 consumers", "AppRole: AR1"]);
            Assert.Multiple(() =>
            {
                Assert.That(ipLists.ToJson(), Is.EqualTo("""[{"ip_list":{"name":"AppRole: AR1"}},{"ip_list":{"name":"FWOC1 consumers"}}]"""));
                Assert.That(ipLists.IsIpLists, Is.True);
                Assert.That(ipLists.InScope, Is.False);
                Assert.That(ipLists.NeedsUnscopedConsumers, Is.False);
                Assert.That(ipLists.Description, Is.EqualTo("AppRole: AR1 | FWOC1 consumers"));
            });
        }

        [Test]
        public void LabelNameWithoutKeyAndValue_IsRefused()
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(() => IllumioActorSet.OfLabels("G", ["Linux"], kScope, "Task 1"));
            Assert.Multiple(() =>
            {
                Assert.That(exception!.Error.Kind, Is.EqualTo(FirewallWriteErrorKind.InvalidTaskData));
                Assert.That(exception.Message, Does.Contain("'Linux' of 'G' is no label"));
            });
        }
    }
}

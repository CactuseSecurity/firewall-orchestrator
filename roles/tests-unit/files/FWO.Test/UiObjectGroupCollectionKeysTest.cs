using System.Reflection;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report;
using FWO.Ui.Shared;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiObjectGroupCollectionKeysTest
    {
        [Test]
        public void ContentKeysKeepSameIdRowsDistinctByIndex()
        {
            ObjectGroupCollection<ManagementReport> component = new();
            ManagementReport report = new() { Id = 9 };

            Assert.Multiple(() =>
            {
                Assert.That(GetKey(component, report, 0), Is.EqualTo("m-9-0"));
                Assert.That(GetKey(component, report, 1), Is.EqualTo("m-9-1"));
                Assert.That(GetKey(component, null, 2), Is.EqualTo("null-2"));
            });
        }

        [Test]
        public void ContentKeysUseDomainIdentityForEachReportType()
        {
            Assert.Multiple(() =>
            {
                Assert.That(GetKey(new ObjectGroupCollection<Rule>(), new Rule { Id = 7 }, 1), Is.EqualTo("r-7-1"));
                Assert.That(GetKey(new ObjectGroupCollection<OwnerConnectionReport>(),
                    new OwnerConnectionReport { Owner = new FwoOwner { Id = 8 } }, 2), Is.EqualTo("owner-8-2"));
                Assert.That(GetKey(new ObjectGroupCollection<GlobalCommonSvcReport>(),
                    new GlobalCommonSvcReport { Name = "global" }, 3), Is.EqualTo("global-global-3"));
                Assert.That(GetKey(new ObjectGroupCollection<ConnectionReport>(),
                    new ConnectionReport { Name = "connection" }, 4), Is.EqualTo("conn-connection-4"));
                Assert.That(GetKey(new ObjectGroupCollection<string>(), "other", 5), Is.EqualTo("String-5"));
            });
        }

        private static object GetKey<T>(ObjectGroupCollection<T> component, T? content, int index)
        {
            MethodInfo method = typeof(ObjectGroupCollection<T>).GetMethod("GetContentKey", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(ObjectGroupCollection<T>), "GetContentKey");
            return method.Invoke(component, [content, index])
                ?? throw new InvalidOperationException("Content key was null.");
        }
    }
}

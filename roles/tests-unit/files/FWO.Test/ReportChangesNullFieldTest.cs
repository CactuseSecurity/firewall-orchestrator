using FWO.Basics;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report;
using FWO.Report.Filter;
using Newtonsoft.Json;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Covers change reports containing objects whose nullable database columns
    /// (name, comment, uid, member names) are not set.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ReportChangesNullFieldTest
    {
        private const string NewObjectName = "ObjectWithFilledFields";
        private const string NewObjectComment = "CommentAfterChange";
        private const string NewObjectUid = "UidAfterChange";
        private const string NewServiceName = "ServiceWithFilledFields";
        private const string NewServiceComment = "ServiceCommentAfterChange";
        private const string NewServiceUid = "ServiceUidAfterChange";
        private const string kAddedRuleName = "AddedRule";
        private const string kDeletedRuleName = "DeletedRule";
        private const string kIncompleteRuleName = "IncompleteRule";
        private const string kAddedUserName = "AddedUser";
        private const string kDeletedUserName = "DeletedUser";

        // rule changes as the changes report query delivers them: an added rule has no old and a deleted rule no new version
        private const string kRuleChangesFromApi = $$"""
            [
                {
                    "import": { "time": "2023-04-05T12:00:00" },
                    "change_action": "I",
                    "old": null,
                    "new": { "rule_id": 1, "rule_uid": "uid-added", "rule_name": "{{kAddedRuleName}}", "rule_action": "accept" }
                },
                {
                    "import": { "time": "2023-04-05T12:00:00" },
                    "change_action": "D",
                    "old": { "rule_id": 2, "rule_uid": "uid-deleted", "rule_name": "{{kDeletedRuleName}}", "rule_action": "drop" },
                    "new": null
                }
            ]
            """;

        private readonly SimulatedUserConfig userConfig = new();
        private readonly DynGraphqlQuery query = new("TestFilter")
        {
            ReportTimeString = "2023-04-20T17:50:04",
        };
        private readonly TimeFilter timeFilter = new()
        {
            TimeRangeType = TimeRangeType.Fixeddates,
            StartTime = DateTime.Parse("2023-04-19T17:00:04"),
            EndTime = DateTime.Parse("2023-04-20T17:00:04")
        };

        [Test]
        public void ExportToHtml_RendersChangedObject_WhenPreviousValuesAreNull()
        {
            ReportChanges reportChanges = new(query, userConfig, ReportType.Changes, timeFilter, true)
            {
                ReportData = ConstructChangeReportWithNullFields()
            };

            string report = reportChanges.ExportToHtml();

            Assert.Multiple(() =>
            {
                Assert.That(report, Does.Contain(NewObjectName));
                Assert.That(report, Does.Contain(NewObjectComment));
                Assert.That(report, Does.Contain(NewObjectUid));
                Assert.That(report, Does.Contain(NewServiceName));
                Assert.That(report, Does.Contain(NewServiceComment));
                Assert.That(report, Does.Contain(NewServiceUid));
            });
        }

        [Test]
        public void ExportToCsv_RendersChangedObject_WhenPreviousValuesAreNull()
        {
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChanges, timeFilter, true)
            {
                ReportData = ConstructChangeReportWithNullFields()
            };

            string report = reportChanges.ExportToCsv();

            Assert.Multiple(() =>
            {
                Assert.That(report, Does.Contain(NewObjectName));
                Assert.That(report, Does.Contain(NewObjectComment));
                Assert.That(report, Does.Contain(NewServiceName));
                Assert.That(report, Does.Contain(NewServiceComment));
            });
        }

        [Test]
        public void ExportToJson_RendersChangedObject_WhenPreviousValuesAreNull()
        {
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChanges, timeFilter, true)
            {
                ReportData = ConstructChangeReportWithNullFields()
            };

            string report = reportChanges.ExportToJson();

            Assert.Multiple(() =>
            {
                Assert.That(report, Does.Contain(NewObjectName));
                Assert.That(report, Does.Contain(NewObjectComment));
                Assert.That(report, Does.Contain(NewServiceName));
                Assert.That(report, Does.Contain(NewServiceComment));
            });
        }

        [Test]
        public void RuleChangesFromApi_LackTheMissingRuleVersion()
        {
            RuleChange[] ruleChanges = DeserializeRuleChangesFromApi();

            Assert.Multiple(() =>
            {
                Assert.That(ruleChanges[0].OldRule, Is.Null);
                Assert.That(ruleChanges[1].NewRule, Is.Null);
            });
        }

        [Test]
        public void Exports_RenderAddedAndDeletedRules_WhenTheMissingRuleVersionIsNull()
        {
            ReportChanges changes = new(query, userConfig, ReportType.Changes, timeFilter, true)
            {
                ReportData = ConstructRuleChangeReportFromApi()
            };
            ReportChanges resolvedChanges = new(query, userConfig, ReportType.ResolvedChanges, timeFilter, true)
            {
                ReportData = ConstructRuleChangeReportFromApi()
            };

            // the html body is what the import change notifications with layout "html in email" contain
            List<string> reports = [changes.ExportToHtml(), changes.ExportToHtmlBody(), resolvedChanges.ExportToCsv(), resolvedChanges.ExportToJson()];

            Assert.Multiple(() =>
            {
                foreach (string report in reports)
                {
                    Assert.That(report, Does.Contain(kAddedRuleName));
                    Assert.That(report, Does.Contain(kDeletedRuleName));
                }
            });
        }

        [Test]
        public void Exports_RenderObjectServiceAndUserChanges_WhenTheMissingVersionIsNull()
        {
            ReportChanges changes = new(query, userConfig, ReportType.Changes, timeFilter, true)
            {
                ReportData = ConstructChangeReportWithMissingVersions()
            };
            ReportChanges resolvedChanges = new(query, userConfig, ReportType.ResolvedChanges, timeFilter, true)
            {
                ReportData = ConstructChangeReportWithMissingVersions()
            };

            List<string> reports = [changes.ExportToHtml(), resolvedChanges.ExportToCsv(), resolvedChanges.ExportToJson()];

            Assert.Multiple(() =>
            {
                foreach (string report in reports)
                {
                    Assert.That(report, Does.Contain(NewObjectName));
                    Assert.That(report, Does.Contain(NewServiceName));
                    Assert.That(report, Does.Contain(kAddedUserName));
                    Assert.That(report, Does.Contain(kDeletedUserName));
                    Assert.That(report, Does.Contain(kIncompleteRuleName));
                }
            });
        }

        [Test]
        public void ExportToHtml_RendersChangedObject_WhenAllValuesStayNull()
        {
            ReportChanges reportChanges = new(query, userConfig, ReportType.Changes, timeFilter, true)
            {
                ReportData = ConstructChangeReportWithoutAnyValues()
            };

            string report = reportChanges.ExportToHtml();

            // nothing was filled, so no value may be marked as added or deleted
            Assert.Multiple(() =>
            {
                Assert.That(report, Does.Contain("network_object_modified"));
                Assert.That(report, Does.Not.Contain(GlobalConst.kStyleDeleted));
                Assert.That(report, Does.Not.Contain(GlobalConst.kStyleAdded));
            });
        }

        [Test]
        public void ExportToJson_RendersEmptyValues_WhenAllValuesStayNull()
        {
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChanges, timeFilter, true)
            {
                ReportData = ConstructChangeReportWithoutAnyValues()
            };

            string report = reportChanges.ExportToJson();

            // null columns are exported as empty values instead of being dropped from the document
            Assert.Multiple(() =>
            {
                Assert.That(report, Does.Contain("\"comment\": \"\""));
                Assert.That(report, Does.Not.Contain($"{userConfig.GetText("deleted")}:"));
                Assert.That(report, Does.Not.Contain($"{userConfig.GetText("added")}:"));
            });
        }

        private static RuleChange[] DeserializeRuleChangesFromApi()
        {
            return JsonConvert.DeserializeObject<RuleChange[]>(kRuleChangesFromApi) ?? [];
        }

        private static ReportData ConstructRuleChangeReportFromApi()
        {
            return new ReportData()
            {
                ManagementData =
                [
                    new ()
                    {
                        Name = "TestMgt",
                        Devices = [ new () { Name = "TestDev" } ],
                        RuleChanges = DeserializeRuleChangesFromApi(),
                        ObjectChanges = [],
                        ServiceChanges = []
                    }
                ]
            };
        }

        /// <summary>
        /// Builds a change report with an added object, a deleted service, an added and a deleted user, whose missing
        /// version is null, and a modified rule whose new version is missing (inconsistent data).
        /// </summary>
        /// <returns>The report data.</returns>
        private static ReportData ConstructChangeReportWithMissingVersions()
        {
            ChangeImport changeImport = new() { Time = new DateTime(2023, 04, 05, 12, 0, 0) };
            Rule incompleteRule = new() { Id = 3, Uid = "uid-incomplete", Name = kIncompleteRuleName, Action = "accept" };
            return new ReportData()
            {
                ManagementData =
                [
                    new ()
                    {
                        Name = "TestMgt",
                        Devices = [ new () { Name = "TestDev" } ],
                        RuleChanges = [new() { ChangeImport = changeImport, ChangeAction = 'C', OldRule = incompleteRule, NewRule = null }],
                        ObjectChanges = [new() { ChangeImport = changeImport, ChangeAction = 'I', OldObject = null, NewObject = BuildFilledObject(1) }],
                        ServiceChanges = [new() { ChangeImport = changeImport, ChangeAction = 'D', OldService = BuildFilledService(1), NewService = null }],
                        UserChanges =
                        [
                            new() { ChangeImport = changeImport, ChangeAction = 'I', OldUser = null, NewUser = new() { Id = 1, Name = kAddedUserName } },
                            new() { ChangeImport = changeImport, ChangeAction = 'D', OldUser = new() { Id = 2, Name = kDeletedUserName }, NewUser = null }
                        ]
                    }
                ]
            };
        }

        private static ReportData ConstructChangeReportWithNullFields()
        {
            return ConstructChangeReport(BuildObjectWithNullFields(1), BuildFilledObject(2), BuildServiceWithNullFields(1), BuildFilledService(2));
        }

        private static ReportData ConstructChangeReportWithoutAnyValues()
        {
            return ConstructChangeReport(BuildObjectWithNullFields(1), BuildObjectWithNullFields(2), BuildServiceWithNullFields(1), BuildServiceWithNullFields(2));
        }

        private static ReportData ConstructChangeReport(NetworkObject oldObject, NetworkObject newObject, NetworkService oldService, NetworkService newService)
        {
            ObjectChange objectChange = new()
            {
                ChangeAction = 'C',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldObject = oldObject,
                NewObject = newObject
            };
            ServiceChange serviceChange = new()
            {
                ChangeAction = 'C',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldService = oldService,
                NewService = newService
            };

            return new ReportData()
            {
                ManagementData =
                [
                    new ()
                    {
                        Name = "TestMgt",
                        Devices = [ new () { Name = "TestDev" } ],
                        RuleChanges = [],
                        ObjectChanges = [objectChange],
                        ServiceChanges = [serviceChange]
                    }
                ]
            };
        }

        /// <summary>
        /// Builds an object as it arrives from the database when the nullable columns are empty.
        /// </summary>
        /// <param name="id">Object id.</param>
        /// <returns>The object without any optional value.</returns>
        private static NetworkObject BuildObjectWithNullFields(int id)
        {
            return new NetworkObject
            {
                Id = id,
                Name = null!,
                Comment = null!,
                Uid = null!,
                MemberNames = null!,
                IP = "1.2.3.4/32",
                IpEnd = "1.2.3.4/32",
                Type = new NetworkObjectType() { Name = ObjectType.Network }
            };
        }

        private static NetworkObject BuildFilledObject(int id)
        {
            return new NetworkObject
            {
                Id = id,
                Name = NewObjectName,
                Comment = NewObjectComment,
                Uid = NewObjectUid,
                MemberNames = "MemberAfterChange",
                IP = "1.2.3.4/32",
                IpEnd = "1.2.3.4/32",
                Type = new NetworkObjectType() { Name = ObjectType.Network }
            };
        }

        /// <summary>
        /// Builds a service as it arrives from the database when the nullable columns are empty.
        /// </summary>
        /// <param name="id">Service id.</param>
        /// <returns>The service without any optional value.</returns>
        private static NetworkService BuildServiceWithNullFields(int id)
        {
            return new NetworkService
            {
                Id = id,
                Name = null!,
                Comment = null!,
                Uid = null!,
                MemberNames = null!,
                DestinationPort = 443,
                DestinationPortEnd = 443,
                Protocol = new NetworkProtocol { Id = 6, Name = "TCP" }
            };
        }

        private static NetworkService BuildFilledService(int id)
        {
            return new NetworkService
            {
                Id = id,
                Name = NewServiceName,
                Comment = NewServiceComment,
                Uid = NewServiceUid,
                MemberNames = "ServiceMemberAfterChange",
                DestinationPort = 443,
                DestinationPortEnd = 443,
                Protocol = new NetworkProtocol { Id = 6, Name = "TCP" }
            };
        }
    }
}

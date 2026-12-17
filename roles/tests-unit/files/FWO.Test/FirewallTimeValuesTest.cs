using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;
using static FWO.Test.FirewallWriteTestSupport;

namespace FWO.Test
{
    /// <summary>
    /// Tests the time objects of the firewall write library: time object steps of object tasks, the time list of new
    /// rules, the time field of changed rules and the refusal to write a rule without its requested time restriction.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class FirewallTimeValuesTest
    {
        private const int kTcp = 6;
        private const string kTimeName = "20261231";
        private static readonly DateTime kStart = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kEnd = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc).AddDays(1).AddTicks(-1);
        private static readonly List<FirewallWriteOperation> kTimeOperations =
            [FirewallWriteOperation.TimeCreate, FirewallWriteOperation.TimeModify, FirewallWriteOperation.TimeDelete];

        private static string Value(FirewallWriteStep step, string placeholder) => step.Values[placeholder].Value;

        private static WfImplElement Time(string? name, DateTime? start, DateTime? end, RequestAction action = RequestAction.create) => new()
        {
            Name = name,
            StartTime = start,
            EndTime = end,
            Field = ElemFieldType.time.ToString(),
            ImplAction = action.ToString()
        };

        private static List<FirewallWriteStep> Plan(WfImplTask task, int deviceTypeId = FirewallVendors.kCheckPointR8x) =>
            ImplTaskStepPlanner.Plan(task, Context(deviceTypeId), null);

        private static WfImplTask Access(params WfImplElement[] extraElements)
        {
            List<WfImplElement> elements =
            [
                Network("src", "10.0.0.1"), Network("dst", "10.0.0.2", field: ElemFieldType.destination), Service("tcp_443", kTcp, 443), .. extraElements
            ];
            WfImplTask task = Task(WfTaskType.access, [.. elements]);
            task.RuleAction = 1;
            return task;
        }

        private static WfImplTask RuleModify(params WfImplElement[] extraElements)
        {
            List<WfImplElement> elements =
            [
                Rule("uid-1"), Network("src", null, action: RequestAction.unchanged),
                Network("dst", null, field: ElemFieldType.destination, action: RequestAction.unchanged),
                Service("tcp_443", kTcp, 443, action: RequestAction.unchanged), .. extraElements
            ];
            WfImplTask task = Task(WfTaskType.rule_modify, [.. elements]);
            task.RuleAction = 1;
            return task;
        }

        private static void AssertKind(FirewallWriteErrorKind kind, TestDelegate action)
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(action);
            Assert.That(exception?.Error.Kind, Is.EqualTo(kind));
        }

        [Test]
        public void ObjectCreate_WritesStartAndEndInLocalTimeToTheMinute()
        {
            FirewallWriteStep step = Plan(Task(WfTaskType.object_create, Time(kTimeName, kStart, kEnd))).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(step.Operation, Is.EqualTo(FirewallWriteOperation.TimeCreate));
                Assert.That(step.TargetName, Is.EqualTo(kTimeName));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeName), Is.EqualTo(kTimeName));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeStartNow), Is.EqualTo("false"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeStartDate), Is.EqualTo("01-Jul-2026"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeStartTime), Is.EqualTo("00:00"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeEndNever), Is.EqualTo("false"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeEndDate), Is.EqualTo("31-Dec-2026"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeEndTime), Is.EqualTo("23:59"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeEndIso), Is.EqualTo("2026-12-31T23:59"));
                Assert.That(Value(step, FirewallWritePlaceholders.Comment), Is.EqualTo("comment"));
            }
        }

        [Test]
        public void ObjectCreate_WithoutStartAndEndStartsNowAndNeverEnds()
        {
            FirewallWriteStep step = Plan(Task(WfTaskType.object_create, Time(kTimeName, null, null))).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(step, FirewallWritePlaceholders.TimeStartNow), Is.EqualTo("true"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeEndNever), Is.EqualTo("true"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeEndDate), Is.EqualTo(Value(step, FirewallWritePlaceholders.TimeStartDate)));
            }
        }

        /// <summary>The management reads times without offset on its own clock, so the instants are written as its clock readings.</summary>
        [Test]
        public void ObjectCreate_WritesTheClockOfTheManagementZone()
        {
            TimeZoneInfo berlin = FWO.Basics.FwoTime.Resolve("Europe/Berlin", TimeZoneInfo.Utc);
            DateTime winterEnd = new(2026, 12, 31, 22, 59, 0, DateTimeKind.Utc);
            DateTime summerStart = new(2026, 6, 30, 22, 0, 0, DateTimeKind.Utc);
            FirewallWriteContext context = Context(FirewallVendors.kCheckPointR8x) with { ManagementZone = berlin };
            FirewallWriteStep step = ImplTaskStepPlanner.Plan(Task(WfTaskType.object_create, Time(kTimeName, summerStart, winterEnd)), context, null).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(step, FirewallWritePlaceholders.TimeStartIso), Is.EqualTo("2026-07-01T00:00"));
                Assert.That(Value(step, FirewallWritePlaceholders.TimeEndIso), Is.EqualTo("2026-12-31T23:59"));
            }
        }

        [Test]
        public void ObjectModify_UsesTheElementActions()
        {
            WfImplTask task = Task(WfTaskType.object_modify, Time("t1", null, kEnd, RequestAction.create), Time("t2", null, kEnd, RequestAction.modify),
                Time("t3", null, null, RequestAction.delete), Time("t4", null, kEnd, RequestAction.unchanged));

            List<FirewallWriteStep> steps = Plan(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kTimeOperations));
                Assert.That(steps[2].Values.ContainsKey(FirewallWritePlaceholders.TimeStartNow), Is.False);
            }
        }

        [Test]
        public void TimeObjects_WithInvalidNameOrPeriod_AreRefused()
        {
            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(Task(WfTaskType.object_create, Time(null, null, kEnd))));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(Task(WfTaskType.object_create, Time("123456789012", null, kEnd))));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(Task(WfTaskType.object_create, Time(kTimeName, kEnd, kStart))));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData,
                    () => FirewallTimeValues.TimeStep(Time(kTimeName, null, kEnd), "keep", FirewallVendorProfile.For(FirewallVendor.CheckPoint), "", TimeZoneInfo.Utc));
            }
        }

        [Test]
        public void TimeNames_HaveNoLengthLimitOnVendorsWithoutTimeObjects()
        {
            string name = FirewallTimeValues.TimeName(Time("a-very-long-time-name", null, kEnd), FirewallVendorProfile.For(FirewallVendor.FortiOs));
            Assert.That(name, Is.EqualTo("a-very-long-time-name"));
        }

        [Test]
        public void Access_WithoutTimeElementWritesTheAnyTime()
        {
            FirewallWriteStep rule = Plan(Access())[^1];

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleTimes), Is.EqualTo("[\"Any\"]"));
                Assert.That(rule.RequiredPlaceholders, Is.Empty);
            }
        }

        [Test]
        public void Access_WithTimeElementRequiresTheTimeInTheTemplate()
        {
            FirewallWriteStep rule = Plan(Access(Time(kTimeName, null, kEnd)))[^1];
            FirewallWriteDefault shipped = FirewallWriteDefaults.Get(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.RuleCreate)!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleTimes), Is.EqualTo($"[\"{kTimeName}\"]"));
                Assert.That(rule.RequiredPlaceholders.Keys, Does.Contain(FirewallWritePlaceholders.RuleTimes));
                Assert.That(shipped.Template, Does.Contain("\"time\":@@RULE_TIMES@@"));
                AssertKind(FirewallWriteErrorKind.Unsupported,
                    () => FirewallTemplateRenderer.Render(rule, "POST add-access-rule", """{"name":"@@RULE_NAME@@","service":@@RULE_SERVICES@@}"""));
            }
        }

        [Test]
        public void Access_WithTimeElementOnVendorWithoutTimeObjects_IsNotRendered()
        {
            WfImplTask task = Access(Time(kTimeName, null, kEnd));
            FirewallWriteStep rule = Plan(task, FirewallVendors.kFortiOsGateway)[^1];
            FirewallWriteDefault shipped = FirewallWriteDefaults.Get(FirewallVendors.kFortiOsGateway, FirewallWriteOperation.RuleCreate)!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(Value(rule, FirewallWritePlaceholders.RuleTimes), Is.EqualTo($"[\"{kTimeName}\"]"));
                Assert.That(shipped.Template, Does.Not.Contain(FirewallWritePlaceholders.RuleTimes));
                AssertKind(FirewallWriteErrorKind.Unsupported, () => FirewallTemplateRenderer.Render(rule, shipped.Endpoint, shipped.Template));
            }
        }

        [Test]
        public void RuleModify_WithoutTimeChangeKeepsTheTimeOfTheRule()
        {
            FirewallWriteStep withoutTime = Plan(RuleModify()).Single();
            FirewallWriteStep unchangedTime = Plan(RuleModify(Time(kTimeName, null, kEnd, RequestAction.unchanged))).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(withoutTime.Operation, Is.EqualTo(FirewallWriteOperation.RuleModify));
                Assert.That(RenderCheckPointRuleModify(withoutTime)["time"], Is.Null, "without time change the call leaves the time of the rule as it is");
                Assert.That(RenderCheckPointRuleModify(unchangedTime)["time"], Is.Null);
                Assert.That(withoutTime.RequiredPlaceholders.Keys, Does.Not.Contain(FirewallWritePlaceholders.RuleTimeField));
            }
        }

        [Test]
        public void RuleModify_AddedTimeIsWrittenInTheSameCall()
        {
            FirewallWriteStep step = Plan(RuleModify(Time("old", null, kStart, RequestAction.delete), Time(kTimeName, null, kEnd))).Single();
            JsonNode body = RenderCheckPointRuleModify(step);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(step.Operation, Is.EqualTo(FirewallWriteOperation.RuleModify));
                Assert.That(body["time"]!.AsArray().Single()!.GetValue<string>(), Is.EqualTo(kTimeName));
                Assert.That(body["uid"]!.GetValue<string>(), Is.EqualTo("uid-1"));
                Assert.That(body["service"], Is.Not.Null);
                Assert.That(step.RequiredPlaceholders.Keys, Does.Contain(FirewallWritePlaceholders.RuleTimeField));
            }
        }

        [Test]
        public void RuleModify_RemovedTimeSetsTheRuleBackToAny()
        {
            FirewallWriteStep step = Plan(RuleModify(Time(kTimeName, null, kEnd, RequestAction.delete))).Single();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(RenderCheckPointRuleModify(step)["time"]!.AsArray().Single()!.GetValue<string>(), Is.EqualTo("Any"));
                Assert.That(step.RequiredPlaceholders.Keys, Does.Contain(FirewallWritePlaceholders.RuleTimeField));
            }
        }

        [Test]
        public void RuleModify_TemplateWithoutTimeFieldFailsBeforeAnythingIsSent()
        {
            FirewallWriteStep forti = Plan(RuleModify(Time(kTimeName, null, kEnd)), FirewallVendors.kFortiOsGateway).Single();
            FirewallWriteDefault fortiDefault = FirewallWriteDefaults.Get(FirewallVendors.kFortiOsGateway, FirewallWriteOperation.RuleModify)!;
            FirewallWriteStep checkPoint = SetLayer(Plan(RuleModify(Time(kTimeName, null, kEnd, RequestAction.delete))).Single());
            FirewallWriteDefault checkPointDefault = FirewallWriteDefaults.Get(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.RuleModify)!;
            string customizedTemplate = checkPointDefault.Template.Replace(FirewallWritePlaceholders.RuleTimeField, "");

            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.Unsupported, () => FirewallTemplateRenderer.Render(forti, fortiDefault.Endpoint, fortiDefault.Template));
                AssertKind(FirewallWriteErrorKind.Unsupported, () => FirewallTemplateRenderer.Render(checkPoint, checkPointDefault.Endpoint, customizedTemplate));
            }
        }

        [Test]
        public void LabelVendor_RefusesRulesWithTimeButDeletesThem()
        {
            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.Unsupported, () => Plan(Access(Time(kTimeName, null, kEnd)), FirewallVendors.kGuardicoreManagement));
                AssertKind(FirewallWriteErrorKind.Unsupported, () => FirewallTimeValues.EnsureNoRuleTime(RuleModify(Time(kTimeName, null, kEnd)), "x"));
                Assert.DoesNotThrow(() => FirewallTimeValues.EnsureNoRuleTime(RuleModify(Time(kTimeName, null, kEnd, RequestAction.delete)), "x"));
                Assert.DoesNotThrow(() => FirewallTimeValues.EnsureNoRuleTime(RuleModify(), "x"));
            }
        }

        [Test]
        public void SetRuleTimes_WithoutAnyTimeMarksTheValueMissing()
        {
            FirewallWriteStep step = new(FirewallWriteOperation.RuleCreate);
            FirewallTimeValues.SetRuleTimes(step, RuleModify(), FirewallVendorProfile.For(FirewallVendor.FortiOs));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(step.Values[FirewallWritePlaceholders.RuleTimes].MissingReason, Is.Not.Null);
                Assert.That(step.RequiredPlaceholders, Is.Empty);
            }
        }

        private static FirewallWriteStep SetLayer(FirewallWriteStep step) => step.SetText(FirewallWritePlaceholders.LayerName, "Network");

        private static JsonNode RenderCheckPointRuleModify(FirewallWriteStep step)
        {
            FirewallWriteDefault shipped = FirewallWriteDefaults.Get(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.RuleModify)!;
            return JsonNode.Parse(FirewallTemplateRenderer.Render(SetLayer(step), shipped.Endpoint, shipped.Template).Body!)!;
        }
    }
}

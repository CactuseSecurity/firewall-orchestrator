using FWO.Data.Middleware;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Services;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class RequestTaskComplianceResponseBuilderTest
    {
        private static readonly List<string> kReasons = ["Forbidden service", "zone violation"];
        private static readonly List<string> kNoReasons = [];

        private static readonly Dictionary<long, RequestTaskComplianceResult> kResults = new()
        {
            [30] = new(30, true, kNoReasons),
            [10] = new(10, false, kReasons),
            [20] = new(20, false, ["zone violation", "zone violation"])
        };

        [Test]
        public void Build_OrdersByTaskIdAndKeepsDistinctReasons()
        {
            List<RequestTaskComplianceResponse> responses = RequestTaskComplianceResponseBuilder.Build(kResults, null);

            Assert.Multiple(() =>
            {
                Assert.That(responses.Select(response => response.TaskId), Is.EqualTo(new List<long> { 10, 20, 30 }));
                Assert.That(responses[0].Reasons, Is.EqualTo(kReasons));
                Assert.That(responses[1].Reasons, Is.EqualTo(new List<string> { "zone violation" }));
                Assert.That(responses[2].IsCompliant, Is.True);
                Assert.That(responses.Any(response => response.ReasonsTruncated), Is.False);
            });
        }

        [Test]
        public void Build_CapsTheReasonsAndSignalsIt()
        {
            List<string> manyReasons = [.. Enumerable.Range(0, RequestTaskComplianceResponse.kMaxReasons + 5).Select(index => $"reason {index}")];
            Dictionary<long, RequestTaskComplianceResult> results = new() { [1] = new(1, false, manyReasons) };

            RequestTaskComplianceResponse response = RequestTaskComplianceResponseBuilder.Build(results, null).Single();

            Assert.Multiple(() =>
            {
                Assert.That(response.Reasons, Has.Count.EqualTo(RequestTaskComplianceResponse.kMaxReasons));
                Assert.That(response.ReasonsTruncated, Is.True);
            });
        }

        [Test]
        public void Build_FiltersByEveryResponseField()
        {
            List<long> byTaskId = TaskIds(new RequestTaskComplianceFilter { TaskId = 20 });
            List<long> byCompliance = TaskIds(new RequestTaskComplianceFilter { IsCompliant = false });
            List<long> byReason = TaskIds(new RequestTaskComplianceFilter { Reason = "forbidden SERVICE" });
            List<long> byTruncation = TaskIds(new RequestTaskComplianceFilter { ReasonsTruncated = true });
            List<long> combined = TaskIds(new RequestTaskComplianceFilter { IsCompliant = false, Reason = "zone violation", TaskId = 20 });
            List<long> unrestricted = TaskIds(new RequestTaskComplianceFilter());

            Assert.Multiple(() =>
            {
                Assert.That(byTaskId, Is.EqualTo(new List<long> { 20 }));
                Assert.That(byCompliance, Is.EqualTo(new List<long> { 10, 20 }));
                Assert.That(byReason, Is.EqualTo(new List<long> { 10 }));
                Assert.That(byTruncation, Is.Empty);
                Assert.That(combined, Is.EqualTo(new List<long> { 20 }));
                Assert.That(unrestricted, Is.EqualTo(new List<long> { 10, 20, 30 }));
            });
        }

        [Test]
        public void Build_PagesWithListPage()
        {
            List<RequestTaskComplianceResponse> responses = RequestTaskComplianceResponseBuilder.Build(kResults, null);

            ListPage<RequestTaskComplianceResponse> firstPage = ListPage<RequestTaskComplianceResponse>.FromOrderedItems(responses, 2, null);
            ListPage<RequestTaskComplianceResponse> lastPage = ListPage<RequestTaskComplianceResponse>.FromOrderedItems(responses, 2, 2);

            Assert.Multiple(() =>
            {
                Assert.That(firstPage.Items.Select(item => item.TaskId), Is.EqualTo(new List<long> { 10, 20 }));
                Assert.That(firstPage.HasMore, Is.True);
                Assert.That(lastPage.Items.Select(item => item.TaskId), Is.EqualTo(new List<long> { 30 }));
                Assert.That(lastPage.HasMore, Is.False);
            });
        }

        private static List<long> TaskIds(RequestTaskComplianceFilter filter)
        {
            return [.. RequestTaskComplianceResponseBuilder.Build(kResults, filter).Select(response => response.TaskId)];
        }
    }
}

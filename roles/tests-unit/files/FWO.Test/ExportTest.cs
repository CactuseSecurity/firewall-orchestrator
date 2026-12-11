using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Report;
using FWO.Logging;
using FWO.Report;
using FWO.Report.Filter;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Reporting;
using AngleSharp;
using AngleSharp.Dom;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using NUnit.Framework.Legacy;
using System.Reflection;
using System.Text.RegularExpressions;



namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal partial class ExportTest
    {
        [GeneratedRegex("TestRule1")]
        private static partial Regex TestRule1Pattern();

        [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}")]
        private static partial Regex GuidRegexPattern();

        [GeneratedRegex(@"((?:(\d{4}-\d{2}-\d{2})T(\d{2}:\d{2}:\d{2}(?:\.\d+)?))(Z|[\+-]\d{2}:\d{2})?)")]
        private static partial Regex RFC3339DateTimePattern();

        private static readonly string StaticUid = Guid.CreateVersion7().ToString();

        static readonly NetworkObject TestIp1 = new() { Id = 1, Name = "TestIp1", IP = "1.2.3.4/32", IpEnd = "1.2.3.4/32", Type = new NetworkObjectType() { Name = ObjectType.Network }, Uid = StaticUid, Comment = $"Comment-{StaticUid}", MemberNames = $"Member-{StaticUid}" };
        static readonly NetworkObject TestIp2 = new() { Id = 2, Name = "TestIp2", IP = "127.0.0.1/32", IpEnd = "127.0.0.1/32", Type = new NetworkObjectType() { Name = ObjectType.Network }, Uid = StaticUid, Comment = $"Comment-{StaticUid}", MemberNames = $"Member-{StaticUid}" };
        static readonly NetworkObject TestIpRange = new() { Id = 3, Name = "TestIpRange", IP = "1.2.3.4/32", IpEnd = "1.2.3.5/32", Type = new NetworkObjectType() { Name = ObjectType.IPRange }, Uid = StaticUid, Comment = $"Comment-{StaticUid}", MemberNames = $"Member-{StaticUid}" };
        static readonly NetworkObject TestIpNew = new() { Id = 4, Name = "TestIpNew", IP = "10.0.6.0/32", IpEnd = "10.0.6.255/32", Type = new NetworkObjectType() { Name = ObjectType.Network }, Uid = StaticUid, Comment = $"Comment-{StaticUid}", MemberNames = $"Member-{StaticUid}" };
        static readonly NetworkObject TestIp1Changed = new() { Id = 5, Name = "TestIp1Changed", IP = "2.3.4.5/32", IpEnd = "2.3.4.5/32", Type = new NetworkObjectType() { Name = ObjectType.Host }, Uid = StaticUid, Comment = $"Comment-{StaticUid}", MemberNames = $"Member-{StaticUid}" };

        static readonly NetworkService TestService1 = new() { Id = 1, DestinationPort = 443, DestinationPortEnd = 443, Name = "TestService1", Protocol = new NetworkProtocol { Id = 6, Name = "TCP" }, Uid = StaticUid, Comment = $"Comment-{StaticUid}", MemberNames = $"Member-{StaticUid}" };
        static readonly NetworkService TestService2 = new() { Id = 2, DestinationPort = 6666, DestinationPortEnd = 7777, Name = "TestService2", Protocol = new NetworkProtocol { Id = 17, Name = "UDP" }, Uid = StaticUid, Comment = $"Comment-{StaticUid}", MemberNames = $"Member-{StaticUid}" };

        static readonly NetworkUser TestUser1 = new() { Id = 1, Name = "TestUser1" };
        static readonly NetworkUser TestUser2 = new() { Id = 2, Name = "TestUser2", Type = new NetworkUserType() { Name = ObjectType.Group } };

        static Rule Rule1 = new();
        static Rule Rule1Changed = new();
        static Rule Rule2 = new();
        static Rule Rule2Changed = new();
        static Rule NatRule = new();

        private const string ToCAnkerIdGroupName = "ToCAnkerId";
        private readonly string ToCRegexPattern = $"<a href=\"#(?'{ToCAnkerIdGroupName}'.*?)\">(.*?)<\\/a>";

        private const string StaticAnkerId = "1234-1234-1234-1234";

        readonly SimulatedUserConfig userConfig = new();
        readonly DynGraphqlQuery query = new("TestFilter")
        {
            ReportTimeString = "2023-04-20T17:50:04",
        };
        readonly TimeFilter timeFilter = new()
        {
            TimeRangeType = TimeRangeType.Fixeddates,
            StartTime = DateTime.Parse("2023-04-19T17:00:04"),
            EndTime = DateTime.Parse("2023-04-20T17:00:04")
        };

        [SetUp]
        public void Initialize()
        {
            MockReportRules.RulebaseId = 0;
            MockReportRules.RuleId = 0;
        }

        #region HTML Tests
        [Test]
        public void RulesGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting rules report html generation");

            var reportRules = ConstructReportRules(query, userConfig, ReportType.Rules, ConstructRuleReportRules(false));

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Rules Report</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Rules Report</h2><p>Time of configuration: 2026-05-20T09:38:32Z (UTC)</p><p>Generated on: 2026-05-20T09:38:32Z (UTC)</p><p>Devices: TestMgt [Mock Device 1]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Mock Device 1</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Network Objects</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Network Services</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Users</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Mock Device 1</h4><table><tr><th>No.</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>Uid</th><th>Comment</th><th>LastModified</th></tr><tr><td>1</td><td class=\"bg-gray\" colspan=\"12\"><b>Mock Rulebase 1</b></td></tr><tr><td>1.1</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><span style=\"\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)</span><br><span style=\"\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</span></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><span style=\"\"><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x1\" target=\"_top\" style=\"\">TestService1</a> (443/TCP)</td><td>accept</td><td>none</td><td><b>Y</b></td><td>uid1</td><td>comment1</td><td>2023-04-05</td></tr><tr><td>1.2</td><td>TestRule2</td><td></td><td>not<br><span style=\"\"><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)</span><br><span style=\"\"><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</span></td><td></td><td>not<br><span style=\"\"><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x2\" target=\"_top\" style=\"\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td>not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x2\" target=\"_top\" style=\"\">TestService2</a> (6666-7777/UDP)</td><td>deny</td><td>none</td><td><b>Y</b></td><td>uid2:123</td><td>comment2</td><td>2023-04-05</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Network Objects</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>IP Address</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr style=\"\"><td>1</td><td><a name=\"nwobj1x1\">TestIp1</a></td><td>Network</td><td>1.2.3.4/32</td><td>Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td></tr><tr style=\"\"><td>2</td><td><a name=\"nwobj1x2\">TestIp2</a></td><td>Network</td><td>127.0.0.1/32</td><td>Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td></tr><tr style=\"\"><td>3</td><td><a name=\"nwobj1x3\">TestIpRange</a></td><td>IP Range</td><td>1.2.3.4-1.2.3.5</td><td>Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Network Services</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Protocol</th><th>Port</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"svc1x1\">TestService1</a></td><td></td><td>TCP</td><td>443</td><td>Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td></tr><tr><td>2</td><td><a name=\"svc1x2\">TestService2</a></td><td></td><td>UDP</td><td>6666-7777</td><td>Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>019e44c0-4816-7c9a-9b94-5417d3cbb15f</td><td>Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Users</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"user1x1\">TestUser1</a></td><td></td><td></td><td></td><td></td></tr><tr><td>2</td><td><a name=\"user1x2\">TestUser2</a></td><td>Group</td><td></td><td></td><td></td></tr></table><hr></body></html>";
            expectedHtmlResult = GuidRegexPattern().Replace(expectedHtmlResult, StaticUid);

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportRules.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void ResolvedRulesGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting rules report resolved html generation");
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.ResolvedRules, ConstructRuleReportRules(true));

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Rules Report (resolved)</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Rules Report (resolved)</h2><p>Time of configuration: 2023-04-20T15:50:04Z (UTC)</p><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Devices: TestMgt [Mock Device 1]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#" + StaticAnkerId + "\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Mock Device 1</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"" + StaticAnkerId + "\">TestMgt</h3><hr><h4 id=\"" + StaticAnkerId + "\">Mock Device 1</h4><table><tr><th>No.</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>Uid</th><th>Comment</th><th>LastModified</th></tr><tr><td>1</td><td class=\"bg-gray\" colspan=\"12\"><b>Mock Rulebase 1</b></td></tr><tr><td>1.1</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><span style=\"\">TestIp1 (1.2.3.4/32)</span><br><span style=\"\">TestIp2 (127.0.0.1/32)</span></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><span style=\"\">TestIpRange (1.2.3.4-1.2.3.5)</span></td><td>TestService1 (443/TCP)</td><td>accept</td><td>none</td><td><b>Y</b></td><td>uid1</td><td>comment1</td><td>2023-04-05</td></tr><tr><td>1.2</td><td>TestRule2</td><td></td><td>not<br><span style=\"\">TestUser1@TestIp1 (1.2.3.4/32)</span><br><span style=\"\">TestUser1@TestIp2 (127.0.0.1/32)</span></td><td></td><td>not<br><span style=\"\">TestUser2@TestIpRange (1.2.3.4-1.2.3.5)</span></td><td>not<br>TestService2 (6666-7777/UDP)</td><td>deny</td><td>none</td><td><b>Y</b></td><td>uid2:123</td><td>comment2</td><td>2023-04-05</td></tr></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportRules.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void ResolvedRulesTechGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting rules report resolved html generation");

            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.ResolvedRulesTech, ConstructRuleReportRules(true));

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Rules Report (technical)</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Rules Report (technical)</h2><p>Time of configuration: 2023-04-20T15:50:04Z (UTC)</p><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Devices: TestMgt [Mock Device 1]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#" + StaticAnkerId + "\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Mock Device 1</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"" + StaticAnkerId + "\">TestMgt</h3><hr><h4 id=\"" + StaticAnkerId + "\">Mock Device 1</h4><table><tr><th>No.</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>Uid</th><th>Comment</th><th>LastModified</th></tr><tr><td>1</td><td class=\"bg-gray\" colspan=\"12\"><b>Mock Rulebase 1</b></td></tr><tr><td>1.1</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><span style=\"\">1.2.3.4/32</span><br><span style=\"\">127.0.0.1/32</span></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><span style=\"\">1.2.3.4-1.2.3.5</span></td><td>443/TCP</td><td>accept</td><td>none</td><td><b>Y</b></td><td>uid1</td><td>comment1</td><td>2023-04-05</td></tr><tr><td>1.2</td><td>TestRule2</td><td></td><td>not<br><span style=\"\">TestUser1@1.2.3.4/32</span><br><span style=\"\">TestUser1@127.0.0.1/32</span></td><td></td><td>not<br><span style=\"\">TestUser2@1.2.3.4-1.2.3.5</span></td><td>not<br>6666-7777/UDP</td><td>deny</td><td>none</td><td><b>Y</b></td><td>uid2:123</td><td>comment2</td><td>2023-04-05</td></tr></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportRules.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void UnusedRulesGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting unused rules report html generation");
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.UnusedRules, ConstructRuleReportRules(false));

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Unused Rules Report</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Unused Rules Report</h2><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Devices: TestMgt [Mock Device 1]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Mock Device 1</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Network Objects</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Network Services</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Users</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Mock Device 1</h4><table><tr><th>No.</th><th>Last Hit</th><th>LastModified</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td class=\"bg-gray\" colspan=\"13\"><b>Mock Rulebase 1</b></td></tr><tr><td>1.1</td><td>2022-04-19</td><td>2023-04-05</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><span style=\"\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)</span><br><span style=\"\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</span></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><span style=\"\"><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x1\" target=\"_top\" style=\"\">TestService1</a> (443/TCP)</td><td>accept</td><td>none</td><td><b>Y</b></td><td>uid1</td><td>comment1</td></tr><tr><td>1.2</td><td></td><td>2023-04-05</td><td>TestRule2</td><td></td><td>not<br><span style=\"\"><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)</span><br><span style=\"\"><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</span></td><td></td><td>not<br><span style=\"\"><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x2\" target=\"_top\" style=\"\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td>not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x2\" target=\"_top\" style=\"\">TestService2</a> (6666-7777/UDP)</td><td>deny</td><td>none</td><td><b>Y</b></td><td>uid2:123</td><td>comment2</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Network Objects</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>IP Address</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr style=\"\"><td>1</td><td><a name=\"nwobj1x1\">TestIp1</a></td><td>Network</td><td>1.2.3.4/32</td><td>Member-019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>Comment-019df806-887d-72c1-bc1b-1315b3d3ec53</td></tr><tr style=\"\"><td>2</td><td><a name=\"nwobj1x2\">TestIp2</a></td><td>Network</td><td>127.0.0.1/32</td><td>Member-019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>Comment-019df806-887d-72c1-bc1b-1315b3d3ec53</td></tr><tr style=\"\"><td>3</td><td><a name=\"nwobj1x3\">TestIpRange</a></td><td>IP Range</td><td>1.2.3.4-1.2.3.5</td><td>Member-019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>Comment-019df806-887d-72c1-bc1b-1315b3d3ec53</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Network Services</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Protocol</th><th>Port</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"svc1x1\">TestService1</a></td><td></td><td>TCP</td><td>443</td><td>Member-019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>Comment-019df806-887d-72c1-bc1b-1315b3d3ec53</td></tr><tr><td>2</td><td><a name=\"svc1x2\">TestService2</a></td><td></td><td>UDP</td><td>6666-7777</td><td>Member-019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>019df806-887d-72c1-bc1b-1315b3d3ec53</td><td>Comment-019df806-887d-72c1-bc1b-1315b3d3ec53</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Users</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"user1x1\">TestUser1</a></td><td></td><td></td><td></td><td></td></tr><tr><td>2</td><td><a name=\"user1x2\">TestUser2</a></td><td>Group</td><td></td><td></td><td></td></tr></table><hr></body></html>";
            expectedHtmlResult = GuidRegexPattern().Replace(expectedHtmlResult, StaticUid);

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportRules.ExportToHtml());

            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void RecertReportGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting recert report html generation");
            DateTime referenceDate = DateTime.Today;
            ReportRules reportRecerts = ConstructReportRules(query, userConfig, ReportType.Recertification, ConstructRecertReportRules(false, referenceDate));

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Recertification Report</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Recertification Report</h2><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Managements: TestMgt</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Mock Rulebase 1</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Network Objects</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Network Services</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Users</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Mock Rulebase 1</h4><table><tr><th>Next Recertification Date</th><th>Owner</th><th>IP address match</th><th>Last Hit</th><th>LastModified</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>Uid</th><th>Comment</th></tr><tr><td><p>1.&nbsp;__RECERT_DATE_PLUS_5__</p><p style=\"color: red;\">2.&nbsp;__RECERT_DATE_MINUS_5__</p></td><td><p>1.&nbsp;TestOwner1</p><p>2.&nbsp;TestOwner2</p></td><td><p>1.&nbsp;TestIp1</p><p>2.&nbsp;TestIp2</p></td><td>2022-04-19</td><td>2023-04-05</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><span style=\"\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)</span><br><span style=\"\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</span></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><span style=\"\"><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x1\" target=\"_top\" style=\"\">TestService1</a> (443/TCP)</td><td>accept</td><td>none</td><td><b>Y</b></td><td>uid1</td><td>comment1</td></tr><tr><td><p style=\"color: red;\">__RECERT_DATE_TODAY__</p></td><td><p>TestOwner1</p></td><td><p>TestIpRange</p></td><td></td><td>2023-04-05</td><td>TestRule2</td><td></td><td>not<br><span style=\"\"><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)</span><br><span style=\"\"><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</span></td><td></td><td>not<br><span style=\"\"><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x2\" target=\"_top\" style=\"\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td>not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x2\" target=\"_top\" style=\"\">TestService2</a> (6666-7777/UDP)</td><td>deny</td><td>none</td><td><b>Y</b></td><td>uid2:123</td><td>comment2</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Network Objects</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>IP Address</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr style=\"\"><td>1</td><td><a name=\"nwobj1x1\">TestIp1</a></td><td>Network</td><td>1.2.3.4/32</td><td>Member-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>Comment-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td></tr><tr style=\"\"><td>2</td><td><a name=\"nwobj1x2\">TestIp2</a></td><td>Network</td><td>127.0.0.1/32</td><td>Member-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>Comment-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td></tr><tr style=\"\"><td>3</td><td><a name=\"nwobj1x3\">TestIpRange</a></td><td>IP Range</td><td>1.2.3.4-1.2.3.5</td><td>Member-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>Comment-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Network Services</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Protocol</th><th>Port</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"svc1x1\">TestService1</a></td><td></td><td>TCP</td><td>443</td><td>Member-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>Comment-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td></tr><tr><td>2</td><td><a name=\"svc1x2\">TestService2</a></td><td></td><td>UDP</td><td>6666-7777</td><td>Member-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>019e2ac6-ff8d-7364-ae0a-e75317498dd3</td><td>Comment-019e2ac6-ff8d-7364-ae0a-e75317498dd3</td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Users</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"user1x1\">TestUser1</a></td><td></td><td></td><td></td><td></td></tr><tr><td>2</td><td><a name=\"user1x2\">TestUser2</a></td><td>Group</td><td></td><td></td><td></td></tr></table><hr></body></html>";

            expectedHtmlResult = expectedHtmlResult
                .Replace("__RECERT_DATE_PLUS_5__", $"{referenceDate.AddDays(5):yyyy-MM-dd}")
                .Replace("__RECERT_DATE_MINUS_5__", $"{referenceDate.AddDays(-5):yyyy-MM-dd}")
                .Replace("__RECERT_DATE_TODAY__", $"{referenceDate:yyyy-MM-dd}");

            expectedHtmlResult = GuidRegexPattern().Replace(expectedHtmlResult, StaticUid);

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportRecerts.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void RecertReportGenerateHtml_WithEmptyOwnerContext_RendersRule()
        {
            Log.WriteInfo("Test Log", "starting recert report html generation with empty owner context");
            DateTime referenceDate = DateTime.Today;
            ReportRules reportRecerts = ConstructReportRules(query, userConfig, ReportType.Recertification, ConstructRecertReportRules(false, referenceDate));

            reportRecerts.ReportData.ManagementData.First().Rulebases.First().Rules[0].Metadata.RuleRecertification = [];

            string reportHtml = RemoveLinebreaks(reportRecerts.ExportToHtml());

            string utcNow = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, utcNow);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            Assert.Multiple(() =>
            {
                StringAssert.Contains("<title>Recertification Report</title>", reportHtml);
                StringAssert.Contains("<td>TestRule1</td>", reportHtml);
                StringAssert.Contains("<td>TestRule2</td>", reportHtml);

                // First rule keeps rendering even when its recert owner context is empty.
                StringAssert.Contains("<tr><td></td><td></td><td></td><td>2022-04-19</td><td>2023-04-05</td><td>TestRule1</td>", reportHtml);

                // The removed owner context must no longer render the old multi-owner cell for rule 1.
                StringAssert.DoesNotContain("<td><p>1.&nbsp;TestOwner1</p><p>2.&nbsp;TestOwner2</p></td>", reportHtml);
            });
        }

        [Test]
        public void NatRulesGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting nat rules report html generation");
            MockReportNatRules reportNatRules = new(query, userConfig, ReportType.NatRules, new MockRuleTreeBuilder())
            {
                ReportData = ConstructNatRuleReport()
            };
            reportNatRules.TryBuildMockRuleTree();

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>NAT Rules Report</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>NAT Rules Report</h2><p>Time of configuration: 2023-04-20T15:50:04Z (UTC)</p><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Devices: TestMgt [TestDev]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#" + StaticAnkerId + "\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">TestDev</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Objects</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Services</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Users</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"" + StaticAnkerId + "\">TestMgt</h3><hr><h4 id=\"" + StaticAnkerId + "\">TestDev</h4><table><tr><th>No.</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Translated Source</th><th>Translated Destination</th><th>Translated Services</th><th>Enabled</th><th>Uid</th><th>Comment</th></tr><tr><td class=\"bg-gray\" colspan=\"13\">TestNatRulebase</td></tr><tr><td>1.1</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><span style=\"\"><span class=\"" + Icons.Network + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)</span><br><span style=\"\"><span class=\"" + Icons.Network + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</span></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><span style=\"\"><span class=\"" + Icons.Range + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td><span class=\"" + Icons.Service + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x1\" target=\"_top\" style=\"\">TestService1</a> (443/TCP)</td><td><span style=\"\"><span class=\"" + Icons.UserGroup + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user1x2\" target=\"_top\" style=\"\">TestUser2</a>@<span class=\"" + Icons.NwObject + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x5\" target=\"_top\" style=\"\">TestIp1Changed</a> (2.3.4.5)</span></td><td>not<br><span style=\"\"><span class=\"" + Icons.NwObject + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x5\" target=\"_top\" style=\"\">TestIp1Changed</a> (2.3.4.5)</span><br><span style=\"\"><span class=\"" + Icons.Network + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x4\" target=\"_top\" style=\"\">TestIpNew</a> (10.0.6.0/24)</span></td><td><span class=\"" + Icons.Service + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x1\" target=\"_top\" style=\"\">TestService1</a> (443/TCP)<br><span class=\"" + Icons.Service + "\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x2\" target=\"_top\" style=\"\">TestService2</a> (6666-7777/UDP)</td><td><b>Y</b></td><td>uid1</td><td>comment1</td></tr></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Objects</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>IP Address</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr style=\"\"><td>1</td><td><a name=\"nwobj1x1\">TestIp1</a></td><td>Network</td><td>1.2.3.4/32</td><td>Member-" + StaticUid + "</td><td>" + StaticUid + "</td><td>Comment-" + StaticUid + "</td></tr><tr style=\"\"><td>2</td><td><a name=\"nwobj1x2\">TestIp2</a></td><td>Network</td><td>127.0.0.1/32</td><td>Member-" + StaticUid + "</td><td>" + StaticUid + "</td><td>Comment-" + StaticUid + "</td></tr><tr style=\"\"><td>3</td><td><a name=\"nwobj1x3\">TestIpRange</a></td><td>IP Range</td><td>1.2.3.4-1.2.3.5</td><td>Member-" + StaticUid + "</td><td>" + StaticUid + "</td><td>Comment-" + StaticUid + "</td></tr><tr style=\"\"><td>4</td><td><a name=\"nwobj1x4\">TestIpNew</a></td><td>Network</td><td>10.0.6.0/24</td><td>Member-" + StaticUid + "</td><td>" + StaticUid + "</td><td>Comment-" + StaticUid + "</td></tr><tr style=\"\"><td>5</td><td><a name=\"nwobj1x5\">TestIp1Changed</a></td><td>Host</td><td>2.3.4.5</td><td>Member-" + StaticUid + "</td><td>" + StaticUid + "</td><td>Comment-" + StaticUid + "</td></tr></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Services</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Protocol</th><th>Port</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"svc1x1\">TestService1</a></td><td></td><td>TCP</td><td>443</td><td>Member-" + StaticUid + "</td><td>" + StaticUid + "</td><td>Comment-" + StaticUid + "</td></tr><tr><td>2</td><td><a name=\"svc1x2\">TestService2</a></td><td></td><td>UDP</td><td>6666-7777</td><td>Member-" + StaticUid + "</td><td>" + StaticUid + "</td><td>Comment-" + StaticUid + "</td></tr></table><hr><h4 id=\"" + StaticAnkerId + "\">Users</h4><table><tr><th>No.</th><th>Name</th><th>Type</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>1</td><td><a name=\"user1x2\">TestUser2</a></td><td>Group</td><td></td><td></td><td></td></tr></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportNatRules.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void ChangesGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting changes report html generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.Changes, timeFilter, false)
            {
                ReportData = ConstructChangeReport(false)
            };

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Changes Report</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Changes Report</h2><p>Change Time: from: 2026-05-20T09:56:45Z, until: 2026-05-20T09:56:45Z (UTC)</p><p>Generated on: 2026-05-20T09:56:45Z (UTC)</p><p>Devices: TestMgt [TestDev]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Rules</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Rules</h4><table><tr><th>Change Time</th><th>Change Type</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>enforcing_devices</th><th>Uid</th><th>Comment</th></tr><tr><td>05.04.2023 12:00:00</td><td>Rule added</td><td><p style=\"color: green; text-decoration: bold;\">TestRule1</p></td><td><p style=\"color: green; text-decoration: bold;\">srczn1<br>srczn2<br>srczn3</p></td><td><p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIp1</a> (1.2.3.4/32)<br><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIp2</a> (127.0.0.1/32)</p></td><td><p style=\"color: green; text-decoration: bold;\">dstzn1<br>dstzn2<br>dstzn3</p></td><td><p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIpRange</a> (1.2.3.4-1.2.3.5)</p></td><td><p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x1\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestService1</a> (443/TCP)</p></td><td><p style=\"color: green; text-decoration: bold;\">accept</p></td><td><p style=\"color: green; text-decoration: bold;\">none</p></td><td><p style=\"color: green; text-decoration: bold;\"><b>Y</b></p></td><td></td><td><p style=\"color: green; text-decoration: bold;\">uid1</p></td><td><p style=\"color: green; text-decoration: bold;\">comment1</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><p><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)<br></p>deleted: <p style=\"color: red; text-decoration: line-through red;\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIp1</a> (1.2.3.4/32)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-pc-display-horizontal\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x5\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIp1Changed</a> (2.3.4.5)</p></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><p><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x4\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIpNew</a> (10.0.6.0/24)</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestService1</a> (443/TCP)<br></p>added: <p style=\"color: green; text-decoration: bold;\">not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x1\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestService1</a> (443/TCP)</p></td><td>accept</td><td>none</td><td><b>Y</b></td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">uid1<br></p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">comment1<br></p>added: <p style=\"color: green; text-decoration: bold;\">new comment</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule2</td><td></td><td>not<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIpRange</a> (1.2.3.4-1.2.3.5)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x2\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIpRange</a> (1.2.3.4-1.2.3.5)</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestService2</a> (6666-7777/UDP)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x2\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestService2</a> (6666-7777/UDP)</p></td><td>deny</td><td>none</td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"><b>Y</b><br></p>added: <p style=\"color: green; text-decoration: bold;\"><b>N</b></p></td><td></td><td>uid2:123</td><td>comment2</td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule deleted</td><td><p style=\"color: red; text-decoration: line-through red;\">TestRule2</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIp1</a> (1.2.3.4/32)<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIp2</a> (127.0.0.1/32)</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIpRange</a> (1.2.3.4-1.2.3.5)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestService2</a> (6666-7777/UDP)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">deny</p></td><td><p style=\"color: red; text-decoration: line-through red;\">none</p></td><td><p style=\"color: red; text-decoration: line-through red;\"><b>Y</b></p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">uid2:123</p></td><td><p style=\"color: red; text-decoration: line-through red;\">comment2</p></td></tr></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportChanges.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void ChangesGenerateHtmlIncludeObjects()
        {
            Log.WriteInfo("Test Log", "starting changes report html generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.Changes, timeFilter, true)
            {
                ReportData = ConstructChangeReport(false)
            };

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Changes Report</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Changes Report</h2><p>Change Time: from: 2026-05-20T09:53:14Z, until: 2026-05-20T09:53:14Z (UTC)</p><p>Generated on: 2026-05-20T09:53:14Z (UTC)</p><p>Devices: TestMgt [TestDev]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Rules</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Network objects</a></li><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Service objects</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Rules</h4><table><tr><th>Change Time</th><th>Change Type</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>enforcing_devices</th><th>Uid</th><th>Comment</th></tr><tr><td>05.04.2023 12:00:00</td><td>Rule added</td><td><p style=\"color: green; text-decoration: bold;\">TestRule1</p></td><td><p style=\"color: green; text-decoration: bold;\">srczn1<br>srczn2<br>srczn3</p></td><td><p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIp1</a> (1.2.3.4/32)<br><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIp2</a> (127.0.0.1/32)</p></td><td><p style=\"color: green; text-decoration: bold;\">dstzn1<br>dstzn2<br>dstzn3</p></td><td><p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIpRange</a> (1.2.3.4-1.2.3.5)</p></td><td><p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x1\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestService1</a> (443/TCP)</p></td><td><p style=\"color: green; text-decoration: bold;\">accept</p></td><td><p style=\"color: green; text-decoration: bold;\">none</p></td><td><p style=\"color: green; text-decoration: bold;\"><b>Y</b></p></td><td></td><td><p style=\"color: green; text-decoration: bold;\">uid1</p></td><td><p style=\"color: green; text-decoration: bold;\">comment1</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><p><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)<br></p>deleted: <p style=\"color: red; text-decoration: line-through red;\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIp1</a> (1.2.3.4/32)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-pc-display-horizontal\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x5\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIp1Changed</a> (2.3.4.5)</p></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><p><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"\">TestIpRange</a> (1.2.3.4-1.2.3.5)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x4\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIpNew</a> (10.0.6.0/24)</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestService1</a> (443/TCP)<br></p>added: <p style=\"color: green; text-decoration: bold;\">not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x1\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestService1</a> (443/TCP)</p></td><td>accept</td><td>none</td><td><b>Y</b></td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">uid1<br></p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">comment1<br></p>added: <p style=\"color: green; text-decoration: bold;\">new comment</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule2</td><td></td><td>not<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"\">TestIp1</a> (1.2.3.4/32)<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"\">TestIp2</a> (127.0.0.1/32)</td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIpRange</a> (1.2.3.4-1.2.3.5)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x2\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestIpRange</a> (1.2.3.4-1.2.3.5)</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestService2</a> (6666-7777/UDP)<br></p>added: <p style=\"color: green; text-decoration: bold;\"><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x2\" target=\"_top\" style=\"color: green; text-decoration: bold;\">TestService2</a> (6666-7777/UDP)</p></td><td>deny</td><td>none</td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"><b>Y</b><br></p>added: <p style=\"color: green; text-decoration: bold;\"><b>N</b></p></td><td></td><td>uid2:123</td><td>comment2</td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule deleted</td><td><p style=\"color: red; text-decoration: line-through red;\">TestRule2</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIp1</a> (1.2.3.4/32)<br><span class=\"bi bi-person-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x1\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser1</a>@<span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIp2</a> (127.0.0.1/32)</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-people-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#user0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestUser2</a>@<span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj0x3\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestIpRange</a> (1.2.3.4-1.2.3.5)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc0x2\" target=\"_top\" style=\"color: red; text-decoration: line-through red;\">TestService2</a> (6666-7777/UDP)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">deny</p></td><td><p style=\"color: red; text-decoration: line-through red;\">none</p></td><td><p style=\"color: red; text-decoration: line-through red;\"><b>Y</b></p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">uid2:123</p></td><td><p style=\"color: red; text-decoration: line-through red;\">comment2</p></td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Network objects</h4><table><tr><th>Change Time</th><th>Change Type</th><th>Name</th><th>Type</th><th>IP Address</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>05.04.2023 12:00:00</td><td>network_object_added</td><td><p style=\"color: green; text-decoration: bold;\">TestIp1</p></td><td><p style=\"color: green; text-decoration: bold;\">network</p></td><td><p style=\"color: green; text-decoration: bold;\"> (1.2.3.4)</p></td><td><p style=\"color: green; text-decoration: bold;\">Member-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: green; text-decoration: bold;\">019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: green; text-decoration: bold;\">Comment-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>network_object_modified</td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">TestIp1<br></p>added: <p style=\"color: green; text-decoration: bold;\">TestIp1Changed</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">network<br></p>added: <p style=\"color: green; text-decoration: bold;\">host</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"> (1.2.3.4)<br></p>added: <p style=\"color: green; text-decoration: bold;\"> (2.3.4.5)</p></td><td>Member-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</td><td>019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</td><td>Comment-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</td></tr><tr><td>05.04.2023 12:00:00</td><td>network_object_deleted</td><td><p style=\"color: red; text-decoration: line-through red;\">TestIp2</p></td><td><p style=\"color: red; text-decoration: line-through red;\">network</p></td><td><p style=\"color: red; text-decoration: line-through red;\"> (127.0.0.1)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">Member-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: red; text-decoration: line-through red;\">019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: red; text-decoration: line-through red;\">Comment-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td></tr></table><hr><h4 id=\"1234-1234-1234-1234\">Service objects</h4><table><tr><th>Change Time</th><th>Change Type</th><th>Name</th><th>Type</th><th>Protocol</th><th>Port</th><th>Members</th><th>Uid</th><th>Comment</th></tr><tr><td>05.04.2023 12:00:00</td><td>service_added</td><td><p style=\"color: green; text-decoration: bold;\">TestService1</p></td><td></td><td><p style=\"color: green; text-decoration: bold;\">TCP</p></td><td><p style=\"color: green; text-decoration: bold;\"> (443)</p></td><td><p style=\"color: green; text-decoration: bold;\">Member-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: green; text-decoration: bold;\">019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: green; text-decoration: bold;\">Comment-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>service_modified</td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">TestService1<br></p>added: <p style=\"color: green; text-decoration: bold;\">TestService2</p></td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">TCP<br></p>added: <p style=\"color: green; text-decoration: bold;\">UDP</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"> (443)<br></p>added: <p style=\"color: green; text-decoration: bold;\"> (6666-7777)</p></td><td>Member-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</td><td>019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</td><td>Comment-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</td></tr><tr><td>05.04.2023 12:00:00</td><td>service_deleted</td><td><p style=\"color: red; text-decoration: line-through red;\">TestService1</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">TCP</p></td><td><p style=\"color: red; text-decoration: line-through red;\"> (443)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">Member-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: red; text-decoration: line-through red;\">019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td><td><p style=\"color: red; text-decoration: line-through red;\">Comment-019e44cd-bb95-77c7-ba8c-13d3e9d8aa63</p></td></tr></table><hr></body></html>";
            expectedHtmlResult = GuidRegexPattern().Replace(expectedHtmlResult, StaticUid);

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportChanges.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void ResolvedChangesGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting changes report resolved html generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChanges, timeFilter, false)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Changes Report (resolved)</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Changes Report (resolved)</h2><p>Change Time: from: 2026-05-20T09:47:59Z, until: 2026-05-20T09:47:59Z (UTC)</p><p>Generated on: 2026-05-20T09:47:59Z (UTC)</p><p>Devices: TestMgt [TestDev]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Rules</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Rules</h4><table><tr><th>Change Time</th><th>Change Type</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>enforcing_devices</th><th>Uid</th><th>Comment</th></tr><tr><td>05.04.2023 12:00:00</td><td>Rule added</td><td><p style=\"color: green; text-decoration: bold;\">TestRule1</p></td><td><p style=\"color: green; text-decoration: bold;\">srczn1<br>srczn2<br>srczn3</p></td><td><p style=\"color: green; text-decoration: bold;\">TestIp1 (1.2.3.4/32)<br>TestIp2 (127.0.0.1/32)</p></td><td><p style=\"color: green; text-decoration: bold;\">dstzn1<br>dstzn2<br>dstzn3</p></td><td><p style=\"color: green; text-decoration: bold;\">TestIpRange (1.2.3.4-1.2.3.5)</p></td><td><p style=\"color: green; text-decoration: bold;\">TestService1 (443/TCP)</p></td><td><p style=\"color: green; text-decoration: bold;\">accept</p></td><td><p style=\"color: green; text-decoration: bold;\">none</p></td><td><p style=\"color: green; text-decoration: bold;\"><b>Y</b></p></td><td></td><td><p style=\"color: green; text-decoration: bold;\">uid1</p></td><td><p style=\"color: green; text-decoration: bold;\">comment1</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><p>TestIp2 (127.0.0.1/32)<br></p>deleted: <p style=\"color: red; text-decoration: line-through red;\">TestIp1 (1.2.3.4/32)<br></p>added: <p style=\"color: green; text-decoration: bold;\">TestIp1Changed (2.3.4.5)</p></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><p>TestIpRange (1.2.3.4-1.2.3.5)<br></p>added: <p style=\"color: green; text-decoration: bold;\">TestIpNew (10.0.6.0/24)</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">TestService1 (443/TCP)<br></p>added: <p style=\"color: green; text-decoration: bold;\">not<br>TestService1 (443/TCP)</p></td><td>accept</td><td>none</td><td><b>Y</b></td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">uid1<br></p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">comment1<br></p>added: <p style=\"color: green; text-decoration: bold;\">new comment</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule2</td><td></td><td>not<br>TestUser1@TestIp1 (1.2.3.4/32)<br>TestUser1@TestIp2 (127.0.0.1/32)</td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br>TestUser2@TestIpRange (1.2.3.4-1.2.3.5)<br></p>added: <p style=\"color: green; text-decoration: bold;\">TestUser2@TestIpRange (1.2.3.4-1.2.3.5)</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br>TestService2 (6666-7777/UDP)<br></p>added: <p style=\"color: green; text-decoration: bold;\">TestService2 (6666-7777/UDP)</p></td><td>deny</td><td>none</td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"><b>Y</b><br></p>added: <p style=\"color: green; text-decoration: bold;\"><b>N</b></p></td><td></td><td>uid2:123</td><td>comment2</td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule deleted</td><td><p style=\"color: red; text-decoration: line-through red;\">TestRule2</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br>TestUser1@TestIp1 (1.2.3.4/32)<br>TestUser1@TestIp2 (127.0.0.1/32)</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br>TestUser2@TestIpRange (1.2.3.4-1.2.3.5)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br>TestService2 (6666-7777/UDP)</p></td><td><p style=\"color: red; text-decoration: line-through red;\">deny</p></td><td><p style=\"color: red; text-decoration: line-through red;\">none</p></td><td><p style=\"color: red; text-decoration: line-through red;\"><b>Y</b></p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">uid2:123</p></td><td><p style=\"color: red; text-decoration: line-through red;\">comment2</p></td></tr></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportChanges.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void ResolvedChangesTechGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting changes report tech html generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChangesTech, timeFilter, false)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Changes Report (technical)</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Changes Report (technical)</h2><p>Change Time: from: 2026-05-20T09:46:06Z, until: 2026-05-20T09:46:06Z (UTC)</p><p>Generated on: 2026-05-20T09:46:06Z (UTC)</p><p>Devices: TestMgt [TestDev]</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Rules</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Rules</h4><table><tr><th>Change Time</th><th>Change Type</th><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>enforcing_devices</th><th>Uid</th><th>Comment</th></tr><tr><td>05.04.2023 12:00:00</td><td>Rule added</td><td><p style=\"color: green; text-decoration: bold;\">TestRule1</p></td><td><p style=\"color: green; text-decoration: bold;\">srczn1<br>srczn2<br>srczn3</p></td><td><p style=\"color: green; text-decoration: bold;\">1.2.3.4/32<br>127.0.0.1/32</p></td><td><p style=\"color: green; text-decoration: bold;\">dstzn1<br>dstzn2<br>dstzn3</p></td><td><p style=\"color: green; text-decoration: bold;\">1.2.3.4-1.2.3.5</p></td><td><p style=\"color: green; text-decoration: bold;\">443/TCP</p></td><td><p style=\"color: green; text-decoration: bold;\">accept</p></td><td><p style=\"color: green; text-decoration: bold;\">none</p></td><td><p style=\"color: green; text-decoration: bold;\"><b>Y</b></p></td><td></td><td><p style=\"color: green; text-decoration: bold;\">uid1</p></td><td><p style=\"color: green; text-decoration: bold;\">comment1</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><p>127.0.0.1/32<br></p>deleted: <p style=\"color: red; text-decoration: line-through red;\">1.2.3.4/32<br></p>added: <p style=\"color: green; text-decoration: bold;\">2.3.4.5</p></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><p>1.2.3.4-1.2.3.5<br></p>added: <p style=\"color: green; text-decoration: bold;\">10.0.6.0/24</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">443/TCP<br></p>added: <p style=\"color: green; text-decoration: bold;\">not<br>443/TCP</p></td><td>accept</td><td>none</td><td><b>Y</b></td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">uid1<br></p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">comment1<br></p>added: <p style=\"color: green; text-decoration: bold;\">new comment</p></td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule modified</td><td>TestRule2</td><td></td><td>not<br>TestUser1@1.2.3.4/32<br>TestUser1@127.0.0.1/32</td><td></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br>TestUser2@1.2.3.4-1.2.3.5<br></p>added: <p style=\"color: green; text-decoration: bold;\">TestUser2@1.2.3.4-1.2.3.5</p></td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\">not<br>6666-7777/UDP<br></p>added: <p style=\"color: green; text-decoration: bold;\">6666-7777/UDP</p></td><td>deny</td><td>none</td><td>deleted: <p style=\"color: red; text-decoration: line-through red;\"><b>Y</b><br></p>added: <p style=\"color: green; text-decoration: bold;\"><b>N</b></p></td><td></td><td>uid2:123</td><td>comment2</td></tr><tr><td>05.04.2023 12:00:00</td><td>Rule deleted</td><td><p style=\"color: red; text-decoration: line-through red;\">TestRule2</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br>TestUser1@1.2.3.4/32<br>TestUser1@127.0.0.1/32</p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br>TestUser2@1.2.3.4-1.2.3.5</p></td><td><p style=\"color: red; text-decoration: line-through red;\">not<br>6666-7777/UDP</p></td><td><p style=\"color: red; text-decoration: line-through red;\">deny</p></td><td><p style=\"color: red; text-decoration: line-through red;\">none</p></td><td><p style=\"color: red; text-decoration: line-through red;\"><b>Y</b></p></td><td></td><td><p style=\"color: red; text-decoration: line-through red;\">uid2:123</p></td><td><p style=\"color: red; text-decoration: line-through red;\">comment2</p></td></tr></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportChanges.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public async Task AppRulesGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting AppRules report html generation");
            var reportRules = await ConstructAppReportRules(query, userConfig, ReportType.AppRules, ConstructRuleReportRules(false));

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>App Rules</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>App Rules</h2><p>Generated on: 2026-05-20T09:42:58Z (UTC)</p><p>Managements: TestMgt</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#1234-1234-1234-1234\">TestMgt</a></li><ul><li class=\"subli\"><a href=\"#1234-1234-1234-1234\">Mock Rulebase 1</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"1234-1234-1234-1234\">TestMgt</h3><hr><h4 id=\"1234-1234-1234-1234\">Mock Rulebase 1</h4><table><tr><th>Name</th><th>Source Zone</th><th>Source</th><th>Destination Zone</th><th>Destination</th><th>Services</th><th>Action</th><th>Track</th><th>Enabled</th><th>Uid</th><th>Comment</th><th>LastModified</th></tr><tr><td>TestRule1</td><td>srczn1<br>srczn2<br>srczn3</td><td><span style=\" color: red;\"><span class=\"bi bi-diagram-3-fill\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x1\" target=\"_top\" style=\" color: red;\">TestIp1</a> (1.2.3.4/32)</span><br><span class=\"text-secondary\">... (1 more)</span></td><td>dstzn1<br>dstzn2<br>dstzn3</td><td><span style=\" color: red;\"><span class=\"bi bi-three-dots\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x3\" target=\"_top\" style=\" color: red;\">TestIpRange</a> (1.2.3.4-1.2.3.5)</span></td><td><span class=\"bi bi-wrench-adjustable\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x1\" target=\"_top\" style=\"\">TestService1</a> (443/TCP)</td><td>accept</td><td>none</td><td><b>Y</b></td><td>uid1</td><td>comment1</td><td>2023-04-05</td></tr></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportRules.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void OwnerRecertificationSupportsCsvExport()
        {
            ClassicAssert.IsTrue(ReportType.OwnerRecertification.SupportsCsvExport());
        }

        [Test]
        public void OwnerRecertificationGenerateCsv()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };

            string csv = report.ExportToCsv();

            StringAssert.Contains("# Statistics", csv);
            StringAssert.Contains("# Overdue owners: 1", csv);
            StringAssert.Contains("# Owners due within 7 days: 1", csv);
            StringAssert.Contains("# Further active owners: 1", csv);
            StringAssert.Contains("# Owners with inactive recertification: 1", csv);
            StringAssert.Contains("\"Next Recertification Date\",\"Id\",\"Name\",\"Main responsible person (DN)\",\"Last Recertified\",\"Last Recertifier\",", csv);
            StringAssert.Contains("\"EXT-OVERDUE\",\"Overdue Owner\",\"overdue.main, overdue.second\",", csv);
            StringAssert.Contains("\"EXT-UPCOMING\",\"Upcoming Owner\",", csv);
            StringAssert.Contains("\"EXT-FURTHER\",\"Further Owner\",", csv);
            StringAssert.Contains("# Owners with inactive recertification", csv);
            StringAssert.Contains("\"Id\",\"Name\",\"Main responsible person (DN)\",", csv);
            StringAssert.Contains("\"EXT-INACTIVE\",\"Inactive Owner\",\"inactive.main\",", csv);
        }

        [Test]
        public void OwnerRecertificationExportEncodesOwnerIdAndName()
        {
            const string kPayload = "<b>x</b>\" onmouseover=\"x'";
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            FwoOwner owner = report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner;
            owner.ExtAppId = kPayload;
            owner.Name = kPayload;

            string html = RemoveLinebreaks(report.ExportToHtml());

            string encodedPayload = System.Net.WebUtility.HtmlEncode(kPayload);
            Assert.That(html, Does.Not.Contain("<b>x</b>"));
            Assert.That(html, Does.Contain($"<td>{encodedPayload}</td><td>{encodedPayload}</td>"));
        }

        [Test]
        public void OwnerRecertificationExportShowsConfiguredInitialRecertifierText()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.LastRecertifierDn = "Initial Recertifier";

            string csv = report.ExportToCsv();
            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.Contains(",\"Initial Recertifier\",", csv);
            StringAssert.Contains("<td>Overdue Owner</td><td>overdue.main, overdue.second</td><td>", html);
            StringAssert.Contains("<td>Initial Recertifier</td>", html);
        }

        [Test]
        public void OwnerRecertificationGenerateCsvMergesDisplayedTables()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.MergeOwnerRecertTables = true;

            string csv = report.ExportToCsv();

            StringAssert.Contains("# Recertification overview", csv);
            Assert.That(CountOccurrences(csv, "\"Next Recertification Date\""), Is.EqualTo(1));
            StringAssert.Contains("\"\",\"EXT-INACTIVE\",\"Inactive Owner\",\"inactive.main\",\"\",\"\",", csv);
            Assert.That(csv.IndexOf("\"EXT-OVERDUE\"", StringComparison.Ordinal), Is.LessThan(csv.IndexOf("\"EXT-UPCOMING\"", StringComparison.Ordinal)));
            Assert.That(csv.IndexOf("\"EXT-UPCOMING\"", StringComparison.Ordinal), Is.LessThan(csv.IndexOf("\"EXT-FURTHER\"", StringComparison.Ordinal)));
            Assert.That(csv.IndexOf("\"EXT-FURTHER\"", StringComparison.Ordinal), Is.LessThan(csv.IndexOf("\"EXT-INACTIVE\"", StringComparison.Ordinal)));
        }

        [Test]
        public void OwnerRecertificationGenerateCsvMergedTableIsSortedByNextRecertDate()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.MergeOwnerRecertTables = true;
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-FURTHER").Owner.NextRecertDate = DateTime.Today.AddDays(-5);

            string csv = report.ExportToCsv();

            Assert.That(csv.IndexOf("\"EXT-FURTHER\"", StringComparison.Ordinal), Is.LessThan(csv.IndexOf("\"EXT-OVERDUE\"", StringComparison.Ordinal)));
            Assert.That(csv.IndexOf("\"EXT-OVERDUE\"", StringComparison.Ordinal), Is.LessThan(csv.IndexOf("\"EXT-UPCOMING\"", StringComparison.Ordinal)));
            Assert.That(csv.IndexOf("\"EXT-UPCOMING\"", StringComparison.Ordinal), Is.LessThan(csv.IndexOf("\"EXT-INACTIVE\"", StringComparison.Ordinal)));
        }

        [Test]
        public void OwnerRecertificationGenerateCsvShowsSelectedOwnerAdditionalInfo()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAdditionalInfoKey = "business_unit";
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["business_unit"] = "Payments" };

            string csv = report.ExportToCsv();

            StringAssert.Contains("\"Add. Info: business_unit\",", csv);
            StringAssert.Contains("\"EXT-OVERDUE\",\"Overdue Owner\",\"overdue.main, overdue.second\",\"", csv);
            StringAssert.Contains("\",\"overdue.user\",\"Payments\",", csv);
        }

        [Test]
        public void OwnerRecertificationGenerateCsvShowsAddInfoFilterSummaryForValueMode()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
            {
                Name = "business_unit",
                Mode = AddInfoFilterMode.value,
                Value = "Payments"
            };
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["business_unit"] = "Payments" };

            string csv = report.ExportToCsv();

            StringAssert.Contains("# Add. Info: business_unit=Payments", csv);
            StringAssert.Contains("\"Add. Info: business_unit\",", csv);
        }

        [Test]
        public void OwnerRecertificationGenerateCsvWithoutUpcomingSectionForZeroDisplayPeriod()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport(0)
            };

            string csv = report.ExportToCsv();

            StringAssert.Contains("# Overdue owners: 1", csv);
            StringAssert.DoesNotContain("# Owners due within 0 days", csv);
            StringAssert.DoesNotContain("# No owners due within 0 days.", csv);
        }

        [Test]
        public void OwnerRecertificationGenerateCsvUsesCreationDateHintWhenOwnerSummaryDatesAreMissing()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertFallbackReport()
            };

            string csv = report.ExportToCsv();

            StringAssert.Contains("\"15.02.2026\",\"EXT-FALLBACK\",\"Fallback Owner\",\"\",\"01.02.2026 (Created)\",\"\",", csv);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlIncludesStatisticsAndInactiveSection()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };

            string html = report.ExportToHtml();

            StringAssert.Contains("<h3", html);
            StringAssert.Contains(">Statistics</h3>", html);
            StringAssert.Contains("<li>Overdue owners: 1</li>", html);
            StringAssert.Contains("<li>Owners due within 7 days: 1</li>", html);
            StringAssert.Contains("<li>Further active owners: 1</li>", html);
            StringAssert.Contains("<li>Owners with inactive recertification: 1</li>", html);
            StringAssert.Contains(">Owners with inactive recertification</h3>", html);
            StringAssert.Contains("<th>Id</th><th>Name</th><th>Main responsible person (DN)</th>", RemoveLinebreaks(html));
            StringAssert.Contains("<td>EXT-OVERDUE</td><td>Overdue Owner</td><td>overdue.main, overdue.second</td>", RemoveLinebreaks(html));
            StringAssert.Contains("<td>EXT-INACTIVE</td><td>Inactive Owner</td><td>inactive.main</td>", RemoveLinebreaks(html));
            StringAssert.DoesNotContain("<th>Last Recertified</th><th>Last Recertifier</th></tr><tr><td>EXT-INACTIVE", RemoveLinebreaks(html));
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlMergesDisplayedTables()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.MergeOwnerRecertTables = true;

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.Contains(">Recertification overview</h3>", html);
            StringAssert.DoesNotContain(">Owners with inactive recertification</h3>", html);
            Assert.That(CountOccurrences(html, "<table>"), Is.EqualTo(1));
            StringAssert.Contains("<tr><td></td><td>EXT-INACTIVE</td><td>Inactive Owner</td><td>inactive.main</td><td></td><td></td></tr>", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlShowsSelectedOwnerAdditionalInfo()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAdditionalInfoKey = "business_unit";
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["business_unit"] = "Payments" };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.DoesNotContain("<p>Owners: Overdue Owner; Upcoming Owner; Further Owner; Inactive Owner</p>", html);
            StringAssert.Contains("<p>Other filters: TestFilter</p>", html);
            StringAssert.DoesNotContain("<p>Add. Info: business_unit (existing)</p>", html);
            StringAssert.Contains("<td>overdue.user</td><td>Payments</td>", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlLegacyAdditionalInfoKeyKeepsAllOwnersVisible()
        {
            ReportOwnerRecerts report = new(new DynGraphqlQuery(""), userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAdditionalInfoKey = "business_unit";
            report.ReportData.OwnerData.First(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["business_unit"] = "Payments" };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.DoesNotContain("Add. Info: business_unit (existing)", html);
            StringAssert.Contains("<th>Add. Info: business_unit</th>", html);
            StringAssert.Contains("EXT-OVERDUE", html);
            StringAssert.Contains("EXT-UPCOMING", html);
            StringAssert.Contains("EXT-FURTHER", html);
            StringAssert.Contains("EXT-INACTIVE", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlHidesDisplayOnlyAddInfoFilter()
        {
            ReportOwnerRecerts report = new(new DynGraphqlQuery(""), userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
            {
                Name = "business_unit",
                Mode = AddInfoFilterMode.display_only
            };
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["business_unit"] = "Payments" };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.DoesNotContain("<p>Add. Info: business_unit", html);
            StringAssert.Contains("<th>Add. Info: business_unit</th>", html);
            StringAssert.DoesNotContain("Owners: ", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlHidesNotExistingAddInfoColumn()
        {
            ReportOwnerRecerts report = new(new DynGraphqlQuery(""), userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
            {
                Name = "business_unit",
                Mode = AddInfoFilterMode.not_existing
            };

            string html = RemoveLinebreaks(report.ExportToHtml());
            string csv = report.ExportToCsv();

            StringAssert.DoesNotContain("<th>Add. Info: business_unit</th>", html);
            StringAssert.Contains("Add. Info: business_unit (not existing)", csv);
            StringAssert.DoesNotContain("\"Add. Info: business_unit\"", csv);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlShowsValueAddInfoFilter()
        {
            ReportOwnerRecerts report = new(new DynGraphqlQuery(""), userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
            {
                Name = "business_unit",
                Mode = AddInfoFilterMode.value,
                Value = "Payments"
            };
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["business_unit"] = "Payments" };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.Contains("<p>Add. Info: business_unit=Payments</p>", html);
            StringAssert.DoesNotContain("Add. Info: business_unit (", html);
            StringAssert.DoesNotContain("<p>Other filters: TestFilter</p>", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlEncodesUserDerivedFilterText()
        {
            ReportOwnerRecerts report = new(new DynGraphqlQuery(""), userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
            {
                Name = "<script>alert(\"x\") & more</script>",
                Mode = AddInfoFilterMode.value,
                Value = "\"quoted\" & <value>"
            };
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["<script>alert(\"x\") & more</script>"] = "\"quoted\" & <value>" };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.DoesNotContain("<script>alert(\"x\")", html);
            StringAssert.Contains("<p>Add. Info: &lt;script&gt;alert(&quot;x&quot;) &amp; more&lt;/script&gt;=&quot;quoted&quot; &amp; &lt;value&gt;</p>", html);
            StringAssert.Contains("<th>Add. Info: &lt;script&gt;alert(&quot;x&quot;) &amp; more&lt;/script&gt;</th>", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlShowsOnlyEmptyStateWhenNoOwnersMatch()
        {
            ReportOwnerRecerts report = new(new DynGraphqlQuery(""), userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
            {
                Name = "business_unit",
                Mode = AddInfoFilterMode.value,
                Value = "missing"
            };

            string html = RemoveLinebreaks(report.ExportToHtml());
            string csv = report.ExportToCsv();

            StringAssert.Contains("No recertifiable owners assigned", html);
            StringAssert.Contains("Add. Info: business_unit=missing", html);
            StringAssert.DoesNotContain("Filter: business_unit=missing", html);
            StringAssert.DoesNotContain("Statistics", html);
            StringAssert.DoesNotContain("No overdue owners", html);
            StringAssert.Contains("# No recertifiable owners assigned", csv);
            StringAssert.Contains("# Add. Info: business_unit=missing", csv);
            StringAssert.DoesNotContain("# Statistics", csv);
            StringAssert.DoesNotContain("# Overdue owners:", csv);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlSkipsEmptyDeviceFilterLine()
        {
            ReportOwnerRecerts report = new(new DynGraphqlQuery(""), userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAddInfoFilter = new AddInfoFilter
            {
                Name = "business_unit",
                Mode = AddInfoFilterMode.existing
            };
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["business_unit"] = "Payments" };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.DoesNotContain("Devices:", html);
            StringAssert.DoesNotContain("Other filters:", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlShowsBooleanOwnerAdditionalInfoAsHtml()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport()
            };
            report.ReportData.OwnerAdditionalInfoKey = "recert_required";
            report.ReportData.OwnerData.Single(ownerReport => ownerReport.Owner.ExtAppId == "EXT-OVERDUE").Owner.AdditionalInfo =
                new() { ["recert_required"] = "true" };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.Contains("<td>✓</td>", html);
            StringAssert.DoesNotContain("<span class=\" bi bi-check-lg\"></span>", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlUsesCreationDateHintWhenOwnerSummaryDatesAreMissing()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertFallbackReport()
            };

            string html = RemoveLinebreaks(report.ExportToHtml());

            StringAssert.Contains("<td>15.02.2026</td><td>EXT-FALLBACK</td><td>Fallback Owner</td><td></td><td>01.02.2026 (Created)</td><td></td>", html);
        }

        [Test]
        public void OwnerRecertificationGenerateHtmlWithoutUpcomingSectionForZeroDisplayPeriod()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport(0)
            };

            string html = report.ExportToHtml();

            StringAssert.DoesNotContain(">Owners due within 0 days</h3>", html);
            StringAssert.DoesNotContain("<li>Owners due within 0 days:", html);
            StringAssert.DoesNotContain("No owners due within 0 days.", html);
        }

        [Test]
        public void OwnerRecertificationUsesAlternativeFurtherHeadlineWhenNextRecertDateIsMissing()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport(withNullFurtherDate: true)
            };

            string csv = report.ExportToCsv();

            StringAssert.Contains("# Further owners: 1", csv);
            StringAssert.DoesNotContain("# Further active owners: 1", csv);
        }

        [Test]
        public void OwnerRecertificationInactiveOwnersAreOrderedByIdInCsv()
        {
            ReportOwnerRecerts report = new(query, userConfig, ReportType.OwnerRecertification)
            {
                ReportData = ConstructOwnerRecertReport(withMultipleInactiveOwners: true)
            };

            string csv = report.ExportToCsv();
            int firstInactive = csv.IndexOf("\"EXT-INACTIVE-LOW\",\"Inactive Owner Low\",", StringComparison.Ordinal);
            int secondInactive = csv.IndexOf("\"EXT-INACTIVE\",\"Inactive Owner\",", StringComparison.Ordinal);

            Assert.That(firstInactive, Is.GreaterThanOrEqualTo(0));
            Assert.That(secondInactive, Is.GreaterThanOrEqualTo(0));
            Assert.That(firstInactive, Is.LessThan(secondInactive));
        }

        [Test]
        public void OwnersGenerateCsvAndHtml()
        {
            ReportOwners report = new(query, userConfig, ReportType.Owners)
            {
                ReportData = new ReportData()
                {
                    OwnerData =
                    [
                        new OwnerConnectionReport()
                        {
                            Owner = new FwoOwner()
                            {
                                ExtAppId = "APP-1",
                                Name = "Owner One",
                                Criticality = "High",
                                OwnerLifeCycleStateId = 1,
                                OwnerLifeCycleState = new OwnerLifeCycleState() { Id = 1, Name = "Active", ActiveState = true },
                                AdditionalInfo = new Dictionary<string, string>() { { "department", "IT" }, { "region", "EU" } },
                                OwnerResponsibles =
                                [
                                    new OwnerResponsible(){ Dn = "cn=user1,ou=users,dc=test", ResponsibleTypeId = 1 },
                                    new OwnerResponsible(){ Dn = "cn=user2,ou=users,dc=test", ResponsibleTypeId = 2 }
                                ]
                            }
                        }
                    ]
                }
            };
            SetPrivateField(report, "ownerLifeCycleStates", new Dictionary<int, string> { { 1, "Active" } });
            SetPrivateField(report, "ownerResponsibleTypes", new List<OwnerResponsibleType>
            {
                new OwnerResponsibleType() { Id = 1, Name = "Main", Active = true, SortOrder = 1 },
                new OwnerResponsibleType() { Id = 2, Name = "Backup", Active = true, SortOrder = 2 }
            });

            string csv = report.ExportToCsv();
            string html = RemoveLinebreaks(report.ExportToHtml());
            string json = report.ExportToJson();

            StringAssert.Contains("\"Id\",\"Name\",\"Criticality\",\"State\",\"Production state Id\",\"Production state Name\",\"Main\",\"Backup\",\"Additional Info\",", csv);
            StringAssert.Contains("\"APP-1\",\"Owner One\",\"High\",\"Active\",\"1\",\"Active\",\"user1\",\"user2\",\"department: IT; region: EU\",", csv);
            StringAssert.Contains("<th>Id</th><th>Name</th><th>Criticality</th><th>State</th><th>Production state Id</th><th>Production state Name</th><th>Main</th><th>Backup</th><th>Additional Info</th>", html);
            StringAssert.Contains("<td>APP-1</td><td>Owner One</td><td>High</td><td>Active</td><td>1</td><td>Active</td><td>user1</td><td>user2</td><td>department: IT<br>region: EU</td>", html);
            StringAssert.Contains("\"owner_lifecycle_state_id\": 1", json);
            StringAssert.Contains("\"name\": \"Active\"", json);
        }

        [Test]
        public void OwnersGenerateCsvAndHtml_IgnoreOwnerAddInfoFilter()
        {
            ReportOwners report = new(query, userConfig, ReportType.Owners)
            {
                ReportData = new ReportData()
                {
                    OwnerAddInfoFilter = new AddInfoFilter
                    {
                        Name = "department",
                        Mode = AddInfoFilterMode.value,
                        Value = "IT"
                    },
                    OwnerData =
                    [
                        new OwnerConnectionReport()
                        {
                            Owner = new FwoOwner()
                            {
                                ExtAppId = "APP-1",
                                Name = "Owner One",
                                AdditionalInfo = new Dictionary<string, string>() { { "department", "IT" } }
                            }
                        },
                        new OwnerConnectionReport()
                        {
                            Owner = new FwoOwner()
                            {
                                ExtAppId = "APP-2",
                                Name = "Owner Two",
                                AdditionalInfo = new Dictionary<string, string>() { { "department", "HR" } }
                            }
                        }
                    ]
                }
            };

            string csv = report.ExportToCsv();
            string html = RemoveLinebreaks(report.ExportToHtml());
            string json = report.ExportToJson();

            Assert.Multiple(() =>
            {
                StringAssert.Contains("\"APP-1\",\"Owner One\"", csv);
                StringAssert.Contains("\"APP-2\",\"Owner Two\"", csv);
                StringAssert.Contains("<td>APP-1</td><td>Owner One</td>", html);
                StringAssert.Contains("<td>APP-2</td><td>Owner Two</td>", html);
                StringAssert.Contains("\"APP-1\"", json);
                StringAssert.Contains("\"APP-2\"", json);
            });
        }

        private static void SetPrivateField<T>(object target, string fieldName, T value)
        {
            FieldInfo? field = target.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(target.GetType().FullName, fieldName);
            }
            field.SetValue(target, value);
        }

        [Test]
        public void ConnectionsGenerateHtml()
        {
            Log.WriteInfo("Test Log", "starting connection report html generation");
            ReportConnections reportConnections = new(query, userConfig, ReportType.Connections)
            {
                ReportData = ConstructConnectionReport()
            };

            string expectedHtmlResult = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>Connections Report</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>Connections Report</h2><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Owners: TestOwner</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#" + StaticAnkerId + "\">TestOwner (APP-1234)</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Connections</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Interfaces</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Own Common Services</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Objects</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Services</a></li></ul><li><a href=\"#" + StaticAnkerId + "\">Global Common Services</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Objects</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Services</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr><h3 id=\"" + StaticAnkerId + "\">TestOwner (APP-1234)</h3><h4 id=\"" + StaticAnkerId + "\">Connections</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Functional Reason</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>1</td><td>101</td><td>Conn1</td><td></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x11\" target=\"_top\" style=\"\">AppServer1 (1.0.0.0)</a></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x41\" target=\"_top\" style=\"\">ServiceGroup1</a><br><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x31\" target=\"_top\" style=\"\">Service1 (1234/TCP)</a></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x21\" target=\"_top\" style=\"\">AppRole1 (AR1)</a></td></table><hr><h4 id=\"" + StaticAnkerId + "\">Interfaces</h4><table><tr><th>No.</th><th>Id</th><th>Interface Permission</th><th>Name</th><th>Interface Description</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>1</td><td>102</td><td>Public</td><td>Inter2</td><td></td><td></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x0\" target=\"_top\" style=\"\"></a><br><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x32\" target=\"_top\" style=\"\">Service2 (2345/UDP)</a></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x0\" target=\"_top\" style=\"\">noRole ()</a><br><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x12\" target=\"_top\" style=\"\">AppServer2 (2.0.0.0)</a></td></table><hr><h4 id=\"" + StaticAnkerId + "\">Own Common Services</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Functional Reason</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>1</td><td>103</td><td>ComSvc3</td><td></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x11\" target=\"_top\" style=\"\">AppServer1 (1.0.0.0)</a></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x0\" target=\"_top\" style=\"\"></a><br><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc1x32\" target=\"_top\" style=\"\">Service2 (2345/UDP)</a></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj1x12\" target=\"_top\" style=\"\">AppServer2 (2.0.0.0)</a></td></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Objects</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Ip</th><th>Members</th></tr><tr><td>1</td><td>21</td><td><a name=\"nwobj1x21\">AppRole1 (AR1)</a></td><td></td><td>AppServer1</td><tr><td>2</td><td>11</td><td><a name=\"nwobj1x11\">AppServer1</a></td><td>1.0.0.0</td><td></td><tr><td>3</td><td>0</td><td><a name=\"nwobj1x0\">noRole ()</a></td><td></td><td></td><tr><td>4</td><td>12</td><td><a name=\"nwobj1x12\">AppServer2</a></td><td>2.0.0.0</td><td></td></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Services</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Protocol</th><th>Port</th><th>Members</th></tr><tr><td>1</td><td>41</td><td><a name=\"svc1x41\">ServiceGroup1</a></td><td></td><td></td><td>Service1</td><tr><td>2</td><td>31</td><td><a name=\"svc1x31\">Service1</a></td><td>TCP</td><td>1234</td><td></td><tr><td>3</td><td>0</td><td><a name=\"svc1x0\"></a></td><td></td><td></td><td></td><tr><td>4</td><td>32</td><td><a name=\"svc1x32\">Service2</a></td><td>UDP</td><td>2345</td><td></td></table><hr><hr><h3 id=\"" + StaticAnkerId + "\">Global Common Services</h3><table><tr><th>No.</th><th>Id</th><th>Owner</th><th>Name</th><th>Functional Reason</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>1</td><td>103</td><td>App1</td><td>ComSvc3</td><td></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj2x11\" target=\"_top\" style=\"\">AppServer1 (1.0.0.0)</a></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc2x0\" target=\"_top\" style=\"\"></a><br><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#svc2x32\" target=\"_top\" style=\"\">Service2 (2345/UDP)</a></td><td><span class=\"\">&nbsp;</span><a onclick=\"event.stopPropagation();\" href=\"#nwobj2x12\" target=\"_top\" style=\"\">AppServer2 (2.0.0.0)</a></td></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Objects</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Ip</th><th>Members</th></tr><tr><td>1</td><td>11</td><td><a name=\"nwobj2x11\">AppServer1</a></td><td>1.0.0.0</td><td></td><tr><td>2</td><td>12</td><td><a name=\"nwobj2x12\">AppServer2</a></td><td>2.0.0.0</td><td></td></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Services</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Protocol</th><th>Port</th><th>Members</th></tr><tr><td>1</td><td>0</td><td><a name=\"svc2x0\"></a></td><td></td><td></td><td></td><tr><td>2</td><td>32</td><td><a name=\"svc2x32\">Service2</a></td><td>UDP</td><td>2345</td><td></td></table><hr></body></html>";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportConnections.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);
        }

        [Test]
        public void VariancesGenerateHtml()
        {
            // TODO: to be enhanced
            Log.WriteInfo("Test Log", "starting variance report html generation");
            ReportVariances reportVariances = new(query, userConfig, ReportType.VarianceAnalysis)
            {
                ReportData = ConstructVarianceReport()
            };

            string expectedHtmlResult = $$"""<!DOCTYPE html><html><head><meta charset="utf-8"/><meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'"/><title>VarianceAnalysis</title><style>""" +
            $$"""table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td """ +
            $$"""{border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body>""" +
            $$"""<h2>VarianceAnalysis</h2><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Owners: TestOwner</p><p>Filter: TestFilter</p><hr><div id="toc_container"><h2>Table of content</h2>""" +
            $$"""<ul class="toc_list"><li><a href="#{{StaticAnkerId}}">TestOwner</a></li><ul><li class="subli"><a href="#{{StaticAnkerId}}">AppRoles Not Implemented</a></li><ul><li class="subli"><a href="#{{StaticAnkerId}}"></a></li></ul><li class="subli"><a href="#{{StaticAnkerId}}">AppRoles With Diffs</a></li>""" +
            $$"""<ul><li class="subli"><a href="#{{StaticAnkerId}}"></a></li></ul><li class="subli"><a href="#{{StaticAnkerId}}">Connections not implemented</a></li><ul><li class="subli"><a href="#{{StaticAnkerId}}">Connections</a></li></ul><li class="subli"><a href="#{{StaticAnkerId}}">Connections with Diffs</a></li>""" +
            $$"""<ul><li class="subli"><a href="#{{StaticAnkerId}}">Conn2</a></li></ul><li class="subli"><a href="#{{StaticAnkerId}}">Network Objects</a></li><li class="subli"><a href="#{{StaticAnkerId}}">Network Services</a></li></ul></ul></div><style>""" +
            $$"""#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}""" +
            $$"""#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr>In this report...<br>""" +
            $$"""<h3 id="{{StaticAnkerId}}">TestOwner</h3><table><tr><th></th><th>fullymodelled</th><th>Implemented</th><th>Not Implemented</th><th>With Diffs</th></tr><tr><td>AppRoles</td><td>2</td><td>0</td><td>1</td><td>1</td></tr><tr><td>Connections</td><td>2</td><td>0</td><td>1</td><td>1</td></tr></table><hr>""" +
            $$"""<h4 id="{{StaticAnkerId}}">AppRoles Not Implemented</h4><h5 id="{{StaticAnkerId}}"></h5><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Members</th></tr><tr><td>1</td><td>21</td><td>AppRole1</td><td>AppServer1 (1.0.0.0)</td></table><hr><hr>""" +
            $$"""<h4 id="{{StaticAnkerId}}">AppRoles With Diffs</h4><h5 id="{{StaticAnkerId}}"></h5><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Missing App Servers</th><th>Surplus App Servers</th></tr><tr><td>1</td><td>22</td><td>AppRole2</td><td>AppServer2 (2.0.0.0)</td><td></td></table><hr><hr>""" +
            $$"""<h4 id="{{StaticAnkerId}}">Connections not implemented</h4><h5 id="{{StaticAnkerId}}">Connections</h5><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Functional Reason</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>1</td><td>101</td><td>Conn1</td><td></td>""" +
            $$"""<td>Area50 (NA50)<br>AppRole1 (AR1)<br>AppServer1 (1.0.0.0)</td><td>ServiceGroup1<br>Service1 (1234/TCP)</td><td>AppRole2 (AR2)</td></table><hr>""" +
            $$"""<h4 id="{{StaticAnkerId}}">Connections with Diffs</h4><h5 id="{{StaticAnkerId}}">Conn2</h5><table><tr><th>Id</th><th>Name</th><th>Functional Reason</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>102</td><td>Conn2</td><td></td>""" +
            $$"""<td>AppServer1 (1.0.0.0)</td><td>Service1 (1234/TCP)</td><td>AppRole2 (AR2)</td></table><table><tr><th>Management</th><th>Gateway</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td></td><td></td>""" +
            $$"""<td><p><span class="{{Icons.ObjGroup}}"></span><br></p></td><td><p><span class="{{Icons.ObjGroup}}"></span><br></p></td><td><p><span class="{{Icons.ObjGroup}}"></span><br></p></td></tr></table><hr>""" +
            $$"""<h4 id="{{StaticAnkerId}}">Network Objects</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Ip</th><th>Members</th></tr><tr><td>1</td><td>51</td><td><a name="nwobj0x51">Area50 (NA50)</a></td><td></td><td>...</td><tr><td>2</td><td>21</td>""" +
            $$"""<td><a name="nwobj0x21">AppRole1 (AR1)</a></td><td></td><td>AppServer1</td><tr><td>3</td><td>11</td><td><a name="nwobj0x11">AppServer1</a></td><td>1.0.0.0</td><td></td><tr><td>4</td><td>22</td><td><a name="nwobj0x22">AppRole2 (AR2)</a></td><td></td>""" +
            $$"""<td>AppServer2</td><tr><td>5</td><td>12</td><td><a name="nwobj0x12">AppServer2</a></td><td>2.0.0.0</td><td></td></table><hr>""" +
            $$"""<h4 id="{{StaticAnkerId}}">Network Services</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Protocol</th><th>Port</th><th>Members</th></tr><tr><td>1</td><td>41</td><td><a name="svc0x41">ServiceGroup1</a></td><td></td><td></td><td>Service1</td>""" +
            $$"""<tr><td>2</td><td>31</td><td><a name="svc0x31">Service1</a></td><td>TCP</td><td>1234</td><td></td></table><hr><hr></body></html>""";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedHtmlResult = RFC3339DateTimePattern().Replace(expectedHtmlResult, UTCNOW);

            string reportHtml = RemoveLinebreaks(reportVariances.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            IEnumerable<string> matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult, reportHtml);

            userConfig.ResolveNetworkAreas = true;
            reportVariances = new(query, userConfig, ReportType.VarianceAnalysis)
            {
                ReportData = ConstructVarianceReport()
            };

            string expectedHtmlResult2 = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"/><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; font-src 'none'; img-src 'none'; script-src 'none'; frame-src 'none'; connect-src 'none'\"/><title>VarianceAnalysis</title><style>table {font-family: arial, sans-serif;font-size: 10px;border-collapse: collapse;width: 100%;}td {border: 1px solid #000000;text-align: left;padding: 3px;}th {border: 1px solid #000000;text-align: left;padding: 3px;background-color: #dddddd;}</style></head><body><h2>VarianceAnalysis</h2><p>Generated on: 2026-05-20T10:00:36Z (UTC)</p><p>Owners: TestOwner</p><p>Filter: TestFilter</p><hr><div id=\"toc_container\"><h2>Table of content</h2><ul class=\"toc_list\"><li><a href=\"#" + StaticAnkerId + "\">TestOwner</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">AppRoles Not Implemented</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\"></a></li></ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">AppRoles With Diffs</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\"></a></li></ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Connections not implemented</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Connections</a></li></ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Connections with Diffs</a></li><ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Conn2</a></li></ul><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Objects</a></li><li class=\"subli\"><a href=\"#" + StaticAnkerId + "\">Network Services</a></li></ul></ul></div><style>#toc_container {background: #f9f9f9 none repeat scroll 0 0;border: 1px solid #aaa;display: table;font-size: 95%;margin-bottom: 1em;padding: 10px;width: 100%;}#toc_container ul{list-style-type: none;}.subli {list-style-type: square;}.toc_list ul li {margin-bottom: 4px;}.toc_list a {color: black;font-family: 'Arial';font-size: 12pt;}</style><hr>In this report...<br><h3 id=\"" + StaticAnkerId + "\">TestOwner</h3><table><tr><th></th><th>fullymodelled</th><th>Implemented</th><th>Not Implemented</th><th>With Diffs</th></tr><tr><td>AppRoles</td><td>2</td><td>0</td><td>1</td><td>1</td></tr><tr><td>Connections</td><td>2</td><td>0</td><td>1</td><td>1</td></tr></table><hr><h4 id=\"" + StaticAnkerId + "\">AppRoles Not Implemented</h4><h5 id=\"" + StaticAnkerId + "\"></h5><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Members</th></tr><tr><td>1</td><td>21</td><td>AppRole1</td><td>AppServer1 (1.0.0.0)</td></table><hr><hr><h4 id=\"" + StaticAnkerId + "\">AppRoles With Diffs</h4><h5 id=\"" + StaticAnkerId + "\"></h5><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Missing App Servers</th><th>Surplus App Servers</th></tr><tr><td>1</td><td>22</td><td>AppRole2</td><td>AppServer2 (2.0.0.0)</td><td></td></table><hr><hr><h4 id=\"" + StaticAnkerId + "\">Connections not implemented</h4><h5 id=\"" + StaticAnkerId + "\">Connections</h5><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Functional Reason</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>1</td><td>101</td><td>Conn1</td><td></td><td>Area50 (NA50)<br>AppRole1 (AR1)<br>AppServer1 (1.0.0.0)</td><td>ServiceGroup1<br>Service1 (1234/TCP)</td><td>AppRole2 (AR2)</td></table><hr><h4 id=\"" + StaticAnkerId + "\">Connections with Diffs</h4><h5 id=\"" + StaticAnkerId + "\">Conn2</h5><table><tr><th>Id</th><th>Name</th><th>Functional Reason</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td>102</td><td>Conn2</td><td></td><td>AppServer1 (1.0.0.0)</td><td>Service1 (1234/TCP)</td><td>AppRole2 (AR2)</td></table><table><tr><th>Management</th><th>Gateway</th><th>Source</th><th>Services</th><th>Destination</th></tr><tr><td></td><td></td><td><p><span class=\"" + Icons.ObjGroup + "\"></span><br></p></td><td><p><span class=\"" + Icons.ObjGroup + "\"></span><br></p></td><td><p><span class=\"" + Icons.ObjGroup + "\"></span><br></p></td></tr></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Objects</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Ip</th><th>Members</th></tr><tr><td>1</td><td>51</td><td><a name=\"nwobj0x51\">Area50 (NA50)</a></td><td></td><td>Net1</td><tr><td>2</td><td>1</td><td><a name=\"nwobj0x1\">Net1</a></td><td>1.0.0.0</td><td></td><tr><td>3</td><td>21</td><td><a name=\"nwobj0x21\">AppRole1 (AR1)</a></td><td></td><td>AppServer1</td><tr><td>4</td><td>11</td><td><a name=\"nwobj0x11\">AppServer1</a></td><td>1.0.0.0</td><td></td><tr><td>5</td><td>22</td><td><a name=\"nwobj0x22\">AppRole2 (AR2)</a></td><td></td><td>AppServer2</td><tr><td>6</td><td>12</td><td><a name=\"nwobj0x12\">AppServer2</a></td><td>2.0.0.0</td><td></td></table><hr><h4 id=\"" + StaticAnkerId + "\">Network Services</h4><table><tr><th>No.</th><th>Id</th><th>Name</th><th>Protocol</th><th>Port</th><th>Members</th></tr><tr><td>1</td><td>41</td><td><a name=\"svc0x41\">ServiceGroup1</a></td><td></td><td></td><td>Service1</td><tr><td>2</td><td>31</td><td><a name=\"svc0x31\">Service1</a></td><td>TCP</td><td>1234</td><td></td></table><hr><hr></body></html>";

            expectedHtmlResult2 = RFC3339DateTimePattern().Replace(expectedHtmlResult2, UTCNOW);

            reportHtml = RemoveLinebreaks(reportVariances.ExportToHtml());
            reportHtml = RFC3339DateTimePattern().Replace(reportHtml, UTCNOW);

            matches = reportHtml.GetMatches(ToCRegexPattern, ToCAnkerIdGroupName);
            reportHtml = reportHtml.ReplaceAll(matches, StaticAnkerId);

            ClassicAssert.AreEqual(expectedHtmlResult2, reportHtml);
        }
        #endregion
        #region CSV Tests
        [Test]
        public void ResolvedRulesGenerateCsv()
        {
            Log.WriteInfo("Test Log", "starting rules report resolved csv generation");
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.ResolvedRules, ConstructRuleReportRules(true));

            string expectedCsvResult = "# report type: Rules Report (resolved)" +
                                       "# report generation date: 2026-05-20T10:00:36Z (UTC)" +
                                       "# date of configuration shown: 2023-04-20T15:50:04Z (UTC)" +
                                       "# device filter: TestMgt [Mock Device 1]" +
                                       "# other filters: TestFilter" +
                                       "# report generator: Firewall Orchestrator - https://fwo.cactus.de/en" +
                                       "# data protection level: For internal use only#" +
                                       "\"management-name\",\"device-name\",\"rule-number\",\"rule-name\",\"source-zone\",\"source\",\"destination-zone\",\"destination\",\"service\",\"action\",\"track\",\"rule-enabled\",\"rule-uid\",\"rule-comment\",\"last-modified\"" +
                                       "\"TestMgt\",\"Mock Device 1\",\"1\",\"Mock Rulebase 1\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\"" +
                                       "\"TestMgt\",\"Mock Device 1\",\"1.1\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"TestIp1 (1.2.3.4/32),TestIp2 (127.0.0.1/32)\",\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"TestIpRange (1.2.3.4-1.2.3.5)\",\"TestService1 (443/TCP)\",\"accept\",\"none\",\"enabled\",\"uid1\",\"comment1\",\"2023-04-05\"" +
                                       "\"TestMgt\",\"Mock Device 1\",\"1.2\",\"TestRule2\",\"\",\"not(TestUser1@TestIp1 (1.2.3.4/32),TestUser1@TestIp2 (127.0.0.1/32))\",\"\",\"not(TestUser2@TestIpRange (1.2.3.4-1.2.3.5))\",\"not(TestService2 (6666-7777/UDP))\",\"deny\",\"none\",\"enabled\",\"uid2:123\",\"comment2\",\"2023-04-05\"";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedCsvResult = RFC3339DateTimePattern().Replace(expectedCsvResult, UTCNOW);

            string csvExport = RemoveLinebreaks(reportRules.ExportToCsv());
            csvExport = RFC3339DateTimePattern().Replace(csvExport, UTCNOW);

            ClassicAssert.AreEqual(expectedCsvResult, csvExport);
        }

        [Test]
        public void ResolvedRulesTechGenerateCsv()
        {
            Log.WriteInfo("Test Log", "starting rules report tech csv generation");
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.ResolvedRulesTech, ConstructRuleReportRules(true));

            string expectedCsvResult = "# report type: Rules Report (technical)" +
            "# report generation date: 2026-05-20T10:00:36Z (UTC)" +
            "# date of configuration shown: 2023-04-20T15:50:04Z (UTC)" +
            "# device filter: TestMgt [Mock Device 1]" +
            "# other filters: TestFilter" +
            "# report generator: Firewall Orchestrator - https://fwo.cactus.de/en" +
            "# data protection level: For internal use only#" +
            "\"management-name\",\"device-name\",\"rule-number\",\"rule-name\",\"source-zone\",\"source\",\"destination-zone\",\"destination\",\"service\",\"action\",\"track\",\"rule-enabled\",\"rule-uid\",\"rule-comment\",\"last-modified\"" +
            "\"TestMgt\",\"Mock Device 1\",\"1\",\"Mock Rulebase 1\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\",\"\"" +
            "\"TestMgt\",\"Mock Device 1\",\"1.1\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"1.2.3.4/32,127.0.0.1/32\",\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"1.2.3.4-1.2.3.5\",\"443/TCP\",\"accept\",\"none\",\"enabled\",\"uid1\",\"comment1\",\"2023-04-05\"" +
            "\"TestMgt\",\"Mock Device 1\",\"1.2\",\"TestRule2\",\"\",\"not(TestUser1@1.2.3.4/32,TestUser1@127.0.0.1/32)\",\"\",\"not(TestUser2@1.2.3.4-1.2.3.5)\",\"not(6666-7777/UDP)\",\"deny\",\"none\",\"enabled\",\"uid2:123\",\"comment2\",\"2023-04-05\"";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedCsvResult = RFC3339DateTimePattern().Replace(expectedCsvResult, UTCNOW);

            string csvExport = RemoveLinebreaks(reportRules.ExportToCsv());
            csvExport = RFC3339DateTimePattern().Replace(csvExport, UTCNOW);

            ClassicAssert.AreEqual(expectedCsvResult, csvExport);
        }

        [Test]
        public void ResolvedChangesGenerateCsv()
        {
            Log.WriteInfo("Test Log", "starting changes report resolved csv generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChanges, new TimeFilter(), false)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedCsvResult = "# report type: Changes Report (resolved)" +
            "# report generation date: 2026-05-20T10:00:36Z (UTC)" +
            "# device filter: TestMgt [TestDev]" +
            "# other filters: TestFilter" +
            "# report generator: Firewall Orchestrator - https://fwo.cactus.de/en" +
            "# data protection level: For internal use only#\"Rules\"" +
            "\"management-name\",\"change-time\",\"change-type\",\"rule-name\",\"source-zone\",\"source\",\"destination-zone\",\"destination\",\"service\",\"action\",\"track\",\"rule-enabled\",\"enforcing_device\",\"rule-uid\",\"rule-comment\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule added\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"TestIp1 (1.2.3.4/32),TestIp2 (127.0.0.1/32)\"," +
            "\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"TestIpRange (1.2.3.4-1.2.3.5)\",\"TestService1 (443/TCP)\",\"accept\",\"none\",\"enabled\",\"\",\"uid1\",\"comment1\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule modified\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"TestIp2 (127.0.0.1/32) deleted: TestIp1 (1.2.3.4/32) added: TestIp1Changed (2.3.4.5)\"," +
            "\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"TestIpRange (1.2.3.4-1.2.3.5) added: TestIpNew (10.0.6.0/24)\"," +
            "\" deleted: TestService1 (443/TCP) added: not(TestService1 (443/TCP))\",\"accept\",\"none\",\"enabled\",\"\",\" deleted: uid1\",\" deleted: comment1 added: new comment\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule modified\",\"TestRule2\",\"\",\"not(TestUser1@TestIp1 (1.2.3.4/32),TestUser1@TestIp2 (127.0.0.1/32))\"," +
            "\"\",\" deleted: not(TestUser2@TestIpRange (1.2.3.4-1.2.3.5)) added: TestUser2@TestIpRange (1.2.3.4-1.2.3.5)\"," +
            "\" deleted: not(TestService2 (6666-7777/UDP)) added: TestService2 (6666-7777/UDP)\",\"deny\",\"none\",\" deleted: enabled added: disabled\",\"\",\"uid2:123\",\"comment2\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule deleted\",\"TestRule2\",\"\",\"not(TestUser1@TestIp1 (1.2.3.4/32),TestUser1@TestIp2 (127.0.0.1/32))\"," +
            "\"\",\"not(TestUser2@TestIpRange (1.2.3.4-1.2.3.5))\",\"not(TestService2 (6666-7777/UDP))\",\"deny\",\"none\",\"enabled\",\"\",\"uid2:123\",\"comment2\"";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedCsvResult = RFC3339DateTimePattern().Replace(expectedCsvResult, UTCNOW);

            string csvExport = RemoveLinebreaks(reportChanges.ExportToCsv());
            csvExport = RFC3339DateTimePattern().Replace(csvExport, UTCNOW);

            ClassicAssert.AreEqual(expectedCsvResult, csvExport);
        }

        [Test]
        public void ResolvedChangesGenerateCsvIncludeObjects()
        {
            Log.WriteInfo("Test Log", "starting changes report resolved csv generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChanges, new TimeFilter(), true)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedCsvResult = "# report type: Changes Report (resolved)# report generation date: 2026-05-20T10:00:36Z (UTC)# device filter: TestMgt [TestDev]# other filters: TestFilter# report generator: Firewall Orchestrator - https://fwo.cactus.de/en# data protection level: For internal use only#\"Rules\"\"management-name\",\"change-time\",\"change-type\",\"rule-name\",\"source-zone\",\"source\",\"destination-zone\",\"destination\",\"service\",\"action\",\"track\",\"rule-enabled\",\"enforcing_device\",\"rule-uid\",\"rule-comment\"\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule added\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"TestIp1 (1.2.3.4/32),TestIp2 (127.0.0.1/32)\",\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"TestIpRange (1.2.3.4-1.2.3.5)\",\"TestService1 (443/TCP)\",\"accept\",\"none\",\"enabled\",\"\",\"uid1\",\"comment1\"\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule modified\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"TestIp2 (127.0.0.1/32) deleted: TestIp1 (1.2.3.4/32) added: TestIp1Changed (2.3.4.5)\",\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"TestIpRange (1.2.3.4-1.2.3.5) added: TestIpNew (10.0.6.0/24)\",\" deleted: TestService1 (443/TCP) added: not(TestService1 (443/TCP))\",\"accept\",\"none\",\"enabled\",\"\",\" deleted: uid1\",\" deleted: comment1 added: new comment\"\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule modified\",\"TestRule2\",\"\",\"not(TestUser1@TestIp1 (1.2.3.4/32),TestUser1@TestIp2 (127.0.0.1/32))\",\"\",\" deleted: not(TestUser2@TestIpRange (1.2.3.4-1.2.3.5)) added: TestUser2@TestIpRange (1.2.3.4-1.2.3.5)\",\" deleted: not(TestService2 (6666-7777/UDP)) added: TestService2 (6666-7777/UDP)\",\"deny\",\"none\",\" deleted: enabled added: disabled\",\"\",\"uid2:123\",\"comment2\"\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule deleted\",\"TestRule2\",\"\",\"not(TestUser1@TestIp1 (1.2.3.4/32),TestUser1@TestIp2 (127.0.0.1/32))\",\"\",\"not(TestUser2@TestIpRange (1.2.3.4-1.2.3.5))\",\"not(TestService2 (6666-7777/UDP))\",\"deny\",\"none\",\"enabled\",\"\",\"uid2:123\",\"comment2\"#\"Network objects\"\"management-name\",\"change-time\",\"change-type\",\"object-name\",\"type\",\"ip_address\",\"members\",\"object-uid\",\"object-comment\"\"TestMgt\",\"05.04.2023 12:00:00\",\"network_object_added\",\"TestIp1\",\"network\",\" (1.2.3.4)\",\"Member-019df824-38a9-787b-b510-503680399092\",\"019df824-38a9-787b-b510-503680399092\",\"Comment-019df824-38a9-787b-b510-503680399092\"\"TestMgt\",\"05.04.2023 12:00:00\",\"network_object_modified\",\" deleted: TestIp1 added: TestIp1Changed\",\" deleted: network added: host\",\" deleted:  (1.2.3.4) added:  (2.3.4.5)\",\"Member-019df824-38a9-787b-b510-503680399092\",\"019df824-38a9-787b-b510-503680399092\",\"Comment-019df824-38a9-787b-b510-503680399092\"\"TestMgt\",\"05.04.2023 12:00:00\",\"network_object_deleted\",\"TestIp2\",\"network\",\" (127.0.0.1)\",\"Member-019df824-38a9-787b-b510-503680399092\",\"019df824-38a9-787b-b510-503680399092\",\"Comment-019df824-38a9-787b-b510-503680399092\"#\"Service objects\"\"management-name\",\"change-time\",\"change-type\",\"service-name\",\"type\",\"protocol\",\"port\",\"members\",\"service-uid\",\"service-comment\"\"TestMgt\",\"05.04.2023 12:00:00\",\"service_added\",\"TestService1\",\"\",\"TCP\",\" (443)\",\"Member-019df824-38a9-787b-b510-503680399092\",\"019df824-38a9-787b-b510-503680399092\",\"Comment-019df824-38a9-787b-b510-503680399092\"\"TestMgt\",\"05.04.2023 12:00:00\",\"service_modified\",\" deleted: TestService1 added: TestService2\",\"\",\" deleted: TCP added: UDP\",\" deleted:  (443) added:  (6666-7777)\",\"Member-019df824-38a9-787b-b510-503680399092\",\"019df824-38a9-787b-b510-503680399092\",\"Comment-019df824-38a9-787b-b510-503680399092\"\"TestMgt\",\"05.04.2023 12:00:00\",\"service_deleted\",\"TestService1\",\"\",\"TCP\",\" (443)\",\"Member-019df824-38a9-787b-b510-503680399092\",\"019df824-38a9-787b-b510-503680399092\",\"Comment-019df824-38a9-787b-b510-503680399092\"";
            expectedCsvResult = GuidRegexPattern().Replace(expectedCsvResult, StaticUid);

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedCsvResult = RFC3339DateTimePattern().Replace(expectedCsvResult, UTCNOW);

            string csvExport = RemoveLinebreaks(reportChanges.ExportToCsv());
            csvExport = RFC3339DateTimePattern().Replace(csvExport, UTCNOW);

            ClassicAssert.AreEqual(expectedCsvResult, csvExport);
        }

        [Test]
        public void ResolvedChangesTechGenerateCsv()
        {
            Log.WriteInfo("Test Log", "starting changes report tech csv generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChangesTech, new TimeFilter(), false)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedCsvResult = "# report type: Changes Report (technical)" +
            "# report generation date: 2026-05-20T10:00:36Z (UTC)" +
            "# device filter: TestMgt [TestDev]" +
            "# other filters: TestFilter" +
            "# report generator: Firewall Orchestrator - https://fwo.cactus.de/en" +
            "# data protection level: For internal use only#\"Rules\"" +
            "\"management-name\",\"change-time\",\"change-type\",\"rule-name\",\"source-zone\",\"source\",\"destination-zone\",\"destination\",\"service\",\"action\",\"track\",\"rule-enabled\",\"enforcing_device\",\"rule-uid\",\"rule-comment\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule added\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"1.2.3.4/32,127.0.0.1/32\",\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"1.2.3.4-1.2.3.5\",\"443/TCP\",\"accept\",\"none\",\"enabled\",\"\",\"uid1\",\"comment1\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule modified\",\"TestRule1\",\"\"\"srczn1\"\",\"\"srczn2\"\",\"\"srczn3\"\"\",\"127.0.0.1/32 deleted: 1.2.3.4/32 added: 2.3.4.5\",\"\"\"dstzn1\"\",\"\"dstzn2\"\",\"\"dstzn3\"\"\",\"1.2.3.4-1.2.3.5 added: 10.0.6.0/24\",\" deleted: 443/TCP added: not(443/TCP)\",\"accept\",\"none\",\"enabled\",\"\",\" deleted: uid1\",\" deleted: comment1 added: new comment\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule modified\",\"TestRule2\",\"\",\"not(TestUser1@1.2.3.4/32,TestUser1@127.0.0.1/32)\",\"\",\" deleted: not(TestUser2@1.2.3.4-1.2.3.5) added: TestUser2@1.2.3.4-1.2.3.5\",\" deleted: not(6666-7777/UDP) added: 6666-7777/UDP\",\"deny\",\"none\",\" deleted: enabled added: disabled\",\"\",\"uid2:123\",\"comment2\"" +
            "\"TestMgt\",\"05.04.2023 12:00:00\",\"Rule deleted\",\"TestRule2\",\"\",\"not(TestUser1@1.2.3.4/32,TestUser1@127.0.0.1/32)\",\"\",\"not(TestUser2@1.2.3.4-1.2.3.5)\",\"not(6666-7777/UDP)\",\"deny\",\"none\",\"enabled\",\"\",\"uid2:123\",\"comment2\"";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedCsvResult = RFC3339DateTimePattern().Replace(expectedCsvResult, UTCNOW);

            string csvExport = RemoveLinebreaks(reportChanges.ExportToCsv());
            csvExport = RFC3339DateTimePattern().Replace(csvExport, UTCNOW);

            ClassicAssert.AreEqual(expectedCsvResult, csvExport);
        }
        #endregion
        #region Json Tests
        [Test]
        public void RulesGenerateJson()
        {
            Log.WriteInfo("Test Log", "starting rules report json generation");
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.Rules, ConstructRuleReportRules(false));
            int id = reportRules.ReportData.ManagementData.First().Rulebases.First().Id;

            string expectedJsonResult = "[{\"id\": 0,\"uid\": \"\",\"name\": \"TestMgt\"," +
                                        "\"devices\": [{\"uid\": \"device-1\",\"id\": 1,\"name\": \"Mock Device 1\"," +
                                        "\"rulebase_links\": [{\"gw_id\": 0,\"from_rule_id\": null,\"rule\": null,\"rulebaseByFromRulebaseId\": null,\"from_rulebase_id\": null,\"rulebase\": null,\"link_type\": 0,\"stm_link_type\": null,\"is_initial\": true,\"is_global\": false,\"is_section\": false}]," +
                                        "\"changelog_rules\": null,\"rules_aggregate\": {\"aggregate\": {\"count\": 0}}," +
                                        "\"unusedRules_Count\": {\"aggregate\": {\"count\": 0}}}]," +
                                        "\"rulebases\": [{\"id\": " + id + ",\"name\": \"Mock Rulebase " + id + "\",\"changelog_rules\": null," +
                                        "\"rules_aggregate\": {\"aggregate\": {\"count\": 0}}," +
                                        "\"rules\": [" +
                                        "{\"rule_id\": 1,\"rule_uid\": \"uid1\",\"mgm_id\": 0,\"rule_num_numeric\": 1,\"rule_name\": \"TestRule1\",\"rule_comment\": \"comment1\",\"rule_disabled\": false," +
                                        "\"rule_services\": [{\"service\": {\"svc_id\": 1,\"svc_name\": \"TestService1\",\"svc_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_port\": 443,\"svc_port_end\": 443,\"svc_source_port\": null,\"svc_source_port_end\": null,\"svc_code\": \"\",\"svc_timeout\": null,\"svc_typ_id\": null,\"active\": false,\"svc_create\": 0,\"svc_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"service_type\": {\"name\": \"\"},\"svc_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_color_id\": null,\"stm_color\": null,\"ip_proto_id\": null,\"protocol_name\": {\"id\": 6,\"name\": \"TCP\"},\"svc_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_member_refs\": \"\",\"svcgrps\": [],\"svcgrp_flats\": [],\"svc_rpcnr\": null,\"flow_svcobj_id\": null,\"flow_svcobject\": null,\"flow_svcgrp_id\": null,\"flow_svcgroup\": null,\"flow_active\": false,\"removed\": null}}]," +
                                        "\"rule_svc_neg\": false,\"rule_svc\": \"\",\"rule_svc_refs\": \"\",\"rule_src_neg\": false,\"rule_src\": \"\",\"rule_src_refs\": \"\",\"rule_src_zone\": \"\",\"rule_from_zones\": [{\"zone\": {\"zone_id\": 0,\"zone_name\": \"srczn1\"}},{\"zone\": {\"zone_id\": 0,\"zone_name\": \"srczn2\"}},{\"zone\": {\"zone_id\": 0,\"zone_name\": \"srczn3\"}}]," +
                                        "\"rule_froms\": [" +
                                        "{\"object\": {\"obj_id\": 1,\"obj_name\": \"TestIp1\",\"obj_ip\": \"1.2.3.4/32\",\"obj_ip_end\": \"1.2.3.4/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0,\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"network\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\",\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},\"usr\": {\"user_id\": 0,\"user_uid\": \"\",\"user_name\": \"\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"\"},\"user_create\": 0,\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []}}," +
                                        "{\"object\": {\"obj_id\": 2,\"obj_name\": \"TestIp2\",\"obj_ip\": \"127.0.0.1/32\",\"obj_ip_end\": \"127.0.0.1/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0,\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"network\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\",\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},\"usr\": {\"user_id\": 0,\"user_uid\": \"\",\"user_name\": \"\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"\"},\"user_create\": 0,\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []}}]," +
                                        "\"rule_dst_neg\": false,\"rule_dst\": \"\",\"rule_dst_refs\": \"\",\"rule_dst_zone\": \"\",\"rule_to_zones\": [{\"zone\": {\"zone_id\": 0,\"zone_name\": \"dstzn1\"}},{\"zone\": {\"zone_id\": 0,\"zone_name\": \"dstzn2\"}},{\"zone\": {\"zone_id\": 0,\"zone_name\": \"dstzn3\"}}]," +
                                        "\"rule_tos\": [" +
                                        "{\"object\": {\"obj_id\": 3,\"obj_name\": \"TestIpRange\",\"obj_ip\": \"1.2.3.4/32\",\"obj_ip_end\": \"1.2.3.5/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0,\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"ip_range\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\",\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},\"usr\": {\"user_id\": 0,\"user_uid\": \"\",\"user_name\": \"\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"\"},\"user_create\": 0,\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []}}]," +
                                        "\"rule_action\": \"accept\",\"rule_track\": \"none\",\"section_header\": \"\"," +
                                        "\"rule_metadatum\": {\"rule_metadata_id\": 0,\"rule_created\": null,\"created_import\": null,\"removed\": null,\"removed_import\": null,\"rule_first_hit\": null,\"rule_last_hit\": \"2022-04-19T00:00:00Z\",\"rule_hits\": [],\"recertification\": [],\"recert_history\": [],\"rule_uid\": \"\",\"rules\": [],\"Recert\": false}," +
                                        "\"translate\": {\"rule_svc_neg\": false,\"rule_svc\": \"\",\"rule_services\": [],\"rule_src_neg\": false,\"rule_src\": \"\",\"rule_froms\": [],\"rule_dst_neg\": false,\"rule_dst\": \"\",\"rule_tos\": []}," +
                                        "\"owner_name\": \"\",\"owner_id\": null,\"matches\": \"\",\"rule_custom_fields\": \"\",\"rule_implied\": false,\"nat_rule\": false,\"access_rule\": true,\"rulebase_id\": 0,\"rule_enforced_on_gateways\": [],\"rule_installon\": null,\"rule_time\": null,\"rule_times\": [],\"violations\": [],\"rulebase\": {\"id\": 0,\"name\": \"\",\"uid\": \"\",\"mgm_id\": 0,\"is_global\": false,\"created\": 0,\"removed\": 0,\"rules\": []},\"uiuser\": null,\"rule\": null,\"ruleByXlateRule\": null,\"rule_owners\": [],\"xlate_rule\": null,\"flow_access_id\": null,\"flow_access\": null,\"removed\": null,\"ChangeID\": \"\",\"AdoITID\": \"\",\"Compliance\": 0,\"ViolationDetails\": \"\",\"DisplayOrderNumberString\": \"1.1\",\"DisplayOrderNumber\": 2,\"OrderNumber\": 1,\"Certified\": false,\"DeviceName\": \"\",\"RulebaseName\": \"\",\"DisregardedFroms\": [],\"DisregardedTos\": [],\"DisregardedServices\": [],\"ShowDisregarded\": false}," +
                                        "{\"rule_id\": 2,\"rule_uid\": \"uid2:123\",\"mgm_id\": 0,\"rule_num_numeric\": 2,\"rule_name\": \"TestRule2\",\"rule_comment\": \"comment2\",\"rule_disabled\": false," +
                                        "\"rule_services\": [{\"service\": {\"svc_id\": 2,\"svc_name\": \"TestService2\",\"svc_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_port\": 6666,\"svc_port_end\": 7777,\"svc_source_port\": null,\"svc_source_port_end\": null,\"svc_code\": \"\",\"svc_timeout\": null,\"svc_typ_id\": null,\"active\": false,\"svc_create\": 0,\"svc_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"service_type\": {\"name\": \"\"},\"svc_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_color_id\": null,\"stm_color\": null,\"ip_proto_id\": null,\"protocol_name\": {\"id\": 17,\"name\": \"UDP\"},\"svc_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_member_refs\": \"\",\"svcgrps\": [],\"svcgrp_flats\": [],\"svc_rpcnr\": null,\"flow_svcobj_id\": null,\"flow_svcobject\": null,\"flow_svcgrp_id\": null,\"flow_svcgroup\": null,\"flow_active\": false,\"removed\": null}}]," +
                                        "\"rule_svc_neg\": true,\"rule_svc\": \"\",\"rule_svc_refs\": \"\",\"rule_src_neg\": true,\"rule_src\": \"\",\"rule_src_refs\": \"\",\"rule_src_zone\": \"\",\"rule_from_zones\": []," +
                                        "\"rule_froms\": [" +
                                        "{\"object\": {\"obj_id\": 1,\"obj_name\": \"TestIp1\",\"obj_ip\": \"1.2.3.4/32\",\"obj_ip_end\": \"1.2.3.4/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0,\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"network\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\",\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},\"usr\": {\"user_id\": 1,\"user_uid\": \"\",\"user_name\": \"TestUser1\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"\"},\"user_create\": 0,\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []}}," +
                                        "{\"object\": {\"obj_id\": 2,\"obj_name\": \"TestIp2\",\"obj_ip\": \"127.0.0.1/32\",\"obj_ip_end\": \"127.0.0.1/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0,\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"network\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\",\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},\"usr\": {\"user_id\": 1,\"user_uid\": \"\",\"user_name\": \"TestUser1\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"\"},\"user_create\": 0,\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []}}]," +
                                        "\"rule_dst_neg\": true,\"rule_dst\": \"\",\"rule_dst_refs\": \"\",\"rule_dst_zone\": \"\",\"rule_to_zones\": []," +
                                        "\"rule_tos\": [" +
                                        "{\"object\": {\"obj_id\": 3,\"obj_name\": \"TestIpRange\",\"obj_ip\": \"1.2.3.4/32\",\"obj_ip_end\": \"1.2.3.5/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0,\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"ip_range\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\",\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},\"usr\": {\"user_id\": 2,\"user_uid\": \"\",\"user_name\": \"TestUser2\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"group\"},\"user_create\": 0,\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []}}]," +
                                        "\"rule_action\": \"deny\",\"rule_track\": \"none\",\"section_header\": \"\"," +
                                        "\"rule_metadatum\": {\"rule_metadata_id\": 0,\"rule_created\": null,\"created_import\": null,\"removed\": null,\"removed_import\": null,\"rule_first_hit\": null,\"rule_last_hit\": null,\"rule_hits\": [],\"recertification\": [],\"recert_history\": [],\"rule_uid\": \"\",\"rules\": [],\"Recert\": false}," +
                                        "\"translate\": {\"rule_svc_neg\": false,\"rule_svc\": \"\",\"rule_services\": [],\"rule_src_neg\": false,\"rule_src\": \"\",\"rule_froms\": [],\"rule_dst_neg\": false,\"rule_dst\": \"\",\"rule_tos\": []}," +
                                        "\"owner_name\": \"\",\"owner_id\": null,\"matches\": \"\",\"rule_custom_fields\": \"\",\"rule_implied\": false,\"nat_rule\": false,\"access_rule\": true,\"rulebase_id\": 0,\"rule_enforced_on_gateways\": [],\"rule_installon\": null,\"rule_time\": null,\"rule_times\": [],\"violations\": [],\"rulebase\": {\"id\": 0,\"name\": \"\",\"uid\": \"\",\"mgm_id\": 0,\"is_global\": false,\"created\": 0,\"removed\": 0,\"rules\": []},\"uiuser\": null,\"rule\": null,\"ruleByXlateRule\": null,\"rule_owners\": [],\"xlate_rule\": null,\"flow_access_id\": null,\"flow_access\": null,\"removed\": null,\"ChangeID\": \"\",\"AdoITID\": \"\",\"Compliance\": 0,\"ViolationDetails\": \"\",\"DisplayOrderNumberString\": \"1.2\",\"DisplayOrderNumber\": 3,\"OrderNumber\": 2,\"Certified\": false,\"DeviceName\": \"\",\"RulebaseName\": \"\",\"DisregardedFroms\": [],\"DisregardedTos\": [],\"DisregardedServices\": [],\"ShowDisregarded\": false}]}]," +
                                        "\"changelog_rules\": null,\"changelog_objects\": null,\"changelog_services\": null,\"changelog_users\": null,\"import\": {\"aggregate\": {\"max\": {\"id\": null}}},\"import_controls\": [],\"RelevantImportId\": null,\"is_super_manager\": false,\"multi_device_manager_id\": null,\"management\": null,\"managementByMultiDeviceManagerId\": [],\"networkObjects\": [],\"serviceObjects\": [],\"userObjects\": [],\"zoneObjects\": []," +
                                        "\"reportNetworkObjects\": [{\"obj_id\": 1,\"obj_name\": \"TestIp1\",\"obj_ip\": \"1.2.3.4/32\",\"obj_ip_end\": \"1.2.3.4/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0," +
                                        "\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"network\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\"," +
                                        "\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},{\"obj_id\": 2,\"obj_name\": \"TestIp2\",\"obj_ip\": \"127.0.0.1/32\",\"obj_ip_end\": \"127.0.0.1/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0," +
                                        "\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"network\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\",\"objgrps\": []," +
                                        "\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null},{\"obj_id\": 3,\"obj_name\": \"TestIpRange\",\"obj_ip\": \"1.2.3.4/32\",\"obj_ip_end\": \"1.2.3.5/32\",\"obj_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"zone\": null,\"active\": false,\"obj_create\": 0," +
                                        "\"obj_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"type\": {\"id\": 0,\"name\": \"ip_range\"},\"obj_color\": null,\"obj_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"obj_member_refs\": \"\"," +
                                        "\"objgrps\": [],\"objgrp_flats\": [],\"flow_nwobj_id\": null,\"flow_nwobject\": null,\"flow_nwgrp_id\": null,\"flow_nwgroup\": null,\"flow_active\": false,\"removed\": null}],\"reportServiceObjects\": [{\"svc_id\": 1,\"svc_name\": \"TestService1\",\"svc_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_port\": 443,\"svc_port_end\": 443,\"svc_source_port\": null,\"svc_source_port_end\": null," +
                                        "\"svc_code\": \"\",\"svc_timeout\": null,\"svc_typ_id\": null,\"active\": false,\"svc_create\": 0,\"svc_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"service_type\": {\"name\": \"\"},\"svc_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\"," +
                                        "\"svc_color_id\": null,\"stm_color\": null,\"ip_proto_id\": null,\"protocol_name\": {\"id\": 6,\"name\": \"TCP\"},\"svc_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_member_refs\": \"\",\"svcgrps\": [],\"svcgrp_flats\": []," +
                                        "\"svc_rpcnr\": null,\"flow_svcobj_id\": null,\"flow_svcobject\": null,\"flow_svcgrp_id\": null,\"flow_svcgroup\": null,\"flow_active\": false,\"removed\": null},{\"svc_id\": 2,\"svc_name\": \"TestService2\",\"svc_uid\": \"019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_port\": 6666,\"svc_port_end\": 7777,\"svc_source_port\": null,\"svc_source_port_end\": null,\"svc_code\": \"\"," +
                                        "\"svc_timeout\": null,\"svc_typ_id\": null,\"active\": false,\"svc_create\": 0,\"svc_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"service_type\": {\"name\": \"\"},\"svc_comment\": \"Comment-019e44c0-4816-7c9a-9b94-5417d3cbb15f\"," +
                                        "\"svc_color_id\": null,\"stm_color\": null,\"ip_proto_id\": null,\"protocol_name\": {\"id\": 17,\"name\": \"UDP\"},\"svc_member_names\": \"Member-019e44c0-4816-7c9a-9b94-5417d3cbb15f\",\"svc_member_refs\": \"\",\"svcgrps\": [],\"svcgrp_flats\": [],\"svc_rpcnr\": null,\"flow_svcobj_id\": null,\"flow_svcobject\": null,\"flow_svcgrp_id\": null,\"flow_svcgroup\": null,\"flow_active\": false,\"removed\": null}]," +
                                        "\"reportUserObjects\": [{\"user_id\": 1,\"user_uid\": \"\",\"user_name\": \"TestUser1\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"\"},\"user_create\": 0," +
                                        "\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"},\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []},{\"user_id\": 2,\"user_uid\": \"\"," +
                                        "\"user_name\": \"TestUser2\",\"user_comment\": \"\",\"user_lastname\": \"\",\"user_firstname\": \"\",\"usr_typ_id\": 0,\"type\": {\"usr_typ_name\": \"group\"},\"user_create\": 0,\"user_create_time\": {\"time\": \"0001-01-01T00:00:00\"}," +
                                        "\"user_member_names\": \"\",\"user_member_refs\": \"\",\"usergrps\": [],\"usergrp_flats\": []}],\"ReportedRuleIds\": [1,2],\"ReportedNetworkServiceIds\": [],\"objects_aggregate\": {\"aggregate\": {\"count\": 0}}," +
                                        "\"services_aggregate\": {\"aggregate\": {\"count\": 0}},\"usrs_aggregate\": {\"aggregate\": {\"count\": 0}},\"rules_aggregate\": {\"aggregate\": {\"count\": 0}},\"unusedRules_Count\": {\"aggregate\": {\"count\": 0}},\"Ignore\": false}]";

            expectedJsonResult = GuidRegexPattern().Replace(expectedJsonResult, StaticUid);

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportRules.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }

        [Test]
        public void ResolvedRulesGenerateJson()
        {
            Log.WriteInfo("Test Log", "starting resolved rules report json generation");
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.ResolvedRules, ConstructRuleReportRules(true));

            string expectedJsonResult =
            "{\"report type\": \"Rules Report (resolved)\",\"report generation date\": \"2026-05-20T10:00:36Z (UTC)\"," +
            "\"date of configuration shown\": \"2023-04-20T15:50:04Z (UTC)\",\"device filter\": \"TestMgt [Mock Device 1]\",\"other filters\": \"TestFilter\"," +
            "\"report generator\": \"Firewall Orchestrator - https://fwo.cactus.de/en\",\"data protection level\": \"For internal use only\"," +
            "\"managements\": [{\"TestMgt\": {\"gateways\": [{\"Mock Device 1\": {" +
            "\"rules\": [{\"header type\": \"layer\",\"number\": \"1\",\"section header\": \"Mock Rulebase 1\"},{\"number\": 1,\"display number\": \"1.1\",\"name\": \"TestRule1\",\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false," +
            "\"source\": [\"TestIp1 (1.2.3.4/32)\",\"TestIp2 (127.0.0.1/32)\"],\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false," +
            "\"destination\": [\"TestIpRange (1.2.3.4-1.2.3.5)\"],\"service negated\": false," +
            "\"service\": [\"TestService1 (443/TCP)\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"rule uid\": \"uid1\",\"comment\": \"comment1\"}," +
            "{\"number\": 2,\"display number\": \"1.2\",\"name\": \"TestRule2\",\"source zones\": [],\"source negated\": true," +
            "\"source\": [\"TestUser1@TestIp1 (1.2.3.4/32)\",\"TestUser1@TestIp2 (127.0.0.1/32)\"],\"destination zones\": [],\"destination negated\": true," +
            "\"destination\": [\"TestUser2@TestIpRange (1.2.3.4-1.2.3.5)\"],\"service negated\": true," +
            "\"service\": [\"TestService2 (6666-7777/UDP)\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": false,\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}]}}]}}]}";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportRules.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }

        [Test]
        public void ResolvedRulesGenerateJsonWithoutRules()
        {
            Log.WriteInfo("Test Log", "starting resolved rules report json generation");
            ReportRules reportRules = ConstructReportRulesWithoutRules(query, userConfig, ReportType.ResolvedRules);

            string expectedJsonResult =
            "{\"report type\": \"Rules Report (resolved)\",\"report generation date\": \"2026-05-20T10:00:36Z (UTC)\"," +
            "\"date of configuration shown\": \"2023-04-20T15:50:04Z (UTC)\",\"device filter\": \"TestMgt [Mock Device 1]\",\"other filters\": \"TestFilter\"," +
            "\"report generator\": \"Firewall Orchestrator - https://fwo.cactus.de/en\",\"data protection level\": \"For internal use only\"," +
            "\"managements\": [{\"TestMgt\": {\"gateways\": [{\"Mock Device 1\": {" +
            "\"rules\": []}}]}}]}";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportRules.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }

        [Test]
        public void ResolvedRulesTechGenerateJson()
        {
            Log.WriteInfo("Test Log", "starting resolved rules report tech json generation");
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.ResolvedRulesTech, ConstructRuleReportRules(true));

            string expectedJsonResult =
            "{\"report type\": \"Rules Report (technical)\",\"report generation date\": \"2026-05-20T10:00:36Z (UTC)\"," +
            "\"date of configuration shown\": \"2023-04-20T15:50:04Z (UTC)\"," +
            "\"device filter\": \"TestMgt [Mock Device 1]\",\"other filters\": \"TestFilter\"," +
            "\"report generator\": \"Firewall Orchestrator - https://fwo.cactus.de/en\",\"data protection level\": \"For internal use only\"," +
            "\"managements\": [{\"TestMgt\": {\"gateways\": [{\"Mock Device 1\": {" +
            "\"rules\": [{\"header type\": \"layer\",\"number\": \"1\",\"section header\": \"Mock Rulebase 1\"},{\"number\": 1,\"display number\": \"1.1\",\"name\": \"TestRule1\",\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false," +
            "\"source\": [\"1.2.3.4/32\",\"127.0.0.1/32\"],\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false," +
            "\"destination\": [\"1.2.3.4-1.2.3.5\"],\"service negated\": false," +
            "\"service\": [\"443/TCP\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"rule uid\": \"uid1\",\"comment\": \"comment1\"}," +
            "{\"number\": 2,\"display number\": \"1.2\",\"name\": \"TestRule2\",\"source zones\": [],\"source negated\": true," +
            "\"source\": [\"TestUser1@1.2.3.4/32\",\"TestUser1@127.0.0.1/32\"],\"destination zones\": []," +
            "\"destination negated\": true,\"destination\": [\"TestUser2@1.2.3.4-1.2.3.5\"],\"service negated\": true," +
            "\"service\": [\"6666-7777/UDP\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": false,\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}]}}]}}]}";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportRules.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }

        [Test]
        public void ChangesGenerateJson()
        {
            Log.WriteInfo("Test Log", "starting changes report json generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.Changes, new TimeFilter(), false)
            {
                ReportData = ConstructChangeReport(false)
            };

            string expectedJsonResult =
            "{\"report type\": \"Changes Report\",\"report generation date\": \"2026-05-20T10:00:36Z (UTC)\",\"device filter\": \"TestMgt [TestDev]\",\"other filters\": \"TestFilter\",\"report generator\": \"Firewall Orchestrator - https://fwo.cactus.de/en\",\"data protection level\": \"For internal use only\"," +
            "\"managements\": [{\"TestMgt\": {\"rule changes\": [" +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule added\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": []," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": []," +
            "\"service negated\": false,\"service\": [],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid1\",\"comment\": \"comment1\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": []," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": []," +
            "\"service negated\": \"deleted: false, added: true\",\"service\": [],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"EnforcingGateways\": [],\"rule uid\": \"deleted: uid1\",\"comment\": \"deleted: comment1, added: new comment\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": []," +
            "\"destination zones\": [],\"destination negated\": \"deleted: true, added: false\",\"destination\": []," +
            "\"service negated\": \"deleted: true, added: false\",\"service\": [],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": \"deleted: false, added: true\",\"EnforcingGateways\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule deleted\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": []," +
            "\"destination zones\": [],\"destination negated\": true,\"destination\": []," +
            "\"service negated\": true,\"service\": [],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}]}}]}";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportChanges.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }

        [Test]
        public void ResolvedChangesGenerateJson()
        {
            Log.WriteInfo("Test Log", "starting resolved changes report json generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChanges, new TimeFilter(), false)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedJsonResult =
            "{\"report type\": \"Changes Report (resolved)\",\"report generation date\": \"2026-05-20T10:00:36Z (UTC)\",\"device filter\": \"TestMgt [TestDev]\",\"other filters\": \"TestFilter\",\"report generator\": \"Firewall Orchestrator - https://fwo.cactus.de/en\",\"data protection level\": \"For internal use only\"," +
            "\"managements\": [{\"TestMgt\": {\"rule changes\": [" +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule added\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": [\"TestIp1 (1.2.3.4/32)\",\"TestIp2 (127.0.0.1/32)\"]," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": [\"TestIpRange (1.2.3.4-1.2.3.5)\"]," +
            "\"service negated\": false,\"service\": [\"TestService1 (443/TCP)\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid1\",\"comment\": \"comment1\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": [\"TestIp2 (127.0.0.1/32)\",\"deleted: TestIp1 (1.2.3.4/32)\",\"added: TestIp1Changed (2.3.4.5)\"]," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": [\"TestIpRange (1.2.3.4-1.2.3.5)\",\"added: TestIpNew (10.0.6.0/24)\"]," +
            "\"service negated\": \"deleted: false, added: true\",\"service\": [\"TestService1 (443/TCP)\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"EnforcingGateways\": [],\"rule uid\": \"deleted: uid1\",\"comment\": \"deleted: comment1, added: new comment\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": [\"TestUser1@TestIp1 (1.2.3.4/32)\",\"TestUser1@TestIp2 (127.0.0.1/32)\"]," +
            "\"destination zones\": [],\"destination negated\": \"deleted: true, added: false\",\"destination\": [\"TestUser2@TestIpRange (1.2.3.4-1.2.3.5)\"]," +
            "\"service negated\": \"deleted: true, added: false\",\"service\": [\"TestService2 (6666-7777/UDP)\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": \"deleted: false, added: true\",\"EnforcingGateways\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule deleted\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": [\"TestUser1@TestIp1 (1.2.3.4/32)\",\"TestUser1@TestIp2 (127.0.0.1/32)\"]," +
            "\"destination zones\": [],\"destination negated\": true,\"destination\": [\"TestUser2@TestIpRange (1.2.3.4-1.2.3.5)\"]," +
            "\"service negated\": true,\"service\": [\"TestService2 (6666-7777/UDP)\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}]}}]}";
            // Log.WriteInfo("Test Log", removeLinebreaks((removeGenDate(reportChanges.ExportToJson(), false, true))));

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportChanges.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }

        [Test]
        public void ResolvedChangesTechGenerateJson()
        {
            Log.WriteInfo("Test Log", "starting resolved changes report json generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChangesTech, new TimeFilter(), false)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedJsonResult =
            "{\"report type\": \"Changes Report (technical)\",\"report generation date\": \"2026-05-20T10:00:36Z (UTC)\",\"device filter\": \"TestMgt [TestDev]\",\"other filters\": \"TestFilter\",\"report generator\": \"Firewall Orchestrator - https://fwo.cactus.de/en\",\"data protection level\": \"For internal use only\"," +
            "\"managements\": [{\"TestMgt\": {\"rule changes\": [" +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule added\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": [\"1.2.3.4/32\",\"127.0.0.1/32\"]," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": [\"1.2.3.4-1.2.3.5\"]," +
            "\"service negated\": false,\"service\": [\"443/TCP\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid1\",\"comment\": \"comment1\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": [\"127.0.0.1/32\",\"deleted: 1.2.3.4/32\",\"added: 2.3.4.5\"]," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": [\"1.2.3.4-1.2.3.5\",\"added: 10.0.6.0/24\"]," +
            "\"service negated\": \"deleted: false, added: true\",\"service\": [\"443/TCP\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"EnforcingGateways\": [],\"rule uid\": \"deleted: uid1\",\"comment\": \"deleted: comment1, added: new comment\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": [\"TestUser1@1.2.3.4/32\",\"TestUser1@127.0.0.1/32\"]," +
            "\"destination zones\": [],\"destination negated\": \"deleted: true, added: false\",\"destination\": [\"TestUser2@1.2.3.4-1.2.3.5\"]," +
            "\"service negated\": \"deleted: true, added: false\",\"service\": [\"6666-7777/UDP\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": \"deleted: false, added: true\",\"EnforcingGateways\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule deleted\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": [\"TestUser1@1.2.3.4/32\",\"TestUser1@127.0.0.1/32\"]," +
            "\"destination zones\": [],\"destination negated\": true,\"destination\": [\"TestUser2@1.2.3.4-1.2.3.5\"]," +
            "\"service negated\": true,\"service\": [\"6666-7777/UDP\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}]}}]}";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportChanges.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }
        [Test]
        public void ResolvedChangesTechGenerateJsonIncludeObjects()
        {
            Log.WriteInfo("Test Log", "starting resolved changes report json generation");
            ReportChanges reportChanges = new(query, userConfig, ReportType.ResolvedChangesTech, new TimeFilter(), true)
            {
                ReportData = ConstructChangeReport(true)
            };

            string expectedMemberNamesJson = $"[\\\"Member-{StaticUid}\\\"]";
            string expectedObjectComment = $"Comment-{StaticUid}";
            string expectedJsonResult =
            "{\"report type\": \"Changes Report (technical)\",\"report generation date\": \"2026-05-20T10:00:36Z (UTC)\",\"device filter\": \"TestMgt [TestDev]\",\"other filters\": \"TestFilter\",\"report generator\": \"Firewall Orchestrator - https://fwo.cactus.de/en\",\"data protection level\": \"For internal use only\"," +
            "\"managements\": [{\"TestMgt\": {\"rule changes\": [" +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule added\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": [\"1.2.3.4/32\",\"127.0.0.1/32\"]," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": [\"1.2.3.4-1.2.3.5\"]," +
            "\"service negated\": false,\"service\": [\"443/TCP\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid1\",\"comment\": \"comment1\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule1\"," +
            "\"source zones\": [\"srczn1\",\"srczn2\",\"srczn3\"],\"source negated\": false,\"source\": [\"127.0.0.1/32\",\"deleted: 1.2.3.4/32\",\"added: 2.3.4.5\"]," +
            "\"destination zones\": [\"dstzn1\",\"dstzn2\",\"dstzn3\"],\"destination negated\": false,\"destination\": [\"1.2.3.4-1.2.3.5\",\"added: 10.0.6.0/24\"]," +
            "\"service negated\": \"deleted: false, added: true\",\"service\": [\"443/TCP\"],\"action\": \"accept\",\"tracking\": \"none\",\"disabled\": false,\"EnforcingGateways\": [],\"rule uid\": \"deleted: uid1\",\"comment\": \"deleted: comment1, added: new comment\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule modified\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": [\"TestUser1@1.2.3.4/32\",\"TestUser1@127.0.0.1/32\"]," +
            "\"destination zones\": [],\"destination negated\": \"deleted: true, added: false\",\"destination\": [\"TestUser2@1.2.3.4-1.2.3.5\"]," +
            "\"service negated\": \"deleted: true, added: false\",\"service\": [\"6666-7777/UDP\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": \"deleted: false, added: true\",\"EnforcingGateways\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}," +
            "{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"Rule deleted\",\"name\": \"TestRule2\"," +
            "\"source zones\": [],\"source negated\": true,\"source\": [\"TestUser1@1.2.3.4/32\",\"TestUser1@127.0.0.1/32\"]," +
            "\"destination zones\": [],\"destination negated\": true,\"destination\": [\"TestUser2@1.2.3.4-1.2.3.5\"]," +
            "\"service negated\": true,\"service\": [\"6666-7777/UDP\"],\"action\": \"deny\",\"tracking\": \"none\",\"disabled\": false,\"Enforcing Gateway\": [],\"rule uid\": \"uid2:123\",\"comment\": \"comment2\"}]," +
            "\"Network Object changes\": [{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"network_object_added\",\"name\": \"TestIp1\",\"ObjectType\": \"network\",\"Object Type\": \" (1.2.3.4)\"," +
            "\"Member Names\": \"" + expectedMemberNamesJson + "\",\"rule uid\": \"" + StaticUid + "\",\"comment\": \"" + expectedObjectComment + "\"},{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"network_object_modified\",\"name\": \"deleted: TestIp1, added: TestIp1Changed\"," +
            "\"ObjectType\": \"deleted: network, added: host\",\"Object Type\": \"deleted:  (1.2.3.4), added:  (2.3.4.5)\",\"Member Names\": \"" + expectedMemberNamesJson + "\",\"rule uid\": \"" + StaticUid + "\",\"comment\": \"" + expectedObjectComment + "\"},{\"change time\": \"05.04.2023 12:00:00\"," +
            "\"change action\": \"network_object_deleted\",\"name\": \"TestIp2\",\"ObjectType\": \"network\",\"Object Type\": \" (127.0.0.1)\",\"Member Names\": \"" + expectedMemberNamesJson + "\",\"rule uid\": \"" + StaticUid + "\",\"comment\": \"" + expectedObjectComment + "\"}]," +
            "\"Service Object changes\": [{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"service_added\",\"name\": \"TestService1\",\"ObjectType\": \"\",\"Protocol\": \"TCP\",\"Port\": \" (443)\",\"Member Names\": \"" + expectedMemberNamesJson + "\"," +
            "\"rule uid\": \"" + StaticUid + "\",\"comment\": \"" + expectedObjectComment + "\"},{\"change time\": \"05.04.2023 12:00:00\",\"change action\": \"service_modified\",\"name\": \"deleted: TestService1, added: TestService2\",\"ObjectType\": \"\"," +
            "\"Protocol\": \"deleted: TCP, added: UDP\",\"Port\": \"deleted:  (443), added:  (6666-7777)\",\"Member Names\": \"" + expectedMemberNamesJson + "\",\"rule uid\": \"" + StaticUid + "\",\"comment\": \"" + expectedObjectComment + "\"},{\"change time\": \"05.04.2023 12:00:00\"," +
            "\"change action\": \"service_deleted\",\"name\": \"TestService1\",\"ObjectType\": \"\",\"Protocol\": \"TCP\",\"Port\": \" (443)\",\"Member Names\": \"" + expectedMemberNamesJson + "\",\"rule uid\": \"" + StaticUid + "\",\"comment\": \"" + expectedObjectComment + "\"}]}}]}";

            string UTCNOW = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
            expectedJsonResult = RFC3339DateTimePattern().Replace(expectedJsonResult, UTCNOW);

            string jsonExport = RemoveLinebreaks(reportChanges.ExportToJson());
            jsonExport = RFC3339DateTimePattern().Replace(jsonExport, UTCNOW);

            ClassicAssert.AreEqual(expectedJsonResult, jsonExport);
        }

        #endregion
        private static NetworkLocation[] InitFroms(bool resolved, bool user = false)
        {
            if (resolved)
            {
                return [ new NetworkLocation(user ? TestUser1 : new NetworkUser(), new NetworkObject(){
                    Type = new NetworkObjectType() { Name = ObjectType.Group },
                    ObjectGroupFlats =
                    [
                        new(){ Object = TestIp1 },
                        new(){ Object = TestIp2 }
                    ]
                })];
            }
            else
            {
                return
                [
                    new(user ? TestUser1 : new NetworkUser(), TestIp1),
                    new(user ? TestUser1 : new NetworkUser(), TestIp2)
                ];
            }
        }

        private static NetworkLocation[] InitTos(bool resolved, bool user = false)
        {
            if (resolved)
            {
                return [ new NetworkLocation(user ? TestUser2 : new NetworkUser(), new NetworkObject(){
                    Type = new NetworkObjectType() { Name = ObjectType.Group },
                    ObjectGroupFlats =
                    [
                        new(){ Object = TestIpRange }
                    ]
                })];
            }
            else
            {
                return
                [
                    new(user ? TestUser2 : new NetworkUser(), TestIpRange),
                ];
            }
        }

        private static ServiceWrapper[] InitServices(NetworkService service, bool resolved)
        {
            if (resolved)
            {
                return [new ServiceWrapper(){ Content = new NetworkService(){
                    Type = new NetworkServiceType() { Name = ServiceType.Group },
                    ServiceGroupFlats =
                    [
                        new GroupFlat<NetworkService>(){ Object = service }
                    ]
                } }];
            }
            else
            {
                return
                [
                    new(){ Content = service },
                ];
            }
        }

        private static Rule InitRule1(bool resolved)
        {
            var srcZoneNames = new[] { "srczn1", "srczn2", "srczn3" };
            var dstZoneNames = new[] { "dstzn1", "dstzn2", "dstzn3" };


            return new Rule()
            {
                Id = 1,
                Name = "TestRule1",
                Action = "accept",
                Comment = "comment1",
                Disabled = false,
                RuleNumNumeric = 1,
                OrderNumber = 1,
                DisplayOrderNumber = 1,
                Track = "none",
                Uid = "uid1",
                RuleFromZones = srcZoneNames.Select(name => new ZoneWrapper { Content = new FirewallZone { Name = name } }).ToArray(),
                SourceNegated = false,
                Froms = InitFroms(resolved),
                RuleToZones = dstZoneNames.Select(name => new ZoneWrapper { Content = new FirewallZone { Name = name } }).ToArray(),
                DestinationNegated = false,
                Tos = InitTos(resolved),
                ServiceNegated = false,
                Services = InitServices(TestService1, resolved),
                Metadata = new RuleMetadata() { LastHit = new DateTime(2022, 04, 19) },
                RemovedImport = new ImportControl { StartTime = new DateTime(2023, 04, 05) }
            };
        }

        private static Rule InitRule2(bool resolved)
        {
            return new Rule()
            {
                Id = 2,
                Name = "TestRule2",
                Action = "deny",
                Comment = "comment2",
                Disabled = false,
                RuleNumNumeric = 2,
                OrderNumber = 2,
                DisplayOrderNumber = 2,
                Track = "none",
                Uid = "uid2:123",
                SourceNegated = true,
                Froms = InitFroms(resolved, true),
                DestinationNegated = true,
                Tos = InitTos(resolved, true),
                ServiceNegated = true,
                Services = InitServices(TestService2, resolved),
                RemovedImport = new ImportControl { StartTime = new DateTime(2023, 04, 05) }
            };
        }

        /// <summary>
        /// Every column of the object, service and user tables of a rules report holds a value the
        /// importer stored, so each of them is parameterized with markup here and the export is checked
        /// for elements that markup would have created (SEC-10).
        /// </summary>
        [Test]
        public void RulesGenerateHtml_KeepsImportedObjectFieldsInert()
        {
            const string kPayload = "<img src=\"http://attacker.example/pixel\">";
            NetworkObject injectedObject = new()
            {
                Id = 90,
                Name = kPayload,
                IP = "10.9.9.9/32",
                IpEnd = "10.9.9.9/32",
                Type = new NetworkObjectType() { Name = ObjectType.Network },
                Uid = kPayload,
                Comment = kPayload,
                MemberNames = $"{kPayload}|{kPayload}"
            };
            NetworkService injectedService = new()
            {
                Id = 91,
                Name = kPayload,
                DestinationPort = 443,
                DestinationPortEnd = 443,
                Type = new NetworkServiceType() { Name = "" },
                Uid = kPayload,
                Comment = kPayload,
                MemberNames = $"{kPayload}|{kPayload}"
            };
            NetworkUser injectedUser = new()
            {
                Id = 92,
                Name = kPayload,
                Uid = kPayload,
                Comment = kPayload,
                MemberNames = $"{kPayload}|{kPayload}"
            };

            MockReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.Rules, ConstructRuleReportRules(false));
            ManagementReport managementData = reportRules.ReportData.ManagementData.First();
            managementData.ReportObjects = [injectedObject];
            managementData.ReportServices = [injectedService];
            managementData.ReportUsers = [injectedUser];

            string reportHtml = reportRules.ExportToHtml();
            using IDocument document = BrowsingContext.New(Configuration.Default)
                .OpenAsync(request => request.Content(reportHtml)).GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(document.QuerySelectorAll("img"), Is.Empty, "an imported value created an <img> element");
                Assert.That(document.QuerySelectorAll("script"), Is.Empty, "an imported value created a <script> element");
                Assert.That(reportHtml, Does.Not.Contain(kPayload), "an imported value reached the document unencoded");
                Assert.That(document.Body!.TextContent, Does.Contain(kPayload), "the value is no longer shown as text");
            });
        }

        /// <summary>
        /// In management rulebases view each start rulebase is rendered as rule tree; a rulebase listed completely in an earlier
        /// tree only appears as a row linking to that tree. The report header lists the rule trees as rulebases, not as devices.
        /// </summary>
        [Test]
        public void RulesGenerateHtml_ManagementRulebaseView_LinksReferenceToListingRuleTree()
        {
            DynGraphqlQuery managementViewQuery = new("TestFilter") { ReportTimeString = "2023-04-20T17:50:04", ManagementRulebaseView = true };
            MockReportRules reportRules = ConstructReportRules(managementViewQuery, userConfig, ReportType.Rules, ConstructRuleReportRules(false));
            ManagementReport managementData = reportRules.ReportData.ManagementData.Single();
            RulebaseReport rulebase = managementData.Rulebases.Single();
            Dictionary<int, int> references = new() { [rulebase.Id] = -1 };
            managementData.Devices =
            [
                CreateRuleTree(-1, "Start A", rulebase.Id, []),
                CreateRuleTree(-2, "Start B", rulebase.Id, references)
            ];
            reportRules.TryBuildMockRuleTree();
            string anchorId = DeviceReportExtensions.GetRuleTreeAnchorId(managementData.Id, -1);

            string reportHtml = reportRules.ExportToHtml();

            Assert.That(Regex.Count(reportHtml, Regex.Escape($"id=\"{anchorId}\"")), Is.EqualTo(1));
            Assert.That(reportHtml, Does.Contain($"<a href=\"#{anchorId}\">Start A</a>"));
            Assert.That(TestRule1Pattern().Count(reportHtml), Is.EqualTo(1));
            Assert.That(reportHtml, Does.Contain("<p>Rulebases: TestMgt [Start A, Start B]</p>"));
            Assert.That(reportHtml, Does.Not.Contain("<p>Devices: "));
            Assert.That(reportRules.DisplayReportHeaderCsv(), Does.Contain("# rulebase filter: TestMgt [Start A Start B]"));
            Assert.That(reportRules.DisplayReportHeaderJson(), Does.Contain("\"rulebase filter\": \"TestMgt [Start A Start B]\","));
        }

        [Test]
        public void RulesGenerateHtml_ManagementRulebaseView_ReferenceRowSpansTheLabelColumns()
        {
            DynGraphqlQuery managementViewQuery = new("TestFilter") { ReportTimeString = "2023-04-20T17:50:04", ManagementRulebaseView = true };
            Rule[] rules = ConstructRuleReportRules(false);
            rules[0].SourceLabels = LabelledSource;
            MockReportRules reportRules = ConstructReportRules(managementViewQuery, userConfig, ReportType.Rules, rules);
            ManagementReport managementData = reportRules.ReportData.ManagementData.Single();
            RulebaseReport rulebase = managementData.Rulebases.Single();
            managementData.Devices =
            [
                CreateRuleTree(-1, "Start A", rulebase.Id, []),
                CreateRuleTree(-2, "Start B", rulebase.Id, new Dictionary<int, int> { [rulebase.Id] = -1 })
            ];
            reportRules.TryBuildMockRuleTree();

            string reportHtml = reportRules.ExportToHtml();

            Assert.That(reportHtml, Does.Contain("<tr><td colspan=\"15\"><b>"));
        }

        [Test]
        public void RulesGenerateHtml_RendersLayersSectionsAndInlineRules()
        {
            MockReportRules reportRules = ConstructStructuredReportRules(ReportType.Rules);

            string reportHtml = RemoveLinebreaks(reportRules.ExportToHtml());

            string[] expectedInOrder =
            [
                "<tr><td>1</td><td class=\"bg-gray\" colspan=\"12\"><b>Layer A</b></td></tr>",
                "<td>1.1</td><td>Mock Rule 1</td>",
                "<tr><td></td><td class=\"bg-gray\" colspan=\"12\"><b>Section S</b></td></tr>",
                "<td>1.2</td><td>Mock Rule 2</td>",
                "<td>1.2.1</td><td>Mock Rule 3</td>",
                "<tr><td></td><td class=\"bg-gray\" colspan=\"12\"><b>Empty Section</b></td></tr>",
                "<tr><td>2</td><td class=\"bg-gray\" colspan=\"12\"><b>Layer B</b></td></tr>",
                "<td>2.1</td><td>Mock Rule 4</td>"
            ];
            int lastIndex = -1;
            foreach (string expected in expectedInOrder)
            {
                int index = reportHtml.IndexOf(expected, StringComparison.Ordinal);
                Assert.That(index, Is.GreaterThan(lastIndex), $"missing or out of order: {expected}");
                lastIndex = index;
            }
        }

        [Test]
        public void RulesGenerateHtml_EncodesHeaderText()
        {
            const string kPayload = "<img src=x>";
            MockReportRules reportRules = ConstructStructuredReportRules(ReportType.Rules, managementReport => managementReport.Rulebases[1].Name = kPayload);

            string reportHtml = reportRules.ExportToHtml();
            using IDocument document = BrowsingContext.New(Configuration.Default)
                .OpenAsync(request => request.Content(reportHtml)).GetAwaiter().GetResult();

            Assert.That(document.QuerySelectorAll("img"), Is.Empty);
            Assert.That(document.Body!.TextContent, Does.Contain(kPayload));
        }

        [Test]
        public void UnusedRulesGenerateHtml_HasNoEmptyHeaderRowsAfterRules()
        {
            ReportRules reportRules = ConstructReportRules(query, userConfig, ReportType.UnusedRules, ConstructRuleReportRules(false));

            string reportHtml = RemoveLinebreaks(reportRules.ExportToHtml());

            Assert.That(reportHtml, Does.Not.Contain("<b></b>"));
            Assert.That(reportHtml, Does.Contain("<tr><td>1</td><td class=\"bg-gray\" colspan=\"13\"><b>Mock Rulebase 1</b></td></tr>"));
        }

        [Test]
        public void ResolvedRulesGenerateCsv_ContainsHeaderRowsInTreeOrder()
        {
            MockReportRules reportRules = ConstructStructuredReportRules(ReportType.ResolvedRules);

            List<List<string>> rows = ParseCsvRows(reportRules.ExportToCsv());
            List<string> columnLine = rows[0];
            List<List<string>> dataRows = rows.Skip(1).ToList();

            int numberIndex = columnLine.IndexOf("rule-number");
            int nameIndex = columnLine.IndexOf("rule-name");
            string[] expected = ["1|Layer A", "1.1|Mock Rule 1", "|Section S", "1.2|Mock Rule 2", "1.2.1|Mock Rule 3", "|Empty Section", "2|Layer B", "2.1|Mock Rule 4"];
            Assert.That(dataRows.Select(row => $"{row[numberIndex]}|{row[nameIndex]}"), Is.EqualTo(expected));
            Assert.That(dataRows.Select(row => row.Count), Is.All.EqualTo(columnLine.Count));
        }

        [Test]
        public void ResolvedRulesGenerateCsv_NeutralizesHeaderFormula()
        {
            MockReportRules reportRules = ConstructStructuredReportRules(ReportType.ResolvedRules, managementReport => managementReport.Rulebases[1].Name = "=cmd()");

            string csvExport = reportRules.ExportToCsv();

            Assert.That(csvExport, Does.Contain("\"'=cmd()\""));
            Assert.That(csvExport, Does.Not.Contain("\"=cmd()\""));
        }

        [Test]
        public void ResolvedRulesGenerateCsv_ManagementRulebaseView_ReferenceRow()
        {
            DynGraphqlQuery managementViewQuery = new("TestFilter") { ReportTimeString = "2023-04-20T17:50:04", ManagementRulebaseView = true };
            MockReportRules reportRules = ConstructReportRules(managementViewQuery, userConfig, ReportType.ResolvedRules, ConstructRuleReportRules(true));
            ManagementReport managementData = reportRules.ReportData.ManagementData.Single();
            RulebaseReport rulebase = managementData.Rulebases.Single();
            managementData.Devices =
            [
                CreateRuleTree(-1, "Start A", rulebase.Id, []),
                CreateRuleTree(-2, "Start B", rulebase.Id, new Dictionary<int, int> { [rulebase.Id] = -1 })
            ];
            reportRules.TryBuildMockRuleTree();

            List<List<string>> rows = ParseCsvRows(reportRules.ExportToCsv());

            string expectedText = $"{rulebase.Name} - {userConfig.GetText("rulebase_listed_above")}: Start A";
            List<string> referenceRow = rows.Single(row => row.Contains(expectedText));
            Assert.That(referenceRow[1], Is.EqualTo("Start B"));
            Assert.That(referenceRow, Has.Count.EqualTo(rows[0].Count));
        }

        [Test]
        public void ResolvedRulesGenerateJson_ContainsHeaderObjectsInTreeOrder()
        {
            MockReportRules reportRules = ConstructStructuredReportRules(ReportType.ResolvedRules);

            JObject json = JObject.Parse(reportRules.ExportToJson());
            JArray rules = (JArray)json["managements"]![0]!["Mgmt"]!["gateways"]![0]!["Device1"]!["rules"]!;

            string[] described = [.. rules.Select(row => row["header type"] != null
                ? $"{row["header type"]}|{row["number"]}|{row["section header"]}"
                : $"rule|{row["display number"]}|{row["name"]}")];
            string[] expected = ["layer|1|Layer A", "rule|1.1|Mock Rule 1", "section||Section S", "rule|1.2|Mock Rule 2",
                "rule|1.2.1|Mock Rule 3", "section||Empty Section", "layer|2|Layer B", "rule|2.1|Mock Rule 4"];
            Assert.That(described, Is.EqualTo(expected));
        }

        [Test]
        public void ResolvedRulesGenerateJson_ManagementRulebaseView_ReferenceObject()
        {
            DynGraphqlQuery managementViewQuery = new("TestFilter") { ReportTimeString = "2023-04-20T17:50:04", ManagementRulebaseView = true };
            MockReportRules reportRules = ConstructReportRules(managementViewQuery, userConfig, ReportType.ResolvedRules, ConstructRuleReportRules(true));
            ManagementReport managementData = reportRules.ReportData.ManagementData.Single();
            RulebaseReport rulebase = managementData.Rulebases.Single();
            managementData.Devices =
            [
                CreateRuleTree(-1, "Start A", rulebase.Id, []),
                CreateRuleTree(-2, "Start B", rulebase.Id, new Dictionary<int, int> { [rulebase.Id] = -1 })
            ];
            reportRules.TryBuildMockRuleTree();

            JObject json = JObject.Parse(reportRules.ExportToJson());
            JToken reference = json["managements"]![0]!["TestMgt"]!["gateways"]![1]!["Start B"]!["rules"]![0]!;

            Assert.That(reference["header type"]!.Value<string>(), Is.EqualTo("rulebase reference"));
            Assert.That(reference["section header"]!.Value<string>(), Is.EqualTo(rulebase.Name));
            Assert.That(reference["listed in"]!.Value<string>(), Is.EqualTo("Start A"));
        }

        /// <summary>
        /// Parses the csv lines below the "#" report header into cells (quoted cells, "" as escaped quote).
        /// </summary>
        private static List<List<string>> ParseCsvRows(string csv)
        {
            List<List<string>> rows = [];
            foreach (string line in csv.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0 && !line.StartsWith('#')))
            {
                List<string> cells = [];
                System.Text.StringBuilder cell = new();
                bool inQuotes = false;
                int i = 0;
                while (i < line.Length)
                {
                    char c = line[i];
                    if (inQuotes && c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; }
                    else if (c == '"') { inQuotes = !inQuotes; }
                    else if (c == ',' && !inQuotes) { cells.Add(cell.ToString()); cell.Clear(); }
                    else { cell.Append(c); }
                    i++;
                }
                cells.Add(cell.ToString());
                rows.Add(cells);
            }
            return rows;
        }

        private MockReportRules ConstructStructuredReportRules(ReportType reportType, Action<ManagementReport>? adjust = null)
        {
            ManagementReport managementReport = MockReportRules.CreateStructuredManagementReport();
            adjust?.Invoke(managementReport);
            MockReportRules reportRules = new(new DynGraphqlQuery("") { ReportTimeString = "2023-04-20T17:50:04" }, userConfig, reportType, () => [managementReport]);
            reportRules.TryBuildMockRuleTree();
            return reportRules;
        }

        private static readonly List<Dictionary<string, List<string>>> LabelledSource = [new() { ["Stage"] = ["Prod"] }];

        private static DeviceReport CreateRuleTree(int treeId, string treeName, int startRulebaseId, Dictionary<int, int> references)
        {
            return new DeviceReport
            {
                Id = treeId,
                Name = treeName,
                RulebaseLinks = [new RulebaseLink { GatewayId = treeId, IsInitial = true, NextRulebaseId = startRulebaseId, LinkType = RulebaseLinkTypes.Ordered }],
                ReferencedRulebaseTreeIds = references
            };
        }

        private static MockReportRules ConstructReportRules(DynGraphqlQuery query, UserConfig userConfig, ReportType reportType, Rule[] rules)
        {
            RulebaseReport[] rulebases = [
                MockReportRules.CreateRulebaseReport(numberOfRules: 2)
            ];
            rulebases.First().Rules = rules;
            RulebaseLink[] rulebaseLinks = [
                new() {IsInitial = true,NextRulebaseId = rulebases[0].Id}
            ];

            MockReportRules reportRules = new MockReportRules(query, userConfig, reportType);

            var managementData = reportRules.ReportData.ManagementData.First();

            managementData.Rulebases = rulebases;
            managementData.Devices.First().RulebaseLinks = rulebaseLinks;

            managementData.Name = "TestMgt";
            managementData.ReportObjects = [TestIp1, TestIp2, TestIpRange];
            managementData.ReportServices = [TestService1, TestService2];
            managementData.ReportUsers = [TestUser1, TestUser2];

            reportRules.ReportData.ManagementData = [managementData];

            reportRules.TryBuildMockRuleTree();

            return reportRules;
        }

        private static async Task<ReportRules> ConstructAppReportRules(DynGraphqlQuery query, UserConfig userConfig,
            ReportType reportType, Rule[] rules)
        {
            ReportRules report = ConstructReportRules(query, userConfig, reportType, rules);
            ModellingVarianceAnalysisTestApiConn apiConnection = new();
            report.ReportData.ManagementData = await ReportAppRules.PrepareAppRulesReport(report.ReportData.ManagementData, new ModellingFilter(), apiConnection, 1);
            return report;
        }

        private static Rule[] ConstructRuleReportRules(bool resolved)
        {
            return [
                InitRule1(resolved),
                InitRule2(resolved)
            ];
        }

        private static Rule[] ConstructRecertReportRules(bool resolved, DateTime referenceDate)
        {
            Rule rule1 = InitRule1(resolved);
            rule1.Metadata.RuleRecertification =
            [
                new ()
                {
                    NextRecertDate = referenceDate.AddDays(5),
                    FwoOwner = new FwoOwner(){ Name = "TestOwner1" },
                    IpMatch = TestIp1.Name
                },
                new ()
                {
                    NextRecertDate = referenceDate.AddDays(-5),
                    FwoOwner = new FwoOwner(){ Name = "TestOwner2" },
                    IpMatch = TestIp2.Name
                }
            ];

            Rule rule2 = InitRule2(resolved);
            rule2.Metadata.RuleRecertification =
            [
                new ()
                {
                    NextRecertDate = referenceDate,
                    FwoOwner = new FwoOwner(){ Name = "TestOwner1" },
                    IpMatch = TestIpRange.Name
                }
            ];

            return [rule1, rule2];
        }

        private static MockReportRules ConstructReportRulesWithoutRules(DynGraphqlQuery query, UserConfig userConfig, ReportType reportType)
        {
            RulebaseReport[] rulebases = [
                MockReportRules.CreateRulebaseReport(numberOfRules: 0)
            ];
            RulebaseLink[] rulebaseLinks = [
                new() {IsInitial = true,NextRulebaseId = rulebases[0].Id}
            ];

            MockReportRules reportRules = new MockReportRules(query, userConfig, reportType);

            var managementData = reportRules.ReportData.ManagementData.First();

            managementData.Rulebases = rulebases;
            managementData.Devices.First().RulebaseLinks = rulebaseLinks;

            Rule[] rules =
            [
            ];

            managementData.Rulebases.First().Rules = rules;
            managementData.Name = "TestMgt";
            managementData.ReportObjects = [TestIp1, TestIp2, TestIpRange];
            managementData.ReportServices = [TestService1, TestService2];
            managementData.ReportUsers = [TestUser1, TestUser2];

            reportRules.ReportData.ManagementData = [managementData];

            reportRules.TryBuildMockRuleTree();

            return reportRules;
        }

        private static ReportData ConstructNatRuleReport()
        {
            NatRule = InitRule1(false);
            NatRule.NatData = new NatData()
            {
                TranslatedSourceNegated = false,
                TranslatedFroms =
                [
                    new (TestUser2, TestIp1Changed)
                ],
                TranslatedDestinationNegated = true,
                TranslatedTos =
                [
                    new (new NetworkUser(), TestIp1Changed),
                    new (new NetworkUser(), TestIpNew)
                ],
                TranslatedServiceNegated = false,
                TranslatedServices =
                [
                    new (){ Content = TestService1 },
                    new (){ Content = TestService2 }
                ]
            };

            RulebaseReport natRulebase = MockReportRules.CreateRulebaseReport(rulebaseName: "TestNatRulebase", numberOfRules: 0);
            natRulebase.Rules = [NatRule];

            return new ReportData()
            {
                ManagementData =
                [
                    new ()
                    {
                        Name = "TestMgt",
                        Rulebases = [natRulebase],
                        ReportObjects = [TestIp1, TestIp2, TestIpRange, TestIpNew, TestIp1Changed],
                        ReportServices = [TestService1, TestService2],
                        ReportUsers = [TestUser2],
                        Devices =
                        [
                            new ()
                            {
                                Name = "TestDev",
                                RulebaseLinks = [new () { IsInitial = true, NextRulebaseId = natRulebase.Id }]
                            }
                        ]
                    }
                ]
            };
        }

        private static ReportData ConstructChangeReport(bool resolved)
        {
            Rule1 = InitRule1(resolved);
            Rule1Changed = InitRule1(resolved);
            Rule2 = InitRule2(resolved);
            Rule2Changed = InitRule2(resolved);
            if (resolved)
            {
                Rule1Changed.Froms[0].Object.ObjectGroupFlats[0].Object = TestIp1Changed;
                Rule1Changed.Tos = [new (new NetworkUser(), new NetworkObject(){
                    Type = new NetworkObjectType() { Name = ObjectType.Group },
                    ObjectGroupFlats =
                    [
                        new (){ Object = TestIpRange },
                        new (){ Object = TestIpNew }
                    ]
                })];
            }
            else
            {
                Rule1Changed.Froms[0].Object = TestIp1Changed;
                Rule1Changed.Tos =
                [
                    new (new NetworkUser(), TestIpRange),
                    new (new NetworkUser(), TestIpNew)
                ];
            }
            Rule1Changed.Uid = "";
            Rule1Changed.ServiceNegated = true;
            Rule1Changed.Comment = "new comment";

            Rule2Changed.DestinationNegated = false;
            Rule2Changed.ServiceNegated = false;
            Rule2Changed.Disabled = true;

            RuleChange ruleChange1 = new()
            {
                ChangeAction = 'I',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                NewRule = Rule1
            };
            RuleChange ruleChange2 = new()
            {
                ChangeAction = 'C',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldRule = Rule1,
                NewRule = Rule1Changed
            };
            RuleChange ruleChange3 = new()
            {
                ChangeAction = 'C',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldRule = Rule2,
                NewRule = Rule2Changed
            };
            RuleChange ruleChange4 = new()
            {
                ChangeAction = 'D',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldRule = Rule2
            };
            ObjectChange objectChange1 = new()
            {
                ChangeAction = 'I',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                NewObject = TestIp1
            };
            ObjectChange objectChange2 = new()
            {
                ChangeAction = 'C',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldObject = TestIp1,
                NewObject = TestIp1Changed
            };
            ObjectChange objectChange3 = new()
            {
                ChangeAction = 'D',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldObject = TestIp2
            };
            ServiceChange serviceChange1 = new()
            {
                ChangeAction = 'I',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                NewService = TestService1
            };
            ServiceChange serviceChange2 = new()
            {
                ChangeAction = 'C',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldService = TestService1,
                NewService = TestService2
            };
            ServiceChange serviceChange3 = new()
            {
                ChangeAction = 'D',
                ChangeImport = new ChangeImport() { Time = new DateTime(2023, 04, 05, 12, 0, 0) },
                OldService = TestService1
            };

            return new ReportData()
            {
                ManagementData =
                [
                    new ()
                    {
                        Name = "TestMgt",
                        Devices =
                        [
                            new ()
                            {
                                Name = "TestDev",
                            }
                        ],
                        RuleChanges = [ruleChange1, ruleChange2, ruleChange3, ruleChange4],
                        ObjectChanges = [objectChange1, objectChange2, objectChange3],
                        ServiceChanges = [serviceChange1, serviceChange2, serviceChange3]
                    }
                ]
            };
        }

        private static ReportData ConstructConnectionReport()
        {
            ModellingAppServer AppServer1 = new() { Id = 11, Number = 1, Name = "AppServer1", Ip = "1.0.0.0" };
            ModellingAppServer AppServer2 = new() { Id = 12, Number = 2, Name = "AppServer2", Ip = "2.0.0.0" };
            ModellingAppRole AppRole1 = new() { Id = 21, Number = 3, Name = "AppRole1", IdString = "AR1", Comment = "CommAR1", AppServers = [new() { Content = AppServer1 }] };
            ModellingService Service1 = new() { Id = 31, Number = 1, Name = "Service1", Port = 1234, Protocol = new() { Id = 6, Name = "TCP" } };
            ModellingService Service2 = new() { Id = 32, Number = 2, Name = "Service2", Port = 2345, Protocol = new() { Id = 17, Name = "UDP" } };
            ModellingServiceGroup ServiceGroup1 = new() { Id = 41, Number = 3, Name = "ServiceGroup1", Comment = "CommSG1", Services = [new() { Content = Service1 }] };
            ModellingConnection Conn1 = new()
            {
                Id = 101,
                Name = "Conn1",
                SourceAppServers = [new() { Content = AppServer1 }],
                DestinationAppRoles = [new() { Content = AppRole1 }],
                Services = [new() { Content = Service1 }],
                ServiceGroups = [new() { Content = ServiceGroup1 }]
            };
            ModellingConnection Inter2 = new()
            {
                Id = 102,
                Name = "Inter2",
                DestinationAppServers = [new() { Content = AppServer2 }],
                DestinationAppRoles = [new() { Content = new() { Name = "noRole" } }],
                Services = [new() { Content = Service2 }],
                ServiceGroups = [new() { }]
            };
            ModellingConnection ComSvc3 = new()
            {
                Id = 103,
                Name = "ComSvc3",
                App = new() { Name = "App1" },
                SourceAppServers = [new() { Content = AppServer1 }],
                DestinationAppServers = [new() { Content = AppServer2 }],
                Services = [new() { Content = Service2 }],
                ServiceGroups = [new() { }]
            };

            ReportData reportData = new()
            {
                OwnerData =
                [
                    new ()
                    {
                        Name = "TestOwner",
                        Owner = new()
                        {
                            Name = "TestOwner",
                            ExtAppId = "APP-1234"
                        },
                        Connections = [Conn1, Inter2, ComSvc3],
                        RegularConnections = [Conn1],
                        Interfaces = [Inter2],
                        CommonServices = [ComSvc3],
                    }
                ],
                GlobalComSvc = [new() { GlobalComSvcs = [ComSvc3] }]
            };
            reportData.OwnerData[0].PrepareObjectData(true);
            return reportData;
        }

        private static ReportData ConstructVarianceReport()
        {
            ModellingAppServer AppServer1 = new() { Id = 11, Number = 1, Name = "AppServer1", Ip = "1.0.0.0" };
            ModellingAppServer AppServer2 = new() { Id = 12, Number = 2, Name = "AppServer2", Ip = "2.0.0.0" };
            ModellingAppRole AppRole1 = new() { Id = 21, Number = 3, Name = "AppRole1", IdString = "AR1", Comment = "CommAR1", AppServers = [new() { Content = AppServer1 }] };
            ModellingAppRole AppRole2 = new() { Id = 22, Number = 4, Name = "AppRole2", IdString = "AR2", Comment = "CommAR2", AppServers = [new() { Content = AppServer2 }] };
            NetworkSubnet Subnet1 = new() { Id = 1, Name = "Net1", Ip = "1.0.0.0" };
            ModellingNetworkArea Area1 = new() { Id = 51, Number = 5, Name = "Area50", IdString = "NA50", IpData = [new() { Content = Subnet1 }] };
            Dictionary<int, List<ModellingAppRole>> MissAR = new() { [0] = [AppRole1] };
            Dictionary<int, List<ModellingAppRole>> DiffAR = new() { [0] = [AppRole2] };
            ModellingService Service1 = new() { Id = 31, Number = 1, Name = "Service1", Port = 1234, Protocol = new() { Id = 6, Name = "TCP" } };
            ModellingServiceGroup ServiceGroup1 = new() { Id = 41, Number = 3, Name = "ServiceGroup1", Comment = "CommSG1", Services = [new() { Content = Service1 }] };
            ModellingConnection Conn1 = new()
            {
                Id = 101,
                Name = "Conn1",
                SourceAppServers = [new() { Content = AppServer1 }],
                SourceAppRoles = [new() { Content = AppRole1 }],
                SourceAreas = [new() { Content = Area1 }],
                DestinationAppRoles = [new() { Content = AppRole2 }],
                Services = [new() { Content = Service1 }],
                ServiceGroups = [new() { Content = ServiceGroup1 }]
            };
            ModellingConnection Conn2 = new()
            {
                Id = 102,
                Name = "Conn2",
                SourceAppServers = [new() { Content = AppServer1 }],
                DestinationAppRoles = [new() { Content = AppRole2 }],
                Services = [new() { Content = Service1 }],
            };
            Rule1 = InitRule1(true);

            ReportData reportData = new()
            {
                OwnerData =
                [
                    new ()
                    {
                        Name = "TestOwner",
                        Connections = [Conn1],
                        RegularConnections = [Conn1],
                        MissingAppRoles = MissAR,
                        DifferingAppRoles = DiffAR,
                        RuleDifferences = [],
                        ModelledConnectionsCount = 2,
                        AppRoleStats = new()
                        {
                            ModelledAppRolesCount = 2,
                            AppRolesOk = 0,
                            AppRolesMissingCount = 1,
                            AppRolesDifferenceCount = 1
                        }
                    }
                ]
            };
            reportData.OwnerData[0].RuleDifferences.Add(new() { ModelledConnection = Conn2, ImplementedRules = [Rule1] });
            reportData.OwnerData[0].PrepareObjectData(true);
            return reportData;
        }

        private static ReportData ConstructOwnerRecertReport(int recertificationDisplayPeriod = 7, bool withNullFurtherDate = false, bool withMultipleInactiveOwners = false)
        {
            List<OwnerConnectionReport> ownerData =
            [
                new()
                {
                    Owner = new()
                    {
                        Id = 1,
                        Name = "Overdue Owner",
                        ExtAppId = "EXT-OVERDUE",
                        RecertActive = true,
                        RecertOverdue = true,
                        NextRecertDate = DateTime.Today.AddDays(-1),
                        LastRecertified = DateTime.Today.AddDays(-30),
                        LastRecertifierDn = "cn=overdue.user,ou=users,dc=test,dc=local",
                        OwnerResponsibles =
                        [
                            new()
                            {
                                Dn = "cn=overdue.main,ou=users,dc=test,dc=local",
                                ResponsibleTypeId = GlobalConst.kOwnerResponsibleTypeMain
                            },
                            new()
                            {
                                Dn = "cn=overdue.second,ou=users,dc=test,dc=local",
                                ResponsibleTypeId = GlobalConst.kOwnerResponsibleTypeMain
                            }
                        ]
                    }
                },
                new()
                    {
                        Owner = new()
                        {
                            Id = 2,
                            Name = "Upcoming Owner",
                            ExtAppId = "EXT-UPCOMING",
                            RecertActive = true,
                            RecertUpcoming = recertificationDisplayPeriod > 0,
                            NextRecertDate = DateTime.Today.AddDays(3),
                            LastRecertified = DateTime.Today.AddDays(-20),
                            LastRecertifierDn = "cn=upcoming.user,ou=users,dc=test,dc=local",
                            OwnerResponsibles =
                            [
                                new()
                                {
                                    Dn = "cn=upcoming.main,ou=users,dc=test,dc=local",
                                    ResponsibleTypeId = GlobalConst.kOwnerResponsibleTypeMain
                                }
                            ]
                        }
                    },
                new()
                {
                    Owner = new()
                    {
                        Id = 3,
                        Name = "Further Owner",
                        ExtAppId = "EXT-FURTHER",
                        RecertActive = true,
                        NextRecertDate = withNullFurtherDate ? null : DateTime.Today.AddDays(20),
                        LastRecertified = DateTime.Today.AddDays(-10),
                        LastRecertifierDn = "cn=further.user,ou=users,dc=test,dc=local",
                        OwnerResponsibles =
                        [
                            new()
                            {
                                Dn = "cn=further.main,ou=users,dc=test,dc=local",
                                ResponsibleTypeId = GlobalConst.kOwnerResponsibleTypeMain
                            }
                        ]
                    }
                },
                new()
                {
                    Owner = new()
                    {
                        Id = 4,
                        Name = "Inactive Owner",
                        ExtAppId = "EXT-INACTIVE",
                        RecertActive = false,
                        OwnerResponsibles =
                        [
                            new()
                            {
                                Dn = "cn=inactive.main,ou=users,dc=test,dc=local",
                                ResponsibleTypeId = GlobalConst.kOwnerResponsibleTypeMain
                            }
                        ]
                    }
                }
            ];

            if (withMultipleInactiveOwners)
            {
                ownerData.Add(new()
                {
                    Owner = new()
                    {
                        Id = 0,
                        Name = "Inactive Owner Low",
                        ExtAppId = "EXT-INACTIVE-LOW",
                        RecertActive = false,
                        OwnerResponsibles =
                        [
                            new()
                            {
                                Dn = "cn=inactive.low.main,ou=users,dc=test,dc=local",
                                ResponsibleTypeId = GlobalConst.kOwnerResponsibleTypeMain
                            }
                        ]
                    }
                });
            }

            return new ReportData()
            {
                RecertificationDisplayPeriod = recertificationDisplayPeriod,
                OwnerData = ownerData
            };
        }

        private static ReportData ConstructOwnerRecertFallbackReport()
        {
            return new()
            {
                RecertificationDisplayPeriod = 7,
                OwnerData =
                [
                    new()
                    {
                        Owner = new()
                        {
                            Id = 5,
                            Name = "Fallback Owner",
                            ExtAppId = "EXT-FALLBACK",
                            RecertActive = true,
                            RecertOverdue = true,
                            RecertInterval = 14,
                            ChangelogOwners =
                            [
                                new()
                                {
                                    ChangeAction = ChangelogActionType.INSERT,
                                    ChangeImport = new()
                                    {
                                        Time = new DateTime(2026, 2, 1)
                                    }
                                }
                            ]
                        }
                    }
                ]
            };
        }

        private static string RemoveLinebreaks(string exportString)
        {
            while (exportString.Contains("\n "))
            {
                exportString = exportString.Replace("\n ", "\n");
            }
            while (exportString.Contains(" \n"))
            {
                exportString = exportString.Replace(" \n", "\n");
            }
            while (exportString.Contains(" \r"))
            {
                exportString = exportString.Replace(" \r", "\r");
            }
            exportString = exportString.Replace("\r", "");
            return exportString.Replace("\n", "");
        }

        private static int CountOccurrences(string value, string search)
        {
            int count = 0;
            int index = 0;
            while ((index = value.IndexOf(search, index, StringComparison.Ordinal)) >= 0)
            {
                ++count;
                index += search.Length;
            }
            return count;
        }
    }
}

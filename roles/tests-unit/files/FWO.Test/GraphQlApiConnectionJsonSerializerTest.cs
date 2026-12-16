using System.Text;
using FWO.Api.Client;
using FWO.Config.Api.Data;
using FWO.Config.Api.DeviceSpecificSettings;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Report;
using FWO.Report.Filter;
using GraphQL;
using GraphQL.Client.Abstractions.Websocket;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>Guards JSON scalar types at the GraphQL transport boundary.</summary>
[TestFixture]
[Parallelizable]
internal sealed class GraphQlApiConnectionJsonSerializerTest
{
    [Test]
    public async Task ModelSerializerNormalizesTypedInstantsAndPreservesCalendarDates()
    {
        const string responseJson = """
            {"data":{"ticket":{"date_created":"2026-07-14T01:02:03+02:00","ticket_deadline":"2026-07-15"}}}
            """;
        IGraphQLWebsocketJsonSerializer serializer = GraphQlApiConnection.CreateJsonSerializer();
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(responseJson));
        GraphQLResponse<dynamic> response = await serializer.DeserializeFromUtf8StreamAsync<dynamic>(stream, CancellationToken.None);
        JObject data = (JObject)response.Data;
        FWO.Data.Workflow.WfTicket ticket = data["ticket"]!.ToObject<FWO.Data.Workflow.WfTicket>(GraphQlApiConnection.CreateModelSerializer())!;
        Assert.That(ticket.CreationDate.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(ticket.CreationDate, Is.EqualTo(new DateTime(2026, 7, 13, 23, 2, 3, DateTimeKind.Utc)));
        Assert.That(ticket.DeadlineDate, Is.EqualTo(new DateOnly(2026, 7, 15)));
        Assert.That(ticket.Deadline, Is.EqualTo(new DateTime(2026, 7, 15)));
    }

    /// <summary>Reading and re-saving templates must preserve both unlabelled readings and explicit instants.</summary>
    [TestCase("", "14", "16")]
    [TestCase("Z", "10", "12")]
    [TestCase("+02:00", "08", "10")]
    public async Task TemplateTimesSurviveTheGraphQlRoundTrip(string offset, string utcHour, string displayHour)
    {
        string json = $$$"""
            {"data":{"template":{"report_parameters":{"time_filter":{
                "report_time":"2026-07-10T10:00:00{{{offset}}}",
                "start_time":"2026-07-10T10:00:00{{{offset}}}",
                "end_time":"2026-07-10T10:30:00{{{offset}}}",
                "timerange_type":2, "open_start":false, "open_end":false
            } } } } }
            """;
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(json));
        IGraphQLWebsocketJsonSerializer transport = GraphQlApiConnection.CreateJsonSerializer();
        GraphQLResponse<dynamic> response = await transport.DeserializeFromUtf8StreamAsync<dynamic>(stream, CancellationToken.None);
        JObject data = (JObject)response.Data;
        var serializer = GraphQlApiConnection.CreateModelSerializer();
        ReportTemplate template = data["template"]!.ToObject<ReportTemplate>(serializer)!;
        SimulatedUserConfig config = new() { InstallationTimeZone = "America/New_York", UserTimeZone = "Europe/Berlin" };
        DynGraphqlQuery query = DynGraphqlQuery.ForTimeZone(config);
        TimeFilter filter = template.ReportParams.TimeFilter;
        string start = $"2026-07-10T{utcHour}:00:00.0000000Z";
        string end = $"2026-07-10T{utcHour}:30:00.0000000Z";

        Assert.That(query.FixedInstant(filter.ReportTime), Is.EqualTo(start));
        Assert.That(query.ResolveUtcRange(filter), Is.EqualTo((start, end)));
        Assert.That(config.FormatReportTime(filter.ReportTime), Is.EqualTo($"2026-07-10 {displayHour}:00:00 +02:00"));
        TimeFilter saved = JObject.FromObject(filter, serializer).ToObject<TimeFilter>(serializer)!;
        Assert.That(query.FixedInstant(saved.ReportTime), Is.EqualTo(start));
        Assert.That(query.ResolveUtcRange(saved), Is.EqualTo((start, end)));
    }

    [Test]
    public async Task ConfiguredSerializer_PreservesTimestampShapedJsonbStrings()
    {
        const string timestampShapedAbbreviation = "2026-11-29T00:00:00Z";
        const string responseJson =
            """
            {"data":{"nodes":[{"id":1,"node_type":"global","object_key":"global","values":[{"node_id":1,"config_key":"checkPointLayerGuardZoneNameReplacements","config_value":{"DC-INTERN":"2026-11-29T00:00:00Z"}}]}]}}
            """;
        IGraphQLWebsocketJsonSerializer serializer = GraphQlApiConnection.CreateJsonSerializer();
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(responseJson));

        GraphQLResponse<dynamic> response = await serializer.DeserializeFromUtf8StreamAsync<dynamic>(stream, CancellationToken.None);
        JObject data = (JObject)response.Data;
        List<DeviceSpecificConfigNodeData> nodes = data["nodes"]!.ToObject<List<DeviceSpecificConfigNodeData>>()!;
        JToken storedValue = nodes.Single().Values.Single().ConfigValue;
        Dictionary<string, string> replacements = (Dictionary<string, string>)
            DeviceSpecificSettingValueSerializer.Deserialize(
                DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements,
                storedValue);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(storedValue["DC-INTERN"]!.Type, Is.EqualTo(JTokenType.String));
            Assert.That(replacements["DC-INTERN"], Is.EqualTo(timestampShapedAbbreviation));
        }
    }

    [Test]
    public async Task ConfiguredSerializer_StillConvertsTypedDateProperties()
    {
        const string responseJson = "{\"data\":{\"created\":\"2026-11-29T00:00:00Z\"}}";
        IGraphQLWebsocketJsonSerializer serializer = GraphQlApiConnection.CreateJsonSerializer();
        await using MemoryStream stream = new(Encoding.UTF8.GetBytes(responseJson));

        GraphQLResponse<TimestampResponse> response =
            await serializer.DeserializeFromUtf8StreamAsync<TimestampResponse>(stream, CancellationToken.None);

        Assert.That(response.Data.Created, Is.EqualTo(new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc)));
    }

    private sealed class TimestampResponse
    {
        public DateTime Created { get; init; }
    }
}

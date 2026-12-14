using System.Text;
using FWO.Api.Client;
using FWO.Config.Api.Data;
using FWO.Config.Api.DeviceSpecificSettings;
using FWO.Data.DeviceSpecificSettings;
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

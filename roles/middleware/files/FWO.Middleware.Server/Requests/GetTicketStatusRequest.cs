using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the GetTicketStatusRequest type.
/// </summary>
public sealed class GetTicketStatusRequest
{
    /// <summary>
    /// Required. Database id of the workflow ticket whose status is returned.
    /// </summary>
    [JsonRequired]
    [JsonPropertyName("ticketId")]
    public long TicketId { get; set; }
}

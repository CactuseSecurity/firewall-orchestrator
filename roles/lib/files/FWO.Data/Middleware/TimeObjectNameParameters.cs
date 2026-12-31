using FWO.Data.Workflow;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System.Text.Json.Serialization;

namespace FWO.Data.Middleware
{
    /// <summary>A time object name with the period of its time object, as instants.</summary>
    public class TimeObjectNameEntry
    {
        /// <summary>The name of the time object.</summary>
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        /// <summary>Start of the validity, null for "immediately".</summary>
        [JsonProperty("startTime"), JsonPropertyName("startTime")]
        public DateTime? StartTime { get; set; }

        /// <summary>End of the validity, null for "never ends".</summary>
        [JsonProperty("endTime"), JsonPropertyName("endTime")]
        public DateTime? EndTime { get; set; }
    }

    /// <summary>
    /// Asks for the name of a new time object: a given name is checked, without a name one is generated. Names of time
    /// objects in the modelling, on the firewalls, in the Flow catalog (those a request can select), in open tickets and in
    /// implemented tickets not imported yet count as taken.
    /// </summary>
    public class TimeObjectNameParameters
    {
        /// <summary>Most names of other new time objects of the same ticket in one call.</summary>
        public const int kMaxReservedNames = 100;

        /// <summary>Longest name accepted in a call; longer names are refused before they are checked.</summary>
        public const int kMaxInputNameLength = 256;

        /// <summary>The name entered, without origin suffix; empty to generate a name.</summary>
        [JsonProperty("name"), JsonPropertyName("name")]
        public string? Name { get; set; }

        /// <summary>Start of the validity, null for "immediately".</summary>
        [JsonProperty("startTime"), JsonPropertyName("startTime")]
        public DateTime? StartTime { get; set; }

        /// <summary>End of the validity, null for "never ends".</summary>
        [JsonProperty("endTime"), JsonPropertyName("endTime")]
        public DateTime? EndTime { get; set; }

        /// <summary>
        /// Who introduces the time object: <c>Requester</c> (default), <c>Approver</c>, <c>Modelling</c> or <c>Planner</c>
        /// (renaming it). Decides the prefix and the origin suffix of the name; names for the modelling are always generated,
        /// and names of the modelling and of a planner get no suffix.
        /// </summary>
        [JsonProperty("origin"), JsonPropertyName("origin")]
        [Newtonsoft.Json.JsonConverter(typeof(StringEnumConverter))]
        [System.Text.Json.Serialization.JsonConverter(typeof(JsonStringEnumConverter))]
        public TimeObjectOrigin Origin { get; set; } = TimeObjectOrigin.Requester;

        /// <summary>The ticket the time object belongs to; its stored names do not count as taken.</summary>
        [JsonProperty("ticketId"), JsonPropertyName("ticketId")]
        public long? TicketId { get; set; }

        /// <summary>The modelled time object that is renamed; its own name does not count as taken.</summary>
        [JsonProperty("modellingTimeObjectId"), JsonPropertyName("modellingTimeObjectId")]
        public int? ModellingTimeObjectId { get; set; }

        /// <summary>
        /// The other new time objects of the same ticket or request, which are not stored yet; at most
        /// <see cref="kMaxReservedNames"/> entries. Default: none.
        /// </summary>
        [JsonProperty("reservedNames"), JsonPropertyName("reservedNames")]
        public List<TimeObjectNameEntry> ReservedNames { get; set; } = [];

        /// <summary>Options of the call; there are none yet. Default: an empty object.</summary>
        [JsonProperty("options"), JsonPropertyName("options")]
        public TimeObjectNameOptions Options { get; set; } = new();
    }

    /// <summary>Options of a time object name call. The result is one name, so there is nothing to filter or page.</summary>
    public class TimeObjectNameOptions
    {
    }

    /// <summary>The outcome of checking or generating a time object name.</summary>
    public enum TimeObjectNameStatus
    {
        /// <summary>No other time object has the name.</summary>
        Free = 0,
        /// <summary>Time objects with the same period have the name; the time object on the firewall is used for both.</summary>
        SamePeriod = 1,
        /// <summary>A time object with another period, or a modelled one, has the name.</summary>
        TakenWithOtherPeriod = 2,
        /// <summary>The name has more characters than Check Point accepts.</summary>
        TooLong = 3,
        /// <summary>No generated name is free and short enough, or the period has neither start nor end.</summary>
        NoFreeName = 4,
        /// <summary>The period starts after it ends; the name is not checked.</summary>
        InvalidPeriod = 5
    }

    /// <summary>The name of a new time object as checked or generated.</summary>
    public class TimeObjectNameResult
    {
        /// <summary>The name as it is stored and written, including the origin suffix; empty if none was found.</summary>
        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        /// <summary>Whether the name may be used, see <see cref="TimeObjectNameStatus"/>.</summary>
        [JsonProperty("status"), JsonPropertyName("status")]
        [Newtonsoft.Json.JsonConverter(typeof(StringEnumConverter))]
        [System.Text.Json.Serialization.JsonConverter(typeof(JsonStringEnumConverter))]
        public TimeObjectNameStatus Status { get; set; }

        /// <summary>Whether the name was generated.</summary>
        [JsonProperty("generated"), JsonPropertyName("generated")]
        public bool Generated { get; set; }

        /// <summary>
        /// The time object of the same ticket that already has the name, for <see cref="TimeObjectNameStatus.TakenWithOtherPeriod"/>.
        /// Never part of an answer of the middleware, as the caller may not be allowed to see the time object.
        /// </summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public TimeObjectNameEntry? Conflict { get; set; }

        /// <summary>Whether the name may be used: free, or used by time objects with the same period.</summary>
        [Newtonsoft.Json.JsonIgnore, System.Text.Json.Serialization.JsonIgnore]
        public bool IsUsable => Status is TimeObjectNameStatus.Free or TimeObjectNameStatus.SamePeriod;
    }
}

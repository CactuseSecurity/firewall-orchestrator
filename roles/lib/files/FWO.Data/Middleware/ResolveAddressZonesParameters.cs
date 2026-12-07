using System.Text.Json.Serialization;

namespace FWO.Data.Middleware
{
    /// <summary>
    /// Request of the middleware endpoint <c>Compliance/designatedZoneMatrix/resolveAddressZones</c>, which resolves the
    /// zones of the designated zone matrix that address blocks lie in, with the rights of the middleware server. The
    /// workflow roles may not read the zone matrix themselves, and the answer names zones only, never their ranges.
    /// </summary>
    public sealed class ResolveAddressZonesParameters
    {
        /// <summary>Maximum number of address blocks of one request.</summary>
        public const int kMaxAddresses = 500;

        /// <summary>Address blocks whose zones are resolved, 1 to <see cref="kMaxAddresses"/>.</summary>
        [JsonPropertyName("addresses")]
        public List<ResolveAddressZonesAddress> Addresses { get; set; } = [];

        /// <summary>Optional options; an empty object selects the defaults.</summary>
        [JsonPropertyName("options")]
        public ResolveAddressZonesOptions Options { get; set; } = new();
    }

    /// <summary>
    /// One address block of a zone resolution request, given as inclusive range.
    /// </summary>
    public sealed class ResolveAddressZonesAddress
    {
        /// <summary>Inclusive range as exactly two addresses without a mask, lower bound first.</summary>
        [JsonPropertyName("ipRange")]
        public List<string> IpRange { get; set; } = [];
    }

    /// <summary>
    /// Paging options of a zone resolution request.
    /// </summary>
    public sealed class ResolveAddressZonesOptions
    {
        /// <summary>Maximum number of returned zone assignments; omitted or null returns a page of the maximum size.</summary>
        [JsonPropertyName("limit")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Limit { get; set; }

        /// <summary>Number of zone assignments skipped before the first returned one; omitted or null skips none.</summary>
        [JsonPropertyName("offset")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Offset { get; set; }
    }

    /// <summary>
    /// One zone of the designated zone matrix that an address block of the request lies in, fully or partly.
    /// An address block in several zones has one entry per zone; one in no zone has none.
    /// </summary>
    public sealed class AddressZoneResponse
    {
        /// <summary>Position of the address block in the request's <c>addresses</c> list, starting at 0.</summary>
        [JsonPropertyName("addressIndex")]
        public int AddressIndex { get; set; }

        /// <summary>Database id of the zone.</summary>
        [JsonPropertyName("zoneId")]
        public int ZoneId { get; set; }

        /// <summary>Name of the zone.</summary>
        [JsonPropertyName("zoneName")]
        public string ZoneName { get; set; } = "";
    }
}

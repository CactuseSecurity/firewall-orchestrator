namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the RequestKeyDefinition record.
/// </summary>
public sealed record RequestKeyDefinition(string JsonName, string Description)
{
    /// <summary>Describe exact instant filters consistently across workflow requests.</summary>
    internal static RequestKeyDefinition InstantFilter(string name, string subject) =>
        new(name, $"Optional exact {subject} filter. Use ISO 8601 with Z or an explicit offset. Values without an offset are treated as UTC. Null applies no restriction.");
}

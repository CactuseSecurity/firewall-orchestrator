namespace FWO.Data.Logging
{
    public sealed record ChangeLogRequest
    {
        public required ChangeLogFamily Family { get; init; }
        public required ChangeLogObject Object { get; init; }
        public required ChangeLogOperation Operation { get; init; }
        public required string UserId { get; init; }
        /// <summary>Login name of the acting user, named in the audit log if set.</summary>
        public string? UserName { get; init; }
        /// <summary>Distinguished name of the acting user, named in the audit log if set.</summary>
        public string? UserDn { get; init; }
        public required ChangeLogOrigin Origin { get; init; }
        public DateTime Timestamp { get; init; } = DateTime.UtcNow;
        public (string Key, object? Value)[] Fields { get; init; } = [];
    }
}

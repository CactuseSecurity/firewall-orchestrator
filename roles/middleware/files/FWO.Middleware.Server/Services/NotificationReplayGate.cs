using System.Collections.Concurrent;

namespace FWO.Middleware.Server.Services
{
    /// <summary>
    /// Lets an immediate notification about a connection be sent only once within a time window, so that a replayed
    /// request cannot mail the recipients again and again.
    /// </summary>
    /// <remarks>
    /// The claims are kept in memory: a restart of the middleware server forgets them, which allows at most one more
    /// notification per connection.
    /// </remarks>
    public sealed class NotificationReplayGate(TimeSpan window)
    {
        /// <summary>Default time window in which a notification about the same connection is refused.</summary>
        public static readonly TimeSpan kDefaultWindow = TimeSpan.FromHours(1);

        private readonly ConcurrentDictionary<int, DateTime> claims = new();

        /// <summary>
        /// Claims the notification about a connection.
        /// </summary>
        /// <param name="connectionId">Id of the connection the notification is about.</param>
        /// <param name="now">Current time.</param>
        /// <returns>True if no notification about the connection was claimed within the window.</returns>
        public bool TryClaim(int connectionId, DateTime now)
        {
            RemoveExpiredClaims(now);
            if (claims.TryAdd(connectionId, now))
            {
                return true;
            }
            DateTime claimedAt = claims.GetValueOrDefault(connectionId, now);
            return now - claimedAt >= window && claims.TryUpdate(connectionId, now, claimedAt);
        }

        /// <summary>
        /// Releases a claim, e.g. when the notification could not be processed, so that it can be retried.
        /// </summary>
        /// <param name="connectionId">Id of the connection the notification is about.</param>
        public void Release(int connectionId)
        {
            claims.TryRemove(connectionId, out _);
        }

        private void RemoveExpiredClaims(DateTime now)
        {
            foreach (KeyValuePair<int, DateTime> claim in claims.Where(claim => now - claim.Value >= window))
            {
                claims.TryRemove(claim);
            }
        }
    }
}

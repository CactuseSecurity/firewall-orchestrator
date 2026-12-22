using FWO.Basics;
using FWO.Config.File;
using FWO.Logging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Limits of the middleware REST API per user, read from the config file.
    /// </summary>
    public sealed class ApiRateLimitSettings
    {
        internal const int kDefaultRequestsPerMinute = 600;
        internal const int kDefaultConcurrentExpensiveRequests = 2;
        internal const int kDefaultAnonymousRequestsPerMinute = 120;

        /// <summary>Requests per minute one user may send to any endpoint; a burst of up to one minute's budget is allowed.</summary>
        public int RequestsPerMinute { get; init; } = kDefaultRequestsPerMinute;

        /// <summary>Requests one user may run at the same time on endpoints with the expensive policy.</summary>
        public int ConcurrentExpensiveRequests { get; init; } = kDefaultConcurrentExpensiveRequests;

        /// <summary>
        /// Requests per minute one client address may send to the endpoints with the anonymous-client policy (login,
        /// token refresh and revocation); a burst of up to one minute's budget is allowed. Trusted frontends (this host
        /// and the configured UI hosts) are not limited by it.
        /// </summary>
        public int AnonymousRequestsPerMinute { get; init; } = kDefaultAnonymousRequestsPerMinute;

        /// <summary>
        /// Reads the limits from the config file; missing or non-positive values fall back to the defaults.
        /// </summary>
        public static ApiRateLimitSettings FromConfigFile()
        {
            return new ApiRateLimitSettings
            {
                RequestsPerMinute = PositiveOrDefault(ConfigFile.RateLimitRequestsPerMinute, kDefaultRequestsPerMinute),
                ConcurrentExpensiveRequests = PositiveOrDefault(ConfigFile.RateLimitConcurrentExpensiveRequests, kDefaultConcurrentExpensiveRequests),
                AnonymousRequestsPerMinute = PositiveOrDefault(ConfigFile.RateLimitAnonymousRequestsPerMinute, kDefaultAnonymousRequestsPerMinute)
            };
        }

        private static int PositiveOrDefault(int? value, int defaultValue)
        {
            return value is > 0 ? value.Value : defaultValue;
        }
    }

    /// <summary>
    /// Rate limiting of the middleware REST API: a global per-user request budget for every endpoint and named
    /// policies for endpoints whose single requests are expensive. Requests are partitioned by the authenticated
    /// user; service identities and unauthenticated requests are not limited by the global budget. The endpoints they use
    /// carry the per-client <see cref="kAnonymousClientPolicy"/>, and logins are also limited by the <see cref="LoginThrottle"/>.
    /// </summary>
    public static class ApiRateLimiting
    {
        /// <summary>
        /// Policy for endpoints whose single requests cause much database or compute work: it limits the
        /// requests one user runs at the same time, on top of the global request budget.
        /// </summary>
        public const string kExpensivePolicy = "expensive";

        /// <summary>Maximum request body size of the endpoints with the expensive policy; larger bodies get 413.</summary>
        public const long kMaxExpensiveRequestBodyBytes = 1024 * 1024;

        /// <summary>
        /// Policy for endpoints that callers use without a user token (login, token refresh and revocation): the global
        /// budget does not limit them, so this policy limits the requests per client address instead. Trusted frontends
        /// (this host and the configured UI hosts, see <see cref="LoginThrottle.IsTrustedClient"/>) are not limited by it.
        /// </summary>
        public const string kAnonymousClientPolicy = "anonymous-client";

        /// <summary>Maximum request body size of the endpoints that callers use without a user token; larger bodies get 413.</summary>
        public const long kMaxAnonymousRequestBodyBytes = 16 * 1024;

        /// <summary>Retry hint for rejected requests.</summary>
        public const int kRetryAfterSeconds = 60;

        /// <summary>Requests of one user that may wait for a free slot of the expensive policy before being rejected.</summary>
        internal const int kExpensiveQueueLimit = 4;

        private const int kSecondsPerMinute = 60;
        /// <summary>Longest refill period; shorter periods keep bursts close to one minute's budget.</summary>
        internal const int kMaxRefillPeriodSeconds = 10;
        private const string kUserPartitionPrefix = "user:";
        private const string kClientPartitionPrefix = "client:";
        private const string kUnlimitedPartition = "";
        private static readonly List<string> kExemptRoles = [Roles.Importer, Roles.MiddlewareServer];

        /// <summary>
        /// Registers the rate limiter with the global budget and the named policies.
        /// </summary>
        public static IServiceCollection AddApiRateLimiting(this IServiceCollection services, ApiRateLimitSettings settings)
        {
            return services.AddRateLimiter(options => Configure(options, settings));
        }

        /// <summary>
        /// Configures the global budget, the named policies and the rejection response.
        /// </summary>
        internal static void Configure(RateLimiterOptions options, ApiRateLimitSettings settings)
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = CreateGlobalLimiter(settings);
            options.AddPolicy(kExpensivePolicy, context => CreateExpensivePartition(context, settings));
            options.AddPolicy(kAnonymousClientPolicy, context => CreateAnonymousClientPartition(context, settings));
            options.OnRejected = (context, _) =>
            {
                context.HttpContext.Response.Headers.RetryAfter = kRetryAfterSeconds.ToString();
                Log.WriteWarning("Rate Limit", $"Rejected {context.HttpContext.Request.Path} for {GetPartitionKey(context.HttpContext.User)}.");
                return ValueTask.CompletedTask;
            };
        }

        /// <summary>
        /// Creates the per-user token bucket applied to every endpoint.
        /// </summary>
        internal static PartitionedRateLimiter<HttpContext> CreateGlobalLimiter(ApiRateLimitSettings settings)
        {
            (int tokensPerPeriod, TimeSpan replenishmentPeriod) = GetRefill(settings.RequestsPerMinute);
            return PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                string? partitionKey = GetPartitionKey(context.User);
                return partitionKey == null
                    ? RateLimitPartition.GetNoLimiter(kUnlimitedPartition)
                    : RateLimitPartition.GetTokenBucketLimiter(partitionKey, _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = settings.RequestsPerMinute,
                        TokensPerPeriod = tokensPerPeriod,
                        ReplenishmentPeriod = replenishmentPeriod,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    });
            });
        }

        /// <summary>
        /// Returns a smooth refill of the given number of tokens per minute: every token is refilled within at most
        /// <see cref="kMaxRefillPeriodSeconds"/> seconds, so a user cannot get much more than one minute's budget at
        /// once. Below 60 per minute one token is added every 60 / requestsPerMinute seconds; from 60 on the refill is
        /// exact when a period of at most <see cref="kMaxRefillPeriodSeconds"/> whole seconds receives a whole number of
        /// tokens (e.g. 600: 10 every second, 100: 5 every 3 seconds) and otherwise rounded to the period with the
        /// smallest error, which is at most 3 tokens per minute (e.g. 601: 10 every second, 89: 3 every 2 seconds).
        /// </summary>
        /// <param name="requestsPerMinute">Requests allowed per minute, at least 1.</param>
        internal static (int TokensPerPeriod, TimeSpan ReplenishmentPeriod) GetRefill(int requestsPerMinute)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requestsPerMinute);
            if (requestsPerMinute < kSecondsPerMinute)
            {
                return (1, TimeSpan.FromSeconds((double)kSecondsPerMinute / requestsPerMinute));
            }
            int periodsPerMinute = GreatestCommonDivisor(requestsPerMinute, kSecondsPerMinute);
            int exactPeriodSeconds = kSecondsPerMinute / periodsPerMinute;
            if (exactPeriodSeconds <= kMaxRefillPeriodSeconds)
            {
                return (requestsPerMinute / periodsPerMinute, TimeSpan.FromSeconds(exactPeriodSeconds));
            }
            return GetRoundedRefill(requestsPerMinute);
        }

        /// <summary>
        /// Returns the refill with a period of at most <see cref="kMaxRefillPeriodSeconds"/> whole seconds whose rate
        /// comes closest to the given number of tokens per minute.
        /// </summary>
        private static (int TokensPerPeriod, TimeSpan ReplenishmentPeriod) GetRoundedRefill(int requestsPerMinute)
        {
            int bestTokens = requestsPerMinute / kSecondsPerMinute;
            int bestPeriodSeconds = 1;
            double bestError = double.MaxValue;
            for (int periodSeconds = 1; periodSeconds <= kMaxRefillPeriodSeconds; periodSeconds++)
            {
                int tokens = (int)Math.Round((double)requestsPerMinute * periodSeconds / kSecondsPerMinute);
                double error = Math.Abs((double)tokens * kSecondsPerMinute / periodSeconds - requestsPerMinute);
                if (error < bestError)
                {
                    (bestTokens, bestPeriodSeconds, bestError) = (tokens, periodSeconds, error);
                }
            }
            return (bestTokens, TimeSpan.FromSeconds(bestPeriodSeconds));
        }

        private static int GreatestCommonDivisor(int first, int second)
        {
            while (second != 0)
            {
                (first, second) = (second, first % second);
            }
            return first;
        }

        /// <summary>
        /// Creates the per-user concurrency partition of the expensive policy.
        /// </summary>
        internal static RateLimitPartition<string> CreateExpensivePartition(HttpContext context, ApiRateLimitSettings settings)
        {
            string? partitionKey = GetPartitionKey(context.User);
            return partitionKey == null
                ? RateLimitPartition.GetNoLimiter(kUnlimitedPartition)
                : RateLimitPartition.GetConcurrencyLimiter(partitionKey, _ => new ConcurrencyLimiterOptions
                {
                    PermitLimit = settings.ConcurrentExpensiveRequests,
                    QueueLimit = kExpensiveQueueLimit,
                    QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                });
        }

        /// <summary>
        /// Creates the per-client token bucket of the anonymous-client policy. The client is the caller's address after
        /// forwarded-header processing; trusted frontends get no limit, as they act for many users whose logins the
        /// <see cref="LoginThrottle"/> limits per end-user address.
        /// </summary>
        internal static RateLimitPartition<string> CreateAnonymousClientPartition(HttpContext context, ApiRateLimitSettings settings)
        {
            IPAddress? caller = context.Connection.RemoteIpAddress;
            LoginThrottle? loginThrottle = context.RequestServices?.GetService<LoginThrottle>();
            if (loginThrottle?.IsTrustedClient(caller) == true)
            {
                return RateLimitPartition.GetNoLimiter(kUnlimitedPartition);
            }
            (int tokensPerPeriod, TimeSpan replenishmentPeriod) = GetRefill(settings.AnonymousRequestsPerMinute);
            return RateLimitPartition.GetTokenBucketLimiter(kClientPartitionPrefix + ClientAddressFormat.Describe(caller == null ? null : ClientAddressFormat.Normalize(caller)), _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = settings.AnonymousRequestsPerMinute,
                TokensPerPeriod = tokensPerPeriod,
                ReplenishmentPeriod = replenishmentPeriod,
                QueueLimit = 0,
                AutoReplenishment = true
            });
        }

        /// <summary>
        /// Returns the partition of a caller: the user's directory identity, or null for callers that are not limited
        /// here (unauthenticated requests, the anonymous login token and service identities). A directory user without
        /// FWO roles also gets the anonymous role, but has a real identity and is limited like every other user.
        /// </summary>
        internal static string? GetPartitionKey(ClaimsPrincipal user)
        {
            if (user.Identity?.IsAuthenticated != true || kExemptRoles.Exists(user.IsInRole))
            {
                return null;
            }

            string? userDn = user.FindFirstValue("x-hasura-uuid");
            bool isAnonymousLoginToken = userDn == Roles.Anonymous;
            return string.IsNullOrWhiteSpace(userDn) || isAnonymousLoginToken ? null : kUserPartitionPrefix + userDn;
        }
    }
}

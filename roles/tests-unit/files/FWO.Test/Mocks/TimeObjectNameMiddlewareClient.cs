using System.Net;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using RestSharp;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Middleware client that answers the time object name calls and records them. By default a given name is used as
    /// it is and a missing one is generated as "20261130"; a test may answer with the real name service instead.
    /// </summary>
    internal sealed class TimeObjectNameMiddlewareClient(Func<TimeObjectNameParameters, Task<TimeObjectNameResult>>? respond = null)
        : MiddlewareClient("http://localhost/")
    {
        /// <summary>Lowest state of a completed ticket in <see cref="WithNameService"/>.</summary>
        public const int kTicketCompletedState = 600;

        /// <summary>Highest end state of the workflow phases in <see cref="WithNameService"/>.</summary>
        public const int kHighestPhaseEndState = 600;

        /// <summary>The name that is generated for a time object without name.</summary>
        public const string kGeneratedName = "20261130";

        /// <summary>The calls received.</summary>
        public List<TimeObjectNameParameters> Calls { get; } = [];

        /// <summary>Whether the middleware answers with an error.</summary>
        public bool Fails { get; init; }

        /// <inheritdoc/>
        public override async Task<RestResponse<TimeObjectNameResult>> CheckOrGenerateTimeObjectName(TimeObjectNameParameters parameters)
        {
            Calls.Add(parameters);
            TimeObjectNameResult? result = Fails ? null : respond == null ? UseOrGenerate(parameters) : await respond(parameters);
            return new RestResponse<TimeObjectNameResult>(new RestRequest())
            {
                StatusCode = Fails ? HttpStatusCode.InternalServerError : HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = !Fails,
                Data = result
            };
        }

        /// <summary>A client that answers with the real name service over the given API, read anew for every call.</summary>
        /// <param name="apiConnection">The simulated API with the stored names.</param>
        /// <param name="userConfig">The user config with naming convention, suffixes and installation zone.</param>
        public static TimeObjectNameMiddlewareClient WithNameService(ApiConnection apiConnection, UserConfig userConfig) =>
            new(parameters => new TimeObjectNameService(apiConnection, ModellingNamingConvention.FromJson(userConfig.ModNamingConvention),
                TimeObjectNamingHelper.ParseSuffixes(userConfig.ReqTimeObjectOriginSuffixes), userConfig.InstallationZone(),
                kTicketCompletedState, kHighestPhaseEndState).CheckOrGenerate(parameters));

        /// <summary>Uses a given name as it is and generates <see cref="kGeneratedName"/> for a missing one.</summary>
        public static TimeObjectNameResult UseOrGenerate(TimeObjectNameParameters parameters) =>
            string.IsNullOrWhiteSpace(parameters.Name)
                ? new TimeObjectNameResult { Name = kGeneratedName, Status = TimeObjectNameStatus.Free, Generated = true }
                : new TimeObjectNameResult { Name = parameters.Name.Trim(), Status = TimeObjectNameStatus.Free };
    }
}

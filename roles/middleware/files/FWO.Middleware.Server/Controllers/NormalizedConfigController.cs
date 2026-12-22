using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Report;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Newtonsoft.Json;
using System.Security.Claims;

namespace FWO.Middleware.Server.Controllers
{
    /// <summary>
	/// Controller class for role api
	/// </summary>
    [Authorize]
    [ApiController]
    [Route("api/[controller]")]
    public class NormalizedConfigController(JwtWriter jwtWriter, List<Ldap> ldaps, ApiConnection apiConnection) : ControllerBase
    {
        private readonly ApiConnection apiConnection = apiConnection;
        private readonly JwtWriter jwtWriter = jwtWriter;
        private readonly List<Ldap> ldaps = ldaps;

        /// <summary>
        /// Get NormalizedConfig
        /// </summary>
        /// <remarks>
        /// Returns the latest normalized config of exactly one management. The config grows with the management,
        /// so the endpoint uses the expensive rate limit policy and request size limit.
        /// </remarks>
        /// <param name="parameters">NormalizedConfigGetParameters: <c>mgm-ids</c> and <c>config-time</c> as described there.</param>
        /// <returns>NormalizedConfig as json string</returns>
        [HttpPost("Get")]
        [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
        [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
        [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(string), StatusCodes.Status500InternalServerError)]
        [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}, {Roles.Reporter}, {Roles.ReporterViewAll}, {Roles.Modeller}, {Roles.Recertifier}, {Roles.Importer}")]
        public async Task<IActionResult> Get([FromBody] NormalizedConfigGetParameters parameters)
        {
            Dictionary<string, string[]> validationErrors = parameters.Validate();
            if (validationErrors.Count > 0)
            {
                return BadRequest(new ValidationProblemDetails(validationErrors) { Status = StatusCodes.Status400BadRequest });
            }
            try
            {
                AuthManager authManager = new(jwtWriter, ldaps, apiConnection);
                // the local user id keeps the rebuilt user in the caller's directory, as the dn alone may exist in several (SEC-11)
                UiUser targetUser = new()
                {
                    Name = User.FindFirstValue("unique_name") ?? "",
                    Dn = User.FindFirstValue("x-hasura-uuid") ?? "",
                    DbId = int.TryParse(User.FindFirstValue("x-hasura-user-id"), out int callerDbId) ? callerDbId : 0
                };
                string jwt = await authManager.AuthorizeUserAsync(targetUser, validatePassword: false);
                using ApiConnection apiConnectionUserContext = new GraphQlApiConnection(ConfigFile.ApiServerUri, jwt);
                apiConnectionUserContext.SetBestRole(User, [Roles.Admin, Roles.Auditor, Roles.Reporter, Roles.ReporterViewAll, Roles.Modeller, Roles.Recertifier, Roles.Importer]);

                NormalizedConfig normalizedConfig = await NormalizedConfigGenerator.Generate(parameters.ManagementIds[0], parameters.ConfigTime, apiConnectionUserContext);

                return Ok(JsonConvert.SerializeObject(normalizedConfig));
            }
            catch (Exception exception)
            {
                string errorString = $"Error while getting normalized config: {exception.Message}.";
                Log.WriteError("Get NormalizedConfig", errorString, exception);
                return StatusCode(500, errorString);
            }
        }
    }
}

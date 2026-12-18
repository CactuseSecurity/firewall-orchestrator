using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using JsonRequired = System.Text.Json.Serialization.JsonRequiredAttribute;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Networking;
using FWO.Logging;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using FWO.Ui.Display;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Newtonsoft.Json;

namespace FWO.Middleware.Server.Controllers;

/// <summary>
/// Provides endpoints for retrieving firewall rules filtered by owner or IP-related criteria.
/// </summary>
/// <remarks>
/// This controller uses the central API connection to expose a filtered rule search meant for administrative overview of existing rules.
/// </remarks>
[Authorize]
[ApiController]
[Route("api/[controller]")]
public class RuleController(ApiConnection apiConnection, GlobalConfig globalConfig) : ControllerBase
{
    private const int OwnerMappingIdCustomField = 2;
    private const int UnsetPortEnd = 0;
    private const int kRuleDetailChunkSize = 500;
    private const string kSiemLogTitle = "Log type: portal-application";
    private const string kSiemResultOk = "ok";
    private const string kSiemResultRejected = "rejected";
    private const string kSiemResultError = "error";
    private const string kCallerNameClaim = "unique_name";
    private const string kCallerIdClaim = "x-hasura-user-id";
    private const string kRuleTypesPath = "options.filter.ruleTypes";
    private const int kMaxLoggedRuleTypeLength = 32;
    private const string kRuleLastHitRoles = $"{Roles.Admin}, {Roles.Auditor}, {Roles.Reporter}, {Roles.ReporterViewAll}, {Roles.Recertifier}";

    // Relaxed escaping keeps non-ASCII names readable; quotes, backslashes and control characters are still escaped.
    private static readonly JsonSerializerOptions kSiemValueSerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Returns the last hits of the rules of a management: the latest hit across all gateways and the hit per gateway.
    /// </summary>
    /// <remarks>
    /// Lists the current rules of the management, also those never hit (<c>lastHit</c> is <c>null</c>, no
    /// <c>gateways</c>). The hits are written by the scheduled rule hit import.
    /// <para>
    /// Admin, auditor and reporter-viewall see every management and gateway. Other callers only get managements
    /// and gateways visible to their tenant (JWT claims x-hasura-visible-managements and
    /// x-hasura-visible-devices): a management that is not visible answers with an empty list, and
    /// <c>gateways</c> only holds visible gateways. <c>lastHit</c> is the latest hit across all gateways of the
    /// management. Callers of a tenant other than tenant0 get an empty <c>ruleName</c>, and a <c>ruleName</c>
    /// filter matches nothing for them.
    /// </para>
    /// <para>
    /// Rules are ordered by their internal metadata id, so <c>options.limit</c> and <c>options.offset</c> page
    /// the result deterministically. Without a limit a page of at most the configured
    /// <c>maxRestResponseObjectLimit</c> rules (default 10000) is returned, and the <c>X-Has-More</c> response
    /// header tells whether further rules follow. Per rule at most
    /// <see cref="RuleLastHitResponse.kMaxGatewaysPerRule"/> gateways are returned; <c>gatewaysTruncated</c>
    /// tells when there are more.
    /// </para>
    /// </remarks>
    /// <param name="request">Management and optional filter and paging options.</param>
    [HttpPost("GetRuleLastHits")]
    [AggregatedValidationErrors]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [Authorize(Roles = kRuleLastHitRoles)]
    [ProducesResponseType(typeof(GetRuleLastHitsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<GetRuleLastHitsResponse>> GetRuleLastHits([FromBody] GetRuleLastHitsRequest request)
    {
        int maxLimit = ListPaging.GetMaxObjectLimit(globalConfig);
        RequestValidationErrorResponse validationErrors = GetRuleLastHitsRequestValidator.Validate(request, maxLimit);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }

        // Validation rejects both an absent and a non-positive managementId, so a value is present here.
        int managementId = request.ManagementId.GetValueOrDefault();
        try
        {
            RuleLastHitService ruleLastHitService = new(apiConnection);
            ListPage<RuleLastHitResponse> page = await ruleLastHitService.GetRuleLastHitsAsync(managementId, request.Options,
                ListPaging.GetPageSize(request.Options.Limit, maxLimit), RuleLastHitScope.FromUser(User));
            ListPaging.SetHasMoreHeader(HttpContext, page.HasMore);
            return Ok(new GetRuleLastHitsResponse { Rules = page.Items });
        }
        catch (Exception exception)
        {
            Log.WriteError("Get Rule Last Hits", $"Error while fetching the rule last hits of management {managementId}.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError, "Internal server error");
        }
    }

    /// <summary>
    /// Returns firewall rules that match the specified filtering options.
    /// </summary>
    /// <remarks>
    /// Exactly one of <c>OwnerId</c>, <c>IpAddress</c> or <c>RuleUid</c> must be provided in the request query.
    /// When <c>OwnerId</c> is set, all rules mapped to the given owner are returned.
    /// When <c>IpAddress</c> is set, rules are filtered by IP range using the supplied <c>Filter</c> fields.
    /// When <c>RuleUid</c> is set, it must not exceed <see cref="RulesByFilterQuery.kMaxRuleUidLength"/> characters;
    /// all current rules with that exact UID are returned and <c>Filter</c> is ignored.
    /// <para>
    /// <c>options.filter.ruleTypes</c> selects the rule types for every selector: <c>"access"</c> and/or
    /// <c>"nat"</c>. Omitted or null returns access rules only; NAT rules are only returned when <c>"nat"</c> is
    /// listed, and then carry their translated source, destination and service in <c>translation</c>. Every rule
    /// states its <c>ruleType</c>. The IP filter of a NAT rule is evaluated on its original source and destination.
    /// An empty list, more than <see cref="RuleTypeFilter.kMaxRuleTypeValues"/> values or any other value is
    /// rejected with 400.
    /// </para>
    /// Rules are ordered by rule id, so <c>options.limit</c> and <c>options.offset</c> page the result
    /// deterministically. The rule type filter is applied before paging. Without a limit a page of at most the
    /// configured <c>maxRestResponseObjectLimit</c> rules (default 10000) is returned; <c>result.count</c> is the
    /// number of rules in the page, and the <c>X-Has-More</c> response header tells whether further rules follow.
    /// </remarks>
    /// <returns>
    /// An <see cref="ActionResult{T}"/> containing a <see cref="RulesByFilterResponse"/> on success,
    /// or a suitable error result on failure.
    /// </returns>
    /// <param name="request">The owner-, IP- or rule-UID-based rule filter request.</param>
    /// <param name="requestId">Optional client request identifier supplied through the <c>X-Request-Id</c> header.</param>
    [HttpPost("GetRulesByFilter")]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}")]
    public async Task<ActionResult<RulesByFilterResponse>> GetRulesByFilter(
        [FromBody] RulesByFilterRequest request,
        [FromHeader(Name = "X-Request-Id")] string? requestId = null)
    {
        DateTime requestTime = DateTime.UtcNow;
        string resolvedRequestId = requestId ?? Guid.NewGuid().ToString();
        string siemResult = kSiemResultError;
        try
        {
            RulesByFilterOptions options = request.Options ?? new RulesByFilterOptions();
            int maxLimit = ListPaging.GetMaxObjectLimit(globalConfig);
            string? requestValidationError = ValidateRequest(request.Query, options, maxLimit);
            if (requestValidationError is not null)
            {
                siemResult = kSiemResultRejected;
                return BadRequest(requestValidationError);
            }
            Dictionary<string, object> ruleTypeExpression =
                RuleTypeFilter.BuildRuleBoolExp(RuleTypeFilter.Resolve(options.Filter?.RuleTypes));
            List<Dictionary<string, object>> ruleTypeFilters = [ruleTypeExpression];
            RulePage page = new(ListPaging.GetPageSize(options.Limit, maxLimit), options.Offset, ruleTypeFilters);

            using GlobalConfig requestConfig = await GlobalConfig.ConstructAsync(apiConnection, exitOnFailure: false);
            using UserConfig userConfig = UserConfig.ForGlobalSettings(requestConfig, apiConnection);

            ListPage<RuleDetail> rules;
            if (request.Query.OwnerId is not null)
            {
                rules = await FetchRulesByOwnerId(
                    request.Query.OwnerId.Value,
                    page,
                    userConfig);
            }
            else if (!string.IsNullOrWhiteSpace(request.Query.RuleUid))
            {
                rules = await FetchRulesByRuleUid(
                    request.Query.RuleUid,
                    page,
                    userConfig);
            }
            else
            {
                (ListPage<RuleDetail>? fetchedRules, string? validationError) = await FetchRulesByIpAddress(
                    request.Query.IpAddress,
                    request.Query.Filter,
                    page,
                    userConfig);

                if (validationError is not null)
                {
                    siemResult = kSiemResultRejected;
                    return BadRequest(validationError);
                }

                rules = fetchedRules ?? new ListPage<RuleDetail>([], false);
            }

            siemResult = kSiemResultOk;
            ListPaging.SetHasMoreHeader(HttpContext, rules.HasMore);
            return Ok(CreateRulesByFilterResponse(resolvedRequestId, rules.Items));
        }
        catch (Exception exception)
        {
            Log.WriteError("Get Rules By Filter", "Error while fetching rules.", exception);
            return StatusCode(500, "Internal server error");
        }
        finally
        {
            Log.WriteInfo(kSiemLogTitle, BuildSiemEntry(request, resolvedRequestId, User, siemResult, requestTime));
        }
    }

    /// <summary>
    /// Validates the selector, the paging and the filter options together and returns all errors in one message.
    /// </summary>
    /// <returns>The error message, or null when the request is valid.</returns>
    private static string? ValidateRequest(RulesByFilterQuery query, RulesByFilterOptions options, int maxLimit)
    {
        List<string> errors = [];
        string? selectionError = ValidateFilterSelection(query.OwnerId, query.IpAddress, query.RuleUid);
        if (selectionError is not null)
        {
            errors.Add(selectionError);
        }

        Dictionary<string, string[]> pagingErrors = ListPaging.ValidatePaging(options.Limit, options.Offset, maxLimit,
            "options.limit", "options.offset");
        if (pagingErrors.Count > 0)
        {
            errors.Add($"Invalid paging: {string.Join(" ", pagingErrors.Values.SelectMany(pagingError => pagingError))}");
        }

        List<string> ruleTypeErrors = RuleTypeFilter.Validate(options.Filter?.RuleTypes, kRuleTypesPath);
        if (ruleTypeErrors.Count > 0)
        {
            errors.Add($"Invalid filter: {string.Join(" ", ruleTypeErrors)}");
        }

        return errors.Count > 0 ? string.Join(" ", errors) : null;
    }

    private static string? ValidateFilterSelection(int? ownerId, string? ipAddress, string? ruleUid)
    {
        bool hasOwnerId = ownerId is not null;
        bool hasIpAddress = !string.IsNullOrWhiteSpace(ipAddress);
        bool hasRuleUid = !string.IsNullOrWhiteSpace(ruleUid);
        int selectorCount = Convert.ToInt32(hasOwnerId) + Convert.ToInt32(hasIpAddress) + Convert.ToInt32(hasRuleUid);

        if (selectorCount > 1)
        {
            return "Exactly one of OwnerId, IpAddress or RuleUid must be provided.";
        }

        if (selectorCount == 0)
        {
            return "Either OwnerId, IpAddress or RuleUid must be provided.";
        }

        if (ruleUid?.Length > RulesByFilterQuery.kMaxRuleUidLength)
        {
            return $"RuleUid must not exceed {RulesByFilterQuery.kMaxRuleUidLength} characters.";
        }

        return null;
    }

    private async Task<(ListPage<RuleDetail>? Rules, string? Error)> FetchRulesByIpAddress(
        string? ipAddress,
        RuleFilter? queryFilter,
        RulePage page,
        UserConfig userConfig)
    {
        if (!IPAddress.TryParse(ipAddress, out IPAddress? parsedIpAddress) || parsedIpAddress.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return (null, "The IPAddress must be a valid IPv4 address.");
        }

        RuleFilter effectiveFilter = queryFilter ?? new RuleFilter();
        string? validationError = ValidateIpFilter(effectiveFilter);
        if (validationError is not null)
        {
            return (null, validationError);
        }

        return (await FilterRules(
            parsedIpAddress,
            effectiveFilter.Action,
            effectiveFilter.MinPrefixLength,
            effectiveFilter.InField,
            page,
            userConfig), null);
    }

    private static string? ValidateIpFilter(RuleFilter queryFilter)
    {
        if (string.IsNullOrWhiteSpace(queryFilter.Action) ||
            (queryFilter.Action != RuleActions.Accept &&
             queryFilter.Action != RuleActions.Deny &&
             queryFilter.Action != RuleActions.Any))
        {
            return "The field Action must be filled with either \"accept\", \"deny\" or \"any\".";
        }

        if (queryFilter.MinPrefixLength < 0 || queryFilter.MinPrefixLength > 32)
        {
            return $"The value for MinPrefixLength {queryFilter.MinPrefixLength} must be between 0 and 32.";
        }

        if (string.IsNullOrWhiteSpace(queryFilter.InField) ||
            (queryFilter.InField != FilterFields.Source &&
             queryFilter.InField != FilterFields.Destination &&
             queryFilter.InField != FilterFields.Both))
        {
            return $"The field InField must be filled with either \"{FilterFields.Source}\", \"{FilterFields.Destination}\" or \"{FilterFields.Both}\".";
        }

        return null;
    }

    private static RulesByFilterResponse CreateRulesByFilterResponse(string requestId, List<RuleDetail> rules)
    {
        return new RulesByFilterResponse
        {
            RequestId = requestId,
            Result = new RuleResult
            {
                Count = rules.Count,
                Rules = rules
            }
        };
    }

    /// <summary>
    /// Builds the SIEM audit entry for a rules-by-filter request.
    /// </summary>
    /// <remarks>
    /// The caller identity is taken from the authenticated JWT. The user given in the request body is
    /// logged as well, since a portal application calls on behalf of its own users. All strings that
    /// do not come from the middleware itself are JSON-quoted, so they cannot add fields to the entry.
    /// </remarks>
    /// <param name="request">The rules-by-filter request as sent by the client.</param>
    /// <param name="requestId">The resolved request identifier.</param>
    /// <param name="caller">The authenticated principal of the caller, if any.</param>
    /// <param name="result">The outcome of the request: ok, rejected or error.</param>
    /// <param name="timestamp">The UTC time the request was received.</param>
    /// <returns>The entry as comma-separated <c>Key: value</c> pairs.</returns>
    internal static string BuildSiemEntry(RulesByFilterRequest request, string requestId, ClaimsPrincipal? caller,
        string result, DateTime timestamp)
    {
        string callerName = caller?.FindFirstValue(kCallerNameClaim) ?? caller?.Identity?.Name ?? "";
        int callerId = int.TryParse(caller?.FindFirstValue(kCallerIdClaim), out int parsedCallerId) ? parsedCallerId : 0;

        List<string> fields =
        [
            $"DateTime: {timestamp:O}",
            $"RequestId: {QuoteSiemValue(requestId)}",
            $"CallerName: {QuoteSiemValue(callerName)}",
            $"CallerId: {callerId}",
            $"UserID: {QuoteSiemValue(request.RequestContext.UserID)}",
            $"UserName: {QuoteSiemValue(request.RequestContext.UserName)}"
        ];
        if (request.Query.OwnerId is not null)
        {
            fields.Add($"OwnerId: {request.Query.OwnerId}");
        }
        if (request.Query.IpAddress is not null)
        {
            fields.Add($"IpAddress: {QuoteSiemValue(request.Query.IpAddress)}");
        }
        if (request.Query.RuleUid is not null)
        {
            string ruleUidPreview = request.Query.RuleUid[..Math.Min(
                request.Query.RuleUid.Length,
                RulesByFilterQuery.kMaxRuleUidLength)];
            fields.Add($"RuleUid: {QuoteSiemValue(ruleUidPreview)}");
            if (request.Query.RuleUid.Length > RulesByFilterQuery.kMaxRuleUidLength)
            {
                fields.Add($"RuleUidLength: {request.Query.RuleUid.Length}");
            }
        }
        if (request.Query.Filter is not null)
        {
            fields.Add("Filter: {"
                + $"MinPrefixLength: {request.Query.Filter.MinPrefixLength}, "
                + $"InField: {QuoteSiemValue(request.Query.Filter.InField)}, "
                + $"Action: {QuoteSiemValue(request.Query.Filter.Action)}"
                + "}");
        }
        List<string?>? ruleTypes = request.Options?.Filter?.RuleTypes;
        if (ruleTypes is not null)
        {
            // Bounded like the RuleUid: an oversized list is rejected, but must not flood the log either.
            IEnumerable<string> loggedRuleTypes = ruleTypes
                .Take(RuleTypeFilter.kMaxRuleTypeValues + 1)
                .Select(ruleType => QuoteSiemValue(ruleType?[..Math.Min(ruleType.Length, kMaxLoggedRuleTypeLength)]));
            fields.Add($"RuleTypes: [{string.Join(", ", loggedRuleTypes)}]");
        }
        fields.Add($"Result: {result}");

        return string.Join(", ", fields);
    }

    private static string QuoteSiemValue(string? value)
    {
        return System.Text.Json.JsonSerializer.Serialize(value ?? "", kSiemValueSerializerOptions);
    }

    /// <summary>
    /// Returns one page of the rules mapped to the owner. The page is cut from the ordered rule ids, so only the
    /// details of the rules of the page are fetched.
    /// </summary>
    private async Task<ListPage<RuleDetail>> FetchRulesByOwnerId(int ownerId, RulePage page,
        UserConfig userConfig)
    {
        List<long> orderedRuleIds = [.. (await GetRuleIdsByOwnerId(ownerId, page.RuleTypeFilters)).Distinct().Order()];
        ListPage<long> ruleIdPage = ListPage<long>.FromOrderedItems(orderedRuleIds, page.PageSize, page.Offset);
        return new ListPage<RuleDetail>(await GetRulesByIdsAsync(ruleIdPage.Items, userConfig), ruleIdPage.HasMore);
    }

    /// <summary>
    /// Returns one page of the current rules with the exact UID. The page is cut from ordered rule ids, so only the
    /// details of the rules of the page are fetched.
    /// </summary>
    private async Task<ListPage<RuleDetail>> FetchRulesByRuleUid(string ruleUid, RulePage page,
        UserConfig userConfig)
    {
        List<long> orderedRuleIds = [.. (await GetRuleIdsByRuleUid(ruleUid, page.RuleTypeFilters)).Distinct().Order()];
        ListPage<long> ruleIdPage = ListPage<long>.FromOrderedItems(orderedRuleIds, page.PageSize, page.Offset);
        return new ListPage<RuleDetail>(await GetRulesByIdsAsync(ruleIdPage.Items, userConfig), ruleIdPage.HasMore);
    }

    private async Task<List<RuleDetail>> GetRulesByIdsAsync(List<long> ruleIds, UserConfig userConfig)
    {
        if (ruleIds.Count == 0)
            return [];

        var query = RuleQueries.getRuleDetailsById;

        var variables = new
        {
            rule_ids = ruleIds
        };

        var result = await apiConnection.SendQueryAsync<List<Rule>>(query, variables);
        List<Rule> orderedRules = result.OrderBy(rule => rule.Id).ToList();
        return ConvertRuleList(orderedRules, userConfig);
    }

    private async Task<List<long>> GetRuleIdsByOwnerId(int ownerId, List<Dictionary<string, object>> ruleTypeFilters)
    {
        var query = RuleQueries.getRuleIdsByRuleOwner;

        var variables = new
        {
            ownerId,
            owner_mapping_source = OwnerMappingIdCustomField,
            rule_type_filters = ruleTypeFilters
        };

        var result = await apiConnection.SendQueryAsync<List<RuleOwnerItem>>(query, variables);

        return result
            .Select(r => r.RuleId)
            .ToList();
    }

    /// <summary>
    /// Gets the database ids of all current rules of the requested types whose UID exactly matches the supplied value.
    /// </summary>
    private async Task<List<long>> GetRuleIdsByRuleUid(string ruleUid, List<Dictionary<string, object>> ruleTypeFilters)
    {
        var query = RuleQueries.getRuleIdsByRuleUid;

        var variables = new
        {
            ruleUid,
            rule_type_filters = ruleTypeFilters
        };

        var result = await apiConnection.SendQueryAsync<List<RuleOwnerItem>>(query, variables);

        return result
            .Select(rule => rule.RuleId)
            .ToList();
    }

    /// <summary>
    /// Finds the rules matching an ip filter. Only the ids of the candidate rules are loaded at once; their details are
    /// loaded in chunks of <see cref="kRuleDetailChunkSize"/> rules, and loading stops as soon as the requested page and
    /// one further match are found.
    /// </summary>
    private async Task<ListPage<RuleDetail>> FilterRules(IPAddress ipAddress, string action, int minPrefix,
        string inField, RulePage page, UserConfig userConfig)
    {
        IpFilterHelper ipHelper = new IpFilterHelper();
        string? ruleAction = SanitizeRuleAction(action);
        List<RuleOwnerItem> candidates = await apiConnection.SendQueryAsync<List<RuleOwnerItem>>(RuleQueries.getRuleIdsByAction,
            new { rule_action = ruleAction, rule_type_filters = page.RuleTypeFilters });
        List<long> candidateIds = [.. candidates.Select(candidate => candidate.RuleId).Distinct().Order()];
        int neededMatches = (page.Offset ?? 0) + page.PageSize + 1;
        List<Rule> matches = [];

        foreach (long[] idChunk in candidateIds.Chunk(kRuleDetailChunkSize))
        {
            List<Rule> chunkRules = await apiConnection.SendQueryAsync<List<Rule>>(RuleQueries.getRuleDetailsById,
                new { rule_ids = idChunk.ToList(), rule_action = ruleAction, rule_type_filters = page.RuleTypeFilters });
            matches.AddRange(chunkRules.Where(rule => MatchesRuleIpFilter(rule, ipAddress, minPrefix, inField, ipHelper))
                .OrderBy(rule => rule.Id));
            if (matches.Count >= neededMatches)
            {
                break;
            }
        }

        ListPage<Rule> rulePage = ListPage<Rule>.FromOrderedItems(matches, page.PageSize, page.Offset);
        return new ListPage<RuleDetail>(ConvertRuleList(rulePage.Items, userConfig), rulePage.HasMore);
    }

    /// <summary>
    /// Checks the selected rule field for the IP address and both fields for minimum-prefix compliance.
    /// </summary>
    private static bool MatchesRuleIpFilter(Rule rule, IPAddress ipAddress, int minPrefix, string inField,
        IpFilterHelper ipHelper)
    {
        switch (inField)
        {
            case FilterFields.Source:
                {
                    IpFilterEvaluation sourceEvaluation = ipHelper.EvaluateField(ipAddress, minPrefix,
                        GetRuleNetworkObjects(rule, isSource: true));
                    if (sourceEvaluation != IpFilterEvaluation.Match)
                    {
                        return false;
                    }

                    return ipHelper.MeetsMinimumPrefix(minPrefix, GetRuleNetworkObjects(rule, isSource: false));
                }
            case FilterFields.Destination:
                {
                    IpFilterEvaluation destinationEvaluation = ipHelper.EvaluateField(ipAddress, minPrefix,
                        GetRuleNetworkObjects(rule, isSource: false));
                    if (destinationEvaluation != IpFilterEvaluation.Match)
                    {
                        return false;
                    }

                    return ipHelper.MeetsMinimumPrefix(minPrefix, GetRuleNetworkObjects(rule, isSource: true));
                }
            case FilterFields.Both:
                {
                    IpFilterEvaluation sourceEvaluation = ipHelper.EvaluateField(ipAddress, minPrefix,
                        GetRuleNetworkObjects(rule, isSource: true));
                    if (sourceEvaluation == IpFilterEvaluation.PrefixViolation)
                    {
                        return false;
                    }

                    IpFilterEvaluation destinationEvaluation = ipHelper.EvaluateField(ipAddress, minPrefix,
                        GetRuleNetworkObjects(rule, isSource: false));
                    return destinationEvaluation != IpFilterEvaluation.PrefixViolation &&
                           (sourceEvaluation == IpFilterEvaluation.Match ||
                            destinationEvaluation == IpFilterEvaluation.Match);
                }
            default:
                throw new ArgumentException($"Invalid InField: {inField}");
        }
    }

    /// <summary>
    /// Returns the flattened network objects with a known type from one side of a rule.
    /// </summary>
    private static List<NetworkObject> GetRuleNetworkObjects(Rule rule, bool isSource)
    {
        IEnumerable<NetworkLocation> locations = isSource ? rule.Froms : rule.Tos;
        return FlattenRuleNetworkObjects(locations.Select(location => location.Object));
    }

    private static List<RuleDetail> ConvertRuleList(List<Rule> inputList, UserConfig userConfig)
    {
        string notFound = RuleFieldSourceResolver.NotFoundValue;
        List<string> ownerCustomFieldKeys = CustomFieldResolver.NormalizeCustomFieldKeys(userConfig.GlobalConfig?.CustomFieldOwnerKey);
        List<string> changeIdCustomFieldKeys = CustomFieldResolver.NormalizeCustomFieldKeys(userConfig.GlobalConfig?.CustomFieldChangeIdKey);

        return inputList.Select(item =>
        {
            List<NetworkService> ruleServices = GetRuleServices(item.Services.Select(s => s.Content).ToList());

            return new RuleDetail
            {
                Uid = item.Uid ?? notFound,
                Manager = item.MgmtId.ToString(),
                RuleType = RuleTypeFilter.GetRuleType(item),
                Source = ConvertNetworkLocations(item.Froms),
                SourceShort = DisplaySourceOrDestinationPlain(item, isSource: true, userConfig),
                Destination = ConvertNetworkLocations(item.Tos),
                DestinationShort = DisplaySourceOrDestinationPlain(item, isSource: false, userConfig),
                Service = ConvertServices(ruleServices),
                ServiceShort = DisplayServicesPlain(ruleServices, item.ServiceNegated, userConfig),
                Translation = ConvertTranslation(item, userConfig),
                Name = item.Name ?? notFound,
                CreationDate = item.CreatedImport?.StartTime is DateTime created ? FWO.Basics.FwoTime.Iso(created) : notFound,
                LastHitDate = item.Metadata.LastHit is DateTime hit ? FWO.Basics.FwoTime.Iso(hit) : notFound,
                Action = item.Action,
                OwnerInformation = RuleFieldSourceResolver.ResolveOwnerInformation(item, ownerCustomFieldKeys),
                AdditionalInformation = RuleFieldSourceResolver.ResolveAdditionalInformation(item, changeIdCustomFieldKeys),
                Comment = item.Comment ?? notFound,
                Time = item.RuleTimes.Where(ruleTimeObject => ruleTimeObject.TimeObj is not null).Select(ruleTimeObject => ruleTimeObject.TimeObj!.Name).ToList()
            };
        }).ToList();
    }

    /// <summary>
    /// Returns the translated source, destination and service of a NAT rule, or null for any other rule.
    /// </summary>
    private static RuleTranslation? ConvertTranslation(Rule rule, UserConfig userConfig)
    {
        if (!RuleTypeFilter.IsNatRule(rule) || rule.TranslatedRule is null)
        {
            return null;
        }

        Rule translatedRule = rule.TranslatedRule;
        List<NetworkService> translatedServices = GetRuleServices(translatedRule.Services.Select(s => s.Content).ToList());
        return new RuleTranslation
        {
            Source = ConvertNetworkLocations(translatedRule.Froms),
            SourceShort = DisplaySourceOrDestinationPlain(translatedRule, isSource: true, userConfig),
            Destination = ConvertNetworkLocations(translatedRule.Tos),
            DestinationShort = DisplaySourceOrDestinationPlain(translatedRule, isSource: false, userConfig),
            Service = ConvertServices(translatedServices),
            ServiceShort = DisplayServicesPlain(translatedServices, translatedRule.ServiceNegated, userConfig)
        };
    }

    /// <summary>
    /// Returns the flattened network objects with a known type of one side of a rule.
    /// </summary>
    private static List<NetworkObjectCopy> ConvertNetworkLocations(IEnumerable<NetworkLocation> locations)
    {
        return FlattenRuleNetworkObjects(locations.Select(location => location.Object))
            .Select(networkObject => new NetworkObjectCopy
            {
                Name = networkObject.Name,
                Type = networkObject.Type.Name,
                Ip = DisplayBase.DisplayIp(networkObject.IP ?? "", networkObject.IpEnd ?? "")
            })
            .ToList();
    }

    /// <summary>
    /// Returns the services of a rule together with their group members.
    /// </summary>
    private static List<ServiceObject> ConvertServices(List<NetworkService> ruleServices)
    {
        return GetRuleServicesWithMembers(ruleServices)
            .Select(service => new ServiceObject
            {
                Name = service.Name,
                Protocol = service.Protocol?.Name ?? RuleFieldSourceResolver.NotFoundValue,
                Port = service.DestinationPort ?? -1,
                PortEnd = NormalizePortEnd(service.DestinationPort, service.DestinationPortEnd)
            })
            .ToList();
    }

    /// <summary>
    /// Returns a range end only when the service contains a distinct starting port and ending port.
    /// </summary>
    private static int? NormalizePortEnd(int? port, int? portEnd)
    {
        return port is null || portEnd is null || portEnd == UnsetPortEnd || portEnd == port
            ? null
            : portEnd;
    }

    private static string DisplaySourceOrDestinationPlain(Rule rule, bool isSource, UserConfig userConfig)
    {
        var result = new StringBuilder();

        if ((isSource && rule.SourceNegated) || (!isSource && rule.DestinationNegated))
        {
            result.AppendLine(userConfig.GetText("negated"));
        }

        IEnumerable<NetworkLocation> networkLocations = DeduplicateNetworkLocations(isSource ? rule.Froms : rule.Tos);

        string joined = string.Join(Environment.NewLine,
            networkLocations.Select(NetworkLocationToPlainText));

        result.Append(joined);

        return result.ToString();
    }

    private static IEnumerable<NetworkLocation> DeduplicateNetworkLocations(IEnumerable<NetworkLocation> networkLocations)
    {
        HashSet<string> seenLocations = [];

        foreach (NetworkLocation networkLocation in networkLocations)
        {
            NetworkObject networkObject = networkLocation.Object;
            string objectKey = networkObject.Id > 0
                ? networkObject.Id.ToString()
                : $"{networkObject.Type?.Name}|{networkObject.Name}|{networkObject.IP}|{networkObject.IpEnd}";

            if (seenLocations.Add(objectKey))
            {
                yield return networkLocation;
            }
        }
    }

    private static string NetworkLocationToPlainText(NetworkLocation networkLocation)
    {
        string userOutput = networkLocation.User?.Name ?? string.Empty;

        string objectOutput = networkLocation.Object?.Name ?? string.Empty;


        string nwLocation = DisplayNetworkLocationPlain(
            networkLocation,
            userOutput,
            objectOutput).ToString();

        return nwLocation;
    }

    private static StringBuilder DisplayNetworkLocationPlain(NetworkLocation userNetworkObject, string userName,
        string objName)
    {
        var result = new StringBuilder();

        if (userNetworkObject.User?.Id > 0)
        {
            result.Append($"{userName}@");
        }

        result.Append(objName);

        if (userNetworkObject.Object.Type.Name != ObjectType.Group)
        {
            bool showIpInBrackets = true;

            result.Append(
                NwObjDisplay.DisplayIp(
                    userNetworkObject.Object.IP,
                    userNetworkObject.Object.IpEnd,
                    userNetworkObject.Object.Type.Name,
                    showIpInBrackets));
        }

        return result;
    }

    private static string DisplayServicesPlain(IEnumerable<NetworkService> services, bool serviceNegated, UserConfig userConfig)
    {
        StringBuilder result = new();
        if (serviceNegated)
        {
            result.AppendLine(userConfig.GetText("negated") + "<br>");
        }

        string joined = string.Join(Environment.NewLine,
            services.Select(service => DisplayBase.DisplayService(service, false, service.Name).ToString()));
        result.Append(joined);

        return result.ToString();
    }

    private static List<NetworkObject> FlattenRuleNetworkObjects(IEnumerable<NetworkObject> list)
    {
        return NetworkObject.FlattenRuleNetworkObjects(list)
            .Where(HasType)
            .Distinct()
            .ToList();
    }

    private static List<NetworkService> GetRuleServices(List<NetworkService> list)
    {
        return list
            .Where(HasType)
            .Distinct()
            .ToList();
    }

    private static List<NetworkService> GetRuleServicesWithMembers(List<NetworkService> list)
    {
        return list
            .Concat(NetworkService.FlattenRuleServices(list))
            .Where(HasType)
            .Distinct()
            .ToList();
    }

    private static bool HasType(NetworkObject networkObject)
    {
        return !string.IsNullOrWhiteSpace(networkObject.Type?.Name);
    }

    private static bool HasType(NetworkService networkService)
    {
        return !string.IsNullOrWhiteSpace(networkService.Type?.Name);
    }

    private static string? SanitizeRuleAction(string action)
    {
        string? ruleAction = null;
        switch (action)
        {
            case RuleActions.Accept:
            case RuleActions.Deny:
                ruleAction = action;
                break;
            case RuleActions.Any:
            default: break;
        }

        return ruleAction;
    }

    /// <summary>
    /// Page of the rule result requested by the caller.
    /// </summary>
    /// <param name="PageSize">Number of rules in the page.</param>
    /// <param name="Offset">Number of rules skipped before the page; null skips none.</param>
    /// <param name="RuleTypeFilters">Hasura boolean expressions on the rule table selecting the requested rule
    /// types, combined with <c>_and</c>; applied in the query, so before paging.</param>
    private sealed record RulePage(int PageSize, int? Offset, List<Dictionary<string, object>> RuleTypeFilters);

    private static class FilterFields
    {
        public const string Source = "source";
        public const string Destination = "destination";
        public const string Both = "both";
    }
}

#pragma warning disable CS1591
public sealed class IpFilterHelper
{
    private readonly NetworkObjectRangeAnalyzer _rangeAnalyzer = new();

    public IpFilterEvaluation EvaluateField(IPAddress ipAddress, int minPrefix, List<NetworkObject> objects)
    {
        return _rangeAnalyzer.EvaluateIpFilter(ipAddress, minPrefix, objects);
    }

    public bool MeetsMinimumPrefix(int minPrefix, List<NetworkObject> objects)
    {
        return _rangeAnalyzer.MeetsMinimumPrefix(minPrefix, objects);
    }
}

public class RulesByFilterRequest
{
    public RequestContext RequestContext { get; set; } = new();
    public RulesByFilterQuery Query { get; set; } = new();

    /// <summary>
    /// Optional paging and filter options. Defaults to {}; an explicit null is treated like the default.
    /// </summary>
    [JsonPropertyName("options")]
    public RulesByFilterOptions? Options { get; set; } = new();
}

/// <summary>
/// Paging and filter options of the rules-by-filter lookup. Rules are ordered by rule id.
/// </summary>
public class RulesByFilterOptions
{
    /// <summary>
    /// Optional result filter, applied before paging. Defaults to {}; an explicit null is treated like the default.
    /// </summary>
    [JsonPropertyName("filter")]
    public RulesByFilterOptionsFilter? Filter { get; set; } = new();

    /// <summary>
    /// Maximum number of rules returned, between 1 and the configured <c>maxRestResponseObjectLimit</c>
    /// (default 10000). Omitted or null returns a page of that size; the <c>X-Has-More</c> response header tells
    /// whether further rules follow.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    /// <summary>
    /// Number of rules skipped before the first returned rule, at least 0. Omitted or null skips no rule.
    /// </summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }
}

/// <summary>
/// Result filter of the rules-by-filter lookup. It applies to every selector (<c>OwnerId</c>, <c>IpAddress</c>
/// and <c>RuleUid</c>) and is applied before paging.
/// </summary>
public class RulesByFilterOptionsFilter
{
    /// <summary>
    /// Rule types to return: <c>"access"</c> and/or <c>"nat"</c> (lower case), 1 to
    /// <see cref="RuleTypeFilter.kMaxRuleTypeValues"/> values; matches the <c>ruleType</c> of the returned rules.
    /// Omitted or null returns access rules only, so NAT rules are only returned when <c>"nat"</c> is listed.
    /// NAT rules carry their translated source, destination and service in <c>translation</c>.
    /// An empty list or any other value is rejected with 400.
    /// </summary>
    [JsonPropertyName("ruleTypes")]
    public List<string?>? RuleTypes { get; set; }
}

public class RulesByFilterQuery
{
    /// <summary>
    /// Maximum length of the exact rule UID selector.
    /// </summary>
    public const int kMaxRuleUidLength = 256;

    public int? OwnerId { get; set; }
    public string? IpAddress { get; set; }

    /// <summary>
    /// Exact rule UID selector of at most <see cref="kMaxRuleUidLength"/> characters.
    /// Null, empty or whitespace is treated as not supplied.
    /// </summary>
    public string? RuleUid { get; set; }

    public RuleFilter? Filter { get; set; }
}

public class RuleFilter
{
    [JsonRequired]
    public int MinPrefixLength { get; set; }
    public string InField { get; set; } = "";
    public string Action { get; set; } = "";
}

public class RequestContext
{
    public string UserName { get; set; } = "";
    public string UserID { get; set; } = "";
}

public class RuleOwnerItem
{
    [JsonProperty("rule_id")] public long RuleId { get; set; }
}
#pragma warning restore CS1591

using System.Net;
using System.Net.Sockets;
using FWO.Basics;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Schema = FWO.Middleware.Server.Requests.GetFlowsByFilterValidationSchema;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Validates a <see cref="GetFlowsByFilterRequest"/> completely and reports every detected key-level error in
/// one result.
/// </summary>
public static class GetFlowsByFilterRequestValidator
{
    private static readonly List<string> kInFieldValues = [FlowIpFilter.kSource, FlowIpFilter.kDestination, FlowIpFilter.kBoth];
    private static readonly List<string> kActionValues = [RuleActions.Accept, RuleActions.Deny, RuleActions.Any];

    /// <summary>
    /// Validates the whole request without stopping at the first error.
    /// </summary>
    /// <param name="request">Request to validate.</param>
    /// <param name="maxLimit">Maximum page size.</param>
    /// <returns>All detected errors; empty when the request is valid.</returns>
    public static RequestValidationErrorResponse Validate(GetFlowsByFilterRequest request, int maxLimit)
    {
        RequestValidationErrorResponse result = new();
        ValidateTextLength(request.RequestContext.UserName, Schema.kUserNamePath, result);
        ValidateTextLength(request.RequestContext.UserID, Schema.kUserIdPath, result);
        ValidateQuery(request.Query, result);
        if (request.Query.Filter != null)
        {
            ValidateFilter(request.Query.Filter, result);
        }
        ValidatePaging(request.Options, maxLimit, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.AdditionalData, Schema.kRootPath, Schema.RootKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Query.AdditionalData, Schema.kQueryPath, Schema.QueryKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Query.Filter?.AdditionalData, Schema.kFilterPath, Schema.FilterKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.AdditionalData, Schema.kOptionsPath, Schema.OptionsKeys, result);
        return result;
    }

    /// <summary>
    /// Parses the ip address selector.
    /// </summary>
    /// <param name="ipAddress">Address as sent by the caller.</param>
    /// <param name="parsedIpAddress">The parsed address, or null when it is no IPv4 address.</param>
    /// <returns>True for an IPv4 address without mask.</returns>
    public static bool TryParseIpAddress(string? ipAddress, out IPAddress? parsedIpAddress)
    {
        bool isIpv4 = IPAddress.TryParse(ipAddress, out parsedIpAddress) && parsedIpAddress.AddressFamily == AddressFamily.InterNetwork;
        parsedIpAddress = isIpv4 ? parsedIpAddress : null;
        return isIpv4;
    }

    private static void ValidateQuery(GetFlowsByFilterQuery query, RequestValidationErrorResponse result)
    {
        bool hasIpAddress = !string.IsNullOrWhiteSpace(query.IpAddress);
        bool hasRuleUid = !string.IsNullOrWhiteSpace(query.RuleUid);
        int selectorCount = Convert.ToInt32(query.OwnerId != null) + Convert.ToInt32(hasIpAddress) + Convert.ToInt32(hasRuleUid);
        if (selectorCount != 1)
        {
            AddError(result, Schema.kQueryPath, $"'{Schema.kQueryPath}' must contain exactly one of 'ownerId', 'ipAddress' and 'ruleUid'. " +
                $"Valid keys: {AggregatedRequestKeyValidation.DescribeKeys(Schema.QueryKeys)}");
        }

        if (query.OwnerId <= 0)
        {
            AddError(result, Schema.kOwnerIdPath, $"'{Schema.kOwnerIdPath}' is invalid. {Schema.Describe(Schema.QueryKeys, Schema.kOwnerIdPath)}");
        }
        if (hasIpAddress && !TryParseIpAddress(query.IpAddress, out _))
        {
            AddError(result, Schema.kIpAddressPath, $"'{Schema.kIpAddressPath}' is invalid. {Schema.Describe(Schema.QueryKeys, Schema.kIpAddressPath)}");
        }
        ValidateTextLength(query.RuleUid, Schema.kRuleUidPath, result);
    }

    private static void ValidateFilter(FlowIpFilter filter, RequestValidationErrorResponse result)
    {
        if (filter.MinPrefixLength is < 0 or > FlowIpFilter.kMaxPrefixLength)
        {
            AddFilterError(Schema.kMinPrefixLengthPath, result);
        }
        if (!kInFieldValues.Contains(filter.InField))
        {
            AddFilterError(Schema.kInFieldPath, result);
        }
        if (!kActionValues.Contains(filter.Action))
        {
            AddFilterError(Schema.kActionPath, result);
        }
    }

    private static void ValidatePaging(GetFlowsByFilterOptions options, int maxLimit, RequestValidationErrorResponse result)
    {
        if (!ListPaging.IsValidLimit(options.Limit, maxLimit))
        {
            AddError(result, Schema.kLimitPath, ListPaging.BuildLimitError(Schema.kLimitPath, maxLimit));
        }
        if (!ListPaging.IsValidOffset(options.Offset))
        {
            AddError(result, Schema.kOffsetPath, ListPaging.BuildOffsetError(Schema.kOffsetPath));
        }
    }

    private static void ValidateTextLength(string? value, string path, RequestValidationErrorResponse result)
    {
        if (value?.Length > GetFlowsByFilterQuery.kMaxTextLength)
        {
            AddError(result, path, $"'{path}' must not be longer than {GetFlowsByFilterQuery.kMaxTextLength} characters.");
        }
    }

    private static void AddFilterError(string path, RequestValidationErrorResponse result)
    {
        AddError(result, path, $"'{path}' is invalid. {Schema.Describe(Schema.FilterKeys, path)}");
    }

    private static void AddError(RequestValidationErrorResponse result, string path, string message)
    {
        result.Errors.Add(AggregatedRequestKeyValidation.BuildError(path, message));
    }
}

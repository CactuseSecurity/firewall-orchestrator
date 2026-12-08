using FWO.Data.Middleware;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Schema = FWO.Middleware.Server.Requests.ResolveAddressZonesValidationSchema;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Validates a <see cref="ResolveAddressZonesRequest"/> completely and reports every detected key-level error in one result.
/// </summary>
public static class ResolveAddressZonesRequestValidator
{
    /// <summary>
    /// Validates the whole request without stopping at the first error.
    /// </summary>
    /// <param name="request">Request to validate, or null when no body was supplied.</param>
    /// <param name="maxLimit">Maximum page size, see <see cref="ListPaging.GetMaxObjectLimit"/>.</param>
    /// <returns>All detected errors; empty when the request is valid.</returns>
    public static RequestValidationErrorResponse Validate(ResolveAddressZonesRequest? request, int maxLimit)
    {
        RequestValidationErrorResponse result = new();
        if (request == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kRootPath,
                $"{Schema.kEndpointName} requires a request body. Valid root keys: " +
                AggregatedRequestKeyValidation.DescribeKeys(Schema.RootKeys)));
            return result;
        }

        ValidateAddresses(request.Addresses, result);
        ValidatePaging(request.Options, maxLimit, result);
        ValidateFilter(request.Options.Filter, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.AdditionalData, Schema.kRootPath, Schema.RootKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.AdditionalData, Schema.kOptionsPath, Schema.OptionsKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.Filter?.AdditionalData, Schema.kFilterPath, Schema.FilterKeys, result);
        return result;
    }

    /// <summary>
    /// Rejects a missing, empty or oversized address list and validates every entry under its own request path.
    /// </summary>
    private static void ValidateAddresses(List<AddressInputRequest?>? addresses, RequestValidationErrorResponse result)
    {
        string path = Schema.kAddressesPath;
        if (addresses == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(path, $"'{path}' is required. {Schema.kAddressesDescription}"));
            return;
        }
        if (addresses.Count == 0)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(path, $"'{path}' must not be empty. {Schema.kAddressesDescription}"));
        }
        if (addresses.Count > ResolveAddressZonesParameters.kMaxAddresses)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(path, $"'{path}' has too many entries. {Schema.kAddressesDescription}"));
        }
        for (int index = 0; index < addresses.Count; index++)
        {
            AddressInputRequestValidator.Validate(addresses[index], $"{path}[{index}]", result);
        }
    }

    private static void ValidatePaging(ResolveAddressZonesRequestOptions options, int maxLimit, RequestValidationErrorResponse result)
    {
        if (!ListPaging.IsValidLimit(options.Limit, maxLimit))
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kLimitPath, ListPaging.BuildLimitError(Schema.kLimitPath, maxLimit)));
        }
        if (!ListPaging.IsValidOffset(options.Offset))
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kOffsetPath, ListPaging.BuildOffsetError(Schema.kOffsetPath)));
        }
    }

    /// <summary>
    /// Rejects filter values that can never match: a negative address index, a zone id that is not positive and a zone
    /// name that is empty or too long. Omitted or null filter keys apply no restriction and are not checked.
    /// </summary>
    private static void ValidateFilter(ResolveAddressZonesFilter? filter, RequestValidationErrorResponse result)
    {
        if (filter == null)
        {
            return;
        }
        if (filter.AddressIndex < 0)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kAddressIndexFilterPath,
                $"'{Schema.kAddressIndexFilterPath}' is invalid. {Schema.kAddressIndexFilterDescription}"));
        }
        if (filter.ZoneId <= 0)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kZoneIdFilterPath,
                $"'{Schema.kZoneIdFilterPath}' is invalid. {Schema.kZoneIdFilterDescription}"));
        }
        if (filter.ZoneName != null
            && (string.IsNullOrWhiteSpace(filter.ZoneName) || filter.ZoneName.Length > ResolveAddressZonesFilter.kMaxZoneNameLength))
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kZoneNameFilterPath,
                $"'{Schema.kZoneNameFilterPath}' is invalid. {Schema.kZoneNameFilterDescription}"));
        }
    }
}

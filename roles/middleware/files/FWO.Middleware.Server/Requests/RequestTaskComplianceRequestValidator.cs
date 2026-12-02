using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Schema = FWO.Middleware.Server.Requests.RequestTaskComplianceValidationSchema;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Validates a <see cref="RequestTaskComplianceRequest"/> completely and reports every detected key-level error in one result.
/// </summary>
public static class RequestTaskComplianceRequestValidator
{
    /// <summary>
    /// Validates the whole request without stopping at the first error.
    /// </summary>
    /// <param name="request">Request to validate, or null when no body was supplied.</param>
    /// <param name="maxLimit">Maximum page size, see <see cref="ListPaging.GetMaxObjectLimit"/>.</param>
    /// <returns>All detected errors; empty when the request is valid.</returns>
    public static RequestValidationErrorResponse Validate(RequestTaskComplianceRequest? request, int maxLimit)
    {
        RequestValidationErrorResponse result = new();
        if (request == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kRootPath,
                $"{Schema.kEndpointName} requires a request body. Valid root keys: " +
                AggregatedRequestKeyValidation.DescribeKeys(Schema.RootKeys)));
            return result;
        }

        ValidateTicketId(request, result);
        ValidatePaging(request.Options, maxLimit, result);
        ValidateFilter(request.Options.Filter, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.AdditionalData, Schema.kRootPath, Schema.RootKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.AdditionalData, Schema.kOptionsPath, Schema.OptionsKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.Filter?.AdditionalData, Schema.kFilterPath, Schema.FilterKeys, result);
        return result;
    }

    /// <summary>
    /// Builds the error reported for a well-formed ticket id that names no ticket the caller may access.
    /// The same error is used for a ticket that does not exist, so the answer does not tell which tickets exist.
    /// </summary>
    /// <param name="ticketId">Ticket id the caller supplied.</param>
    public static RequestValidationErrorResponse BuildUnknownTicketError(long ticketId)
    {
        RequestValidationErrorResponse result = new();
        result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kTicketIdPath, Schema.DescribeUnknownTicket(ticketId)));
        return result;
    }

    private static void ValidateTicketId(RequestTaskComplianceRequest request, RequestValidationErrorResponse result)
    {
        if (request.TicketId == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kTicketIdPath, $"'{Schema.kTicketIdPath}' is required."));
        }
        else if (request.TicketId <= 0)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kTicketIdPath, $"'{Schema.kTicketIdPath}' must be greater than 0."));
        }
    }

    private static void ValidatePaging(RequestTaskComplianceRequestOptions options, int maxLimit, RequestValidationErrorResponse result)
    {
        if (!ListPaging.IsValidLimit(options.Limit, maxLimit))
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kLimitPath,
                $"'{Schema.kLimitPath}' must be between 1 and {maxLimit} when supplied. {Schema.kLimitDescription}"));
        }
        if (!ListPaging.IsValidOffset(options.Offset))
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kOffsetPath, ListPaging.BuildOffsetError(Schema.kOffsetPath)));
        }
    }

    private static void ValidateFilter(RequestTaskComplianceFilter? filter, RequestValidationErrorResponse result)
    {
        if (filter?.Reason != null && filter.Reason.Length > RequestTaskComplianceFilter.kMaxReasonLength)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kReasonFilterPath,
                $"'{Schema.kReasonFilterPath}' is too long. {Schema.kReasonFilterDescription}"));
        }
    }
}

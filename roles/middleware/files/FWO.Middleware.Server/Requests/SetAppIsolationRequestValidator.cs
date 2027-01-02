using FWO.Middleware.Server.Responses;
using Schema = FWO.Middleware.Server.Requests.SetAppIsolationValidationSchema;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Validates a <see cref="SetAppIsolationRequest"/> completely and reports every detected key-level error in one result.
/// </summary>
public static class SetAppIsolationRequestValidator
{
    /// <summary>
    /// Validates the whole request without stopping at the first error.
    /// </summary>
    /// <param name="request">Request to validate, or null when no body was supplied.</param>
    /// <returns>All detected errors; empty when the request is valid.</returns>
    public static RequestValidationErrorResponse Validate(SetAppIsolationRequest? request)
    {
        RequestValidationErrorResponse result = new();
        if (request == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kRootPath,
                $"{Schema.kEndpointName} requires a request body. Valid root keys: " + AggregatedRequestKeyValidation.DescribeKeys(Schema.RootKeys)));
            return result;
        }
        if (request.OwnerId == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kOwnerIdPath, $"'{Schema.kOwnerIdPath}' is required. {Schema.kOwnerIdDescription}"));
        }
        else if (request.OwnerId <= 0)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kOwnerIdPath, $"'{Schema.kOwnerIdPath}' must be greater than 0. {Schema.kOwnerIdDescription}"));
        }
        if (request.Isolate == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kIsolatePath, $"'{Schema.kIsolatePath}' is required. {Schema.kIsolateDescription}"));
        }
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.AdditionalData, Schema.kRootPath, Schema.RootKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.AdditionalData, Schema.kOptionsPath, Schema.OptionsKeys, result);
        return result;
    }

    /// <summary>
    /// Builds the error reported for a well-formed owner id that names no owner with an external app id. Whether it exists
    /// can only be answered by the API, so it is raised after the key-level validation, in the same shape.
    /// </summary>
    public static RequestValidationErrorResponse BuildUnknownOwnerError(int ownerId)
    {
        RequestValidationErrorResponse result = new();
        result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kOwnerIdPath, Schema.DescribeUnknownOwner(ownerId)));
        return result;
    }
}

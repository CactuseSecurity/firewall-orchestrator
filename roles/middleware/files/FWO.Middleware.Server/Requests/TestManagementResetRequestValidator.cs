using FWO.Data.Middleware;
using FWO.Middleware.Server.Responses;
using Schema = FWO.Middleware.Server.Requests.TestManagementResetValidationSchema;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Validates the requests of the removal of FWO's objects from a test management completely and reports every detected
/// key-level error in one result.
/// </summary>
public static class TestManagementResetRequestValidator
{
    /// <summary>Validates a preview request without stopping at the first error.</summary>
    /// <param name="request">Request to validate, or null when no body was supplied.</param>
    /// <returns>All detected errors; empty when the request is valid.</returns>
    public static RequestValidationErrorResponse ValidatePreview(TestManagementResetPreviewRequest? request)
    {
        RequestValidationErrorResponse result = new();
        if (request == null)
        {
            result.Errors.Add(MissingBody(Schema.PreviewRootKeys));
            return result;
        }
        AddManagementIdErrors(request.ManagementId, result);
        if (request.Options.Limit is int limit && (limit < 1 || limit > TestManagementResetLimits.kMaxPreviewLimit))
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kLimitPath, $"'{Schema.kLimitPath}' is out of range. {Schema.kLimitDescription}"));
        }
        if (request.Options.Offset < 0)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kOffsetPath, $"'{Schema.kOffsetPath}' must not be negative. {Schema.kOffsetDescription}"));
        }
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.AdditionalData, Schema.kRootPath, Schema.PreviewRootKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.AdditionalData, Schema.kOptionsPath, Schema.PreviewOptionsKeys, result);
        return result;
    }

    /// <summary>Validates a removal request without stopping at the first error.</summary>
    /// <param name="request">Request to validate, or null when no body was supplied.</param>
    /// <returns>All detected errors; empty when the request is valid.</returns>
    public static RequestValidationErrorResponse ValidateExecute(TestManagementResetExecuteRequest? request)
    {
        RequestValidationErrorResponse result = new();
        if (request == null)
        {
            result.Errors.Add(MissingBody(Schema.ExecuteRootKeys));
            return result;
        }
        AddManagementIdErrors(request.ManagementId, result);
        if (string.IsNullOrEmpty(request.ConfirmName) || request.ConfirmName.Length > TestManagementResetLimits.kMaxConfirmNameLength)
        {
            string problem = request.ConfirmName == null ? "is required" : "must not be empty or longer than allowed";
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kConfirmNamePath, $"'{Schema.kConfirmNamePath}' {problem}. {Schema.kConfirmNameDescription}"));
        }
        AddObjectIdErrors(request.ObjectIds, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.AdditionalData, Schema.kRootPath, Schema.ExecuteRootKeys, result);
        AggregatedRequestKeyValidation.AddUnsupportedKeyErrors(request.Options.AdditionalData, Schema.kOptionsPath, Schema.ExecuteOptionsKeys, result);
        return result;
    }

    /// <summary>The error of a well-formed management id that names no management that may be reset.</summary>
    public static RequestValidationErrorResponse BuildNotATestManagementError(int managementId) =>
        Single(Schema.kManagementIdPath, Schema.DescribeNotATestManagement(managementId));

    /// <summary>The error of a confirmation that does not name the management.</summary>
    public static RequestValidationErrorResponse BuildConfirmNameMismatchError() =>
        Single(Schema.kConfirmNamePath, Schema.DescribeConfirmNameMismatch());

    private static RequestValidationErrorResponse Single(string path, string message)
    {
        RequestValidationErrorResponse result = new();
        result.Errors.Add(AggregatedRequestKeyValidation.BuildError(path, message));
        return result;
    }

    private static RequestValidationError MissingBody(IReadOnlyList<RequestKeyDefinition> rootKeys) =>
        AggregatedRequestKeyValidation.BuildError(Schema.kRootPath,
            $"{Schema.kEndpointName} requires a request body. Valid root keys: " + AggregatedRequestKeyValidation.DescribeKeys(rootKeys));

    private static void AddManagementIdErrors(int? managementId, RequestValidationErrorResponse result)
    {
        if (managementId == null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kManagementIdPath, $"'{Schema.kManagementIdPath}' is required. {Schema.kManagementIdDescription}"));
        }
        else if (managementId <= 0)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kManagementIdPath, $"'{Schema.kManagementIdPath}' must be greater than 0. {Schema.kManagementIdDescription}"));
        }
    }

    private static void AddObjectIdErrors(List<string>? objectIds, RequestValidationErrorResponse result)
    {
        string? problem = objectIds switch
        {
            null => "is required",
            { Count: 0 } => "must not be empty",
            { Count: > TestManagementResetLimits.kMaxResetObjects } => "holds too many ids",
            _ => null
        };
        if (problem != null)
        {
            result.Errors.Add(AggregatedRequestKeyValidation.BuildError(Schema.kObjectIdsPath, $"'{Schema.kObjectIdsPath}' {problem}. {Schema.kObjectIdsDescription}"));
            return;
        }
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (int index = 0; index < objectIds!.Count; index++)
        {
            string id = objectIds[index];
            string? itemProblem = null;
            if (string.IsNullOrWhiteSpace(id) || id.Length > TestManagementResetLimits.kMaxObjectIdLength)
            {
                itemProblem = "is empty or too long";
            }
            else if (!seen.Add(id))
            {
                itemProblem = "repeats an earlier id";
            }
            if (itemProblem != null)
            {
                string path = $"{Schema.kObjectIdsPath}[{index}]";
                result.Errors.Add(AggregatedRequestKeyValidation.BuildError(path, $"'{path}' {itemProblem}. {Schema.kObjectIdsDescription}"));
            }
        }
    }
}

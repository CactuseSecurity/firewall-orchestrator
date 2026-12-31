using FWO.Data.Middleware;
using FWO.Middleware.Server.Responses;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Validates a request to check or generate a time object name and returns every error found, each with its request path.
/// </summary>
public static class TimeObjectNameParametersValidator
{
    private const string kNamePath = "name";
    private const string kEndTimePath = "endTime";
    private const string kOriginPath = "origin";
    private const string kTicketIdPath = "ticketId";
    private const string kModellingTimeObjectIdPath = "modellingTimeObjectId";
    private const string kReservedNamesPath = "reservedNames";
    private const string kOptionsPath = "options";

    /// <summary>Validates the request.</summary>
    /// <param name="parameters">The request body.</param>
    /// <returns>All errors found; none if the request is valid.</returns>
    public static RequestValidationErrorResponse Validate(TimeObjectNameParameters? parameters)
    {
        RequestValidationErrorResponse result = new();
        if (parameters == null)
        {
            result.Errors.Add(BuildError("", "timeObjectName requires a request body."));
            return result;
        }
        ValidateNameLength(parameters.Name, kNamePath, result);
        if (parameters.StartTime > parameters.EndTime)
        {
            result.Errors.Add(BuildError(kEndTimePath, $"'{kEndTimePath}' must not be before 'startTime'."));
        }
        if (!Enum.IsDefined(parameters.Origin))
        {
            result.Errors.Add(BuildError(kOriginPath, $"'{kOriginPath}' must be Requester, Approver, Modelling or Planner."));
        }
        ValidatePositive(parameters.TicketId, kTicketIdPath, result);
        ValidatePositive(parameters.ModellingTimeObjectId, kModellingTimeObjectIdPath, result);
        ValidateReservedNames(parameters.ReservedNames, result);
        if (parameters.Options == null)
        {
            result.Errors.Add(BuildError(kOptionsPath, $"'{kOptionsPath}' must be an object; omit it for no options."));
        }
        return result;
    }

    private static void ValidateReservedNames(List<TimeObjectNameEntry>? reservedNames, RequestValidationErrorResponse result)
    {
        if (reservedNames == null)
        {
            result.Errors.Add(BuildError(kReservedNamesPath, $"'{kReservedNamesPath}' must be a list; omit it for none."));
            return;
        }
        if (reservedNames.Count > TimeObjectNameParameters.kMaxReservedNames)
        {
            result.Errors.Add(BuildError(kReservedNamesPath,
                $"'{kReservedNamesPath}' must not contain more than {TimeObjectNameParameters.kMaxReservedNames} entries."));
        }
        for (int index = 0; index < Math.Min(reservedNames.Count, TimeObjectNameParameters.kMaxReservedNames); index++)
        {
            string path = $"{kReservedNamesPath}[{index}].{kNamePath}";
            if (string.IsNullOrWhiteSpace(reservedNames[index]?.Name))
            {
                result.Errors.Add(BuildError(path, $"'{path}' must not be empty."));
                continue;
            }
            ValidateNameLength(reservedNames[index].Name, path, result);
        }
    }

    private static void ValidateNameLength(string? name, string path, RequestValidationErrorResponse result)
    {
        if (name?.Length > TimeObjectNameParameters.kMaxInputNameLength)
        {
            result.Errors.Add(BuildError(path, $"'{path}' must not exceed {TimeObjectNameParameters.kMaxInputNameLength} characters."));
        }
    }

    private static void ValidatePositive(long? id, string path, RequestValidationErrorResponse result)
    {
        if (id is <= 0)
        {
            result.Errors.Add(BuildError(path, $"'{path}' must be a positive id; omit it for none."));
        }
    }

    private static RequestValidationError BuildError(string path, string message) => new() { Path = path, Message = message };
}

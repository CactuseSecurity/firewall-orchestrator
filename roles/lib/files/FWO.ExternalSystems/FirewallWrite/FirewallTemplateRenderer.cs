using FWO.Basics.Exceptions;
using FWO.Data.DeviceSpecificSettings;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Replaces the placeholders of an endpoint and a body template with the values of a step. Values are inserted in one
    /// pass and with '@' escaped, so data from the implementation task can never introduce a placeholder. The result
    /// is checked for unresolved placeholders and valid JSON before anything is sent.
    /// </summary>
    public static partial class FirewallTemplateRenderer
    {
        private const string kAtSign = "@";
        private const string kJsonEscapedAtSign = "\\u0040";
        private const string kRuntimeValidationValue = "0";

        [GeneratedRegex("@@[A-Z0-9_]+@@")]
        private static partial Regex PlaceholderPattern();

        /// <summary>
        /// Renders one step. Placeholders resolved by the vendor client at execution time
        /// (<see cref="FirewallWritePlaceholders.RuntimePlaceholders"/>) are kept.
        /// </summary>
        /// <exception cref="ConfigException">Thrown for an invalid endpoint, an unresolved placeholder or an invalid JSON body.</exception>
        /// <exception cref="FirewallWriteException">Thrown if the template needs a placeholder that has no value for the step.</exception>
        public static RenderedFirewallRequest Render(FirewallWriteStep step, string endpointSetting, string bodyTemplate)
        {
            ArgumentNullException.ThrowIfNull(step);
            FirewallWriteEndpoint endpoint = ParseEndpoint(step.Operation, endpointSetting);
            EnsureRequiredPlaceholdersUsed(step, endpoint.Path, bodyTemplate);

            List<string> unresolved = [];
            List<FirewallPlaceholderValue> withoutValue = [];
            string path = Replace(endpoint.Path, step.Values, EncodeForPath, unresolved, withoutValue);
            string? body = string.IsNullOrWhiteSpace(bodyTemplate) ? null : Replace(bodyTemplate, step.Values, EncodeForJson, unresolved, withoutValue);

            EnsureValuesPresent(step.Operation, withoutValue);
            List<string> missing = [.. unresolved.Where(placeholder => !FirewallWritePlaceholders.RuntimePlaceholders.Contains(placeholder)).Distinct()];
            if (missing.Count > 0)
            {
                throw new ConfigException($"Template error in {step.Operation}. Unhandled placeholder found: {string.Join(", ", missing)}.");
            }

            if (body != null)
            {
                CheckJson(step.Operation, ReplaceRuntimePlaceholdersForValidation(body));
            }
            return new RenderedFirewallRequest { Step = step, Method = endpoint.Method, Path = path, Body = body };
        }

        /// <summary>
        /// Resolves the runtime placeholders of a rendered request with values read from the firewall, then checks again
        /// that no placeholder is left and the body is valid JSON.
        /// </summary>
        /// <exception cref="ConfigException">Thrown for an unresolved placeholder or an invalid JSON body.</exception>
        public static void ResolveRuntimePlaceholders(RenderedFirewallRequest request, IReadOnlyDictionary<string, FirewallPlaceholderValue> values)
        {
            ArgumentNullException.ThrowIfNull(request);
            List<string> unresolved = [];
            List<FirewallPlaceholderValue> withoutValue = [];
            request.Path = Replace(request.Path, values, EncodeForPath, unresolved, withoutValue);
            if (request.Body != null)
            {
                request.Body = Replace(request.Body, values, EncodeForJson, unresolved, withoutValue);
            }
            EnsureValuesPresent(request.Operation, withoutValue);
            EnsureResolved(request, unresolved);
        }

        /// <summary>Checks that a request contains no placeholder any more and has a valid JSON body.</summary>
        /// <exception cref="ConfigException">Thrown for an unresolved placeholder or an invalid JSON body.</exception>
        public static void EnsureResolved(RenderedFirewallRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            List<string> unresolved = [.. PlaceholderPattern().Matches(request.Path).Select(match => match.Value)];
            if (request.Body != null)
            {
                unresolved.AddRange(PlaceholderPattern().Matches(request.Body).Select(match => match.Value));
            }
            EnsureResolved(request, unresolved);
        }

        /// <summary>Whether the rendered request still contains the given runtime placeholder.</summary>
        public static bool Contains(RenderedFirewallRequest request, string placeholder)
        {
            return request.Path.Contains(placeholder) || (request.Body?.Contains(placeholder) ?? false);
        }

        private static void EnsureResolved(RenderedFirewallRequest request, List<string> unresolved)
        {
            if (unresolved.Count > 0)
            {
                throw new ConfigException($"Template error in {request.Operation}. Unhandled placeholder found: {string.Join(", ", unresolved.Distinct())}.");
            }
            if (request.Body != null)
            {
                CheckJson(request.Operation, request.Body);
            }
        }

        /// <summary>
        /// Fails if the endpoint or body template does not use a placeholder the step requires, so that a requested part of
        /// the change is never dropped silently, e.g. by a vendor default or a customized template without time objects.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown with <see cref="FirewallWriteErrorKind.Unsupported"/> for a missing placeholder.</exception>
        private static void EnsureRequiredPlaceholdersUsed(FirewallWriteStep step, string path, string? bodyTemplate)
        {
            List<string> unused = [.. step.RequiredPlaceholders
                .Where(required => !path.Contains(required.Key) && !(bodyTemplate?.Contains(required.Key) ?? false))
                .Select(required => $"{required.Key} ({required.Value})")];
            if (unused.Count > 0)
            {
                string message = $"Template error in {step.Operation}. The template does not use {string.Join(", ", unused)}.";
                throw new FirewallWriteException(new FirewallWriteError(FirewallWriteErrorKind.Unsupported, message, Operation: step.Operation), message);
            }
        }

        private static FirewallWriteEndpoint ParseEndpoint(FirewallWriteOperation operation, string endpointSetting)
        {
            try
            {
                return FirewallWriteEndpoint.Parse(endpointSetting ?? "");
            }
            catch (ArgumentException exception)
            {
                throw new ConfigException($"Endpoint error in {operation}. {exception.Message}", exception);
            }
        }

        /// <summary>
        /// Replaces the placeholders that have a value. Placeholders without entry are collected in
        /// <paramref name="unresolved"/>, placeholders marked as missing in <paramref name="withoutValue"/>.
        /// </summary>
        private static string Replace(string template, IReadOnlyDictionary<string, FirewallPlaceholderValue> values,
            Func<FirewallPlaceholderValue, string> encode, List<string> unresolved, List<FirewallPlaceholderValue> withoutValue)
        {
            return PlaceholderPattern().Replace(template, match =>
            {
                if (!values.TryGetValue(match.Value, out FirewallPlaceholderValue? value))
                {
                    unresolved.Add(match.Value);
                    return match.Value;
                }
                if (value.MissingReason != null)
                {
                    withoutValue.Add(value with { Value = match.Value });
                    return match.Value;
                }
                return encode(value);
            });
        }

        /// <summary>
        /// Fails if the template uses a placeholder that has no value for this step, with the error kind of the first such
        /// placeholder (a gap in the task's data or in the configuration).
        /// </summary>
        /// <param name="withoutValue">The missing values found, each with the placeholder in <see cref="FirewallPlaceholderValue.Value"/>.</param>
        private static void EnsureValuesPresent(FirewallWriteOperation operation, List<FirewallPlaceholderValue> withoutValue)
        {
            if (withoutValue.Count == 0)
            {
                return;
            }
            IEnumerable<string> descriptions = withoutValue.Select(missing => $"{missing.Value} ({missing.MissingReason})").Distinct();
            string message = $"Template error in {operation}. No value for {string.Join(", ", descriptions)}.";
            throw new FirewallWriteException(new FirewallWriteError(withoutValue[0].MissingKind, message, Operation: operation), message);
        }

        /// <summary>Text values are inserted into JSON strings, JSON values as they are; '@' only occurs inside JSON strings.</summary>
        internal static string EncodeForJson(FirewallPlaceholderValue value)
        {
            string encoded = value.IsJson ? value.Value : JsonEncodedText.Encode(value.Value).Value;
            return encoded.Replace(kAtSign, kJsonEscapedAtSign);
        }

        private static string EncodeForPath(FirewallPlaceholderValue value)
        {
            return Uri.EscapeDataString(value.Value);
        }

        /// <summary>Runtime placeholders are valid JSON both inside a string and as a value when replaced by a number.</summary>
        private static string ReplaceRuntimePlaceholdersForValidation(string body)
        {
            foreach (string placeholder in FirewallWritePlaceholders.RuntimePlaceholders)
            {
                body = body.Replace(placeholder, kRuntimeValidationValue);
            }
            return body;
        }

        private static void CheckJson(FirewallWriteOperation operation, string body)
        {
            try
            {
                _ = JsonNode.Parse(body) ?? throw new ConfigException($"Template error in {operation}. The rendered body is null.");
            }
            catch (JsonException exception)
            {
                throw new ConfigException($"Template error in {operation}. The rendered body is no valid JSON: {exception.Message}", exception);
            }
        }
    }
}

using FWO.Data.Workflow;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Evaluates the parts of a Hasura where expression on request_ticket that the ticket overview uses, on a ticket with
    /// SQL's three-valued logic: a comparison with null is null, "_not" keeps null, and an array relationship matches if
    /// any row matches. The regular expressions are written for PostgreSQL; they only use constructs that .NET regular
    /// expressions read the same way (see <see cref="TicketRequesterFilterTest"/>).
    /// </summary>
    internal static class HasuraTicketConditionEvaluator
    {
        private const RegexOptions kRegexOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly TimeSpan kRegexTimeout = TimeSpan.FromSeconds(1);
        /// <summary>The values of each "_in" list, read once, as a list may hold the ids of many tickets.</summary>
        private static readonly ConditionalWeakTable<JsonArray, HashSet<long>> kInSets = [];

        /// <summary>
        /// Evaluates the where expression on the ticket and all its request tasks.
        /// </summary>
        public static bool? Evaluate(Dictionary<string, object> condition, WfTicket ticket)
        {
            return Compile(condition)(ticket);
        }

        /// <summary>
        /// Reads the where expression once, so that it can be evaluated on many tickets.
        /// </summary>
        public static Func<WfTicket, bool?> Compile(Dictionary<string, object> condition)
        {
            JsonObject node = JsonNode.Parse(JsonSerializer.Serialize(condition))!.AsObject();
            return ticket => EvaluateTicket(node, ticket);
        }

        private static bool? EvaluateTicket(JsonObject condition, WfTicket ticket)
        {
            return And(condition.Select(entry => EvaluateTicketEntry(entry.Key, entry.Value!, ticket)));
        }

        private static bool? EvaluateTicketEntry(string key, JsonNode value, WfTicket ticket)
        {
            return key switch
            {
                "_or" => Or(value.AsArray().Select(alternative => EvaluateTicket(alternative!.AsObject(), ticket))),
                "_and" => And(value.AsArray().Select(part => EvaluateTicket(part!.AsObject(), ticket))),
                "_not" => !EvaluateTicket(value.AsObject(), ticket),
                "id" => Compare(value.AsObject(), ticket.Id),
                "state_id" => Compare(value.AsObject(), ticket.StateId),
                "title" => Compare(value.AsObject(), ticket.Title),
                "pre_workflow_ticket_reference" => Compare(value.AsObject(), ticket.PreWorkflowTicketReference),
                "uiuser" => Compare(value["uiuser_username"]!.AsObject(), ticket.Requester?.Name),
                "additional_info" => Compare(value.AsObject(), ticket.AdditionalInfo),
                "reqtasks" => ticket.Tasks.Any(task => EvaluateTask(value.AsObject(), task) == true),
                _ => throw new NotSupportedException(key)
            };
        }

        private static bool? EvaluateTask(JsonObject condition, WfReqTask task)
        {
            return And(condition.Select(entry => EvaluateTaskEntry(entry.Key, entry.Value!, task)));
        }

        private static bool? EvaluateTaskEntry(string key, JsonNode value, WfReqTask task)
        {
            return key switch
            {
                "_or" => Or(value.AsArray().Select(alternative => EvaluateTask(alternative!.AsObject(), task))),
                "_and" => And(value.AsArray().Select(part => EvaluateTask(part!.AsObject(), task))),
                "_not" => !EvaluateTask(value.AsObject(), task),
                "id" => Compare(value.AsObject(), task.Id),
                "additional_info" => Compare(value.AsObject(), task.AdditionalInfo),
                _ => throw new NotSupportedException(key)
            };
        }

        private static bool? Compare(JsonObject comparison, string? value)
        {
            return And(comparison.Select(entry => CompareText(entry.Key, entry.Value!, value)));
        }

        private static bool? Compare(JsonObject comparison, long value)
        {
            return And(comparison.Select(entry => CompareNumber(entry.Key, entry.Value!, value)));
        }

        private static bool? CompareText(string comparisonOperator, JsonNode operand, string? value)
        {
            return comparisonOperator switch
            {
                "_is_null" => (value == null) == operand.GetValue<bool>(),
                "_iregex" => value == null ? null : Regex.IsMatch(value, operand.GetValue<string>(), kRegexOptions, kRegexTimeout),
                "_ilike" => value == null ? null : Regex.IsMatch(value, LikeToRegex(operand.GetValue<string>()), kRegexOptions, kRegexTimeout),
                _ => throw new NotSupportedException(comparisonOperator)
            };
        }

        private static bool? CompareNumber(string comparisonOperator, JsonNode operand, long value)
        {
            return comparisonOperator switch
            {
                "_eq" => value == operand.GetValue<long>(),
                "_lt" => value < operand.GetValue<long>(),
                "_in" => kInSets.GetValue(operand.AsArray(), array => [.. array.Select(element => element!.GetValue<long>())]).Contains(value),
                _ => throw new NotSupportedException(comparisonOperator)
            };
        }

        private static string LikeToRegex(string likePattern)
        {
            StringBuilder regex = new("^");
            int index = 0;
            while (index < likePattern.Length)
            {
                char character = likePattern[index];
                if (character == '\\')
                {
                    index++;
                    regex.Append(Regex.Escape(likePattern[index].ToString()));
                }
                else
                {
                    regex.Append(character switch { '%' => ".*", '_' => ".", _ => Regex.Escape(character.ToString()) });
                }
                index++;
            }
            return regex.Append('$').ToString();
        }

        /// <summary>SQL AND: false if any value is false, else null if any is null; stops at the first false.</summary>
        private static bool? And(IEnumerable<bool?> values)
        {
            return Combine(values, false);
        }

        /// <summary>SQL OR: true if any value is true, else null if any is null; stops at the first true.</summary>
        private static bool? Or(IEnumerable<bool?> values)
        {
            return Combine(values, true);
        }

        private static bool? Combine(IEnumerable<bool?> values, bool deciding)
        {
            bool anyNull = false;
            foreach (bool? value in values)
            {
                if (value == deciding)
                {
                    return deciding;
                }
                anyNull |= value == null;
            }
            return anyNull ? null : !deciding;
        }
    }
}

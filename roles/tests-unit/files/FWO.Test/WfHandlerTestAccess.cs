using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Gives tests access to the internals of <see cref="WfHandler"/>: database access, state matrices, user messages and private methods.
    /// </summary>
    internal static class WfHandlerTestAccess
    {
        private const BindingFlags kInstanceMembers = BindingFlags.NonPublic | BindingFlags.Instance;

        /// <summary>Lets the handler write through a database access on the given connection.</summary>
        public static void SetDbAccess(WfHandler handler, ApiConnection apiConn, WorkflowPhases phase)
        {
            ActionHandler actionHandler = new(apiConn, handler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, handler.userConfig, apiConn, actionHandler, false, phase);
            GetField("dbAcc").SetValue(handler, dbAccess);
        }

        /// <summary>Sets the api connection the handler uses outside the database access.</summary>
        public static void SetApiConnection(WfHandler handler, ApiConnection apiConn)
        {
            GetField("apiConnection").SetValue(handler, apiConn);
        }

        /// <summary>Sets the state matrix of a task type for the phase of the handler.</summary>
        public static void SetMatrix(WfHandler handler, string taskType, StateMatrix matrix)
        {
            ((StateMatrixDict)GetField("stateMatrixDict").GetValue(handler)!).Matrices[taskType] = matrix;
        }

        /// <summary>Collects the messages the handler shows to the user, as "ExceptionType: title" or "title: text".</summary>
        public static List<string> CaptureMessages(WfHandler handler)
        {
            List<string> messages = [];
            Action<Exception?, string, string, bool> displayMessage = (exception, title, text, _) =>
                messages.Add(exception != null ? $"{exception.GetType().Name}: {title}" : $"{title}: {text}");
            PropertyInfo property = typeof(WfHandler).GetProperty("DisplayMessageInUi", kInstanceMembers)
                ?? throw new MissingMemberException(typeof(WfHandler).FullName, "DisplayMessageInUi");
            property.SetValue(handler, displayMessage);
            return messages;
        }

        /// <summary>Invokes a private instance method of the handler.</summary>
        public static object? InvokePrivate(WfHandler handler, string methodName, params object?[] arguments)
        {
            MethodInfo method = typeof(WfHandler).GetMethod(methodName, kInstanceMembers)
                ?? throw new MissingMethodException(typeof(WfHandler).FullName, methodName);
            return method.Invoke(handler, arguments);
        }

        /// <summary>Invokes a private asynchronous instance method of the handler and waits for it.</summary>
        public static async Task InvokePrivateAsync(WfHandler handler, string methodName, params object?[] arguments)
        {
            await (Task)(InvokePrivate(handler, methodName, arguments) ?? throw new InvalidOperationException($"{methodName} returned null."));
        }

        /// <summary>Invokes a private static method of the handler.</summary>
        public static object? InvokePrivateStatic(string methodName, params object?[] arguments)
        {
            MethodInfo method = typeof(WfHandler).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(WfHandler).FullName, methodName);
            return method.Invoke(null, arguments);
        }

        private static FieldInfo GetField(string fieldName)
        {
            return typeof(WfHandler).GetField(fieldName, kInstanceMembers)
                ?? throw new MissingFieldException(typeof(WfHandler).FullName, fieldName);
        }
    }

    /// <summary>
    /// Simulated api connection for workflow writes: records the queries, answers ticket reads with <see cref="StoredTicket"/>,
    /// and confirms every write.
    /// </summary>
    internal sealed class RecordingWorkflowApiConn : SimulatedApiConnection
    {
        /// <summary>The ticket returned by ticket reads; by default a ticket with the requested id.</summary>
        public Func<long, WfTicket> StoredTicket { get; set; } = id => new WfTicket { Id = id };

        /// <summary>The queries sent, in order.</summary>
        public List<string> Queries { get; } = [];

        /// <summary>The variables of the queries sent, in the order of <see cref="Queries"/>.</summary>
        public List<object?> Variables { get; } = [];

        /// <summary>The id returned for inserts.</summary>
        public long NewId { get; set; } = 500;

        /// <summary>Counts how often the given query was sent.</summary>
        public int Count(string query)
        {
            return Queries.Count(sentQuery => sentQuery == query);
        }

        /// <summary>Returns the values of the given variable in all sends of the given query.</summary>
        public List<object?> VariableValues(string query, string variableName)
        {
            return [.. Queries.Select((sentQuery, index) => (sentQuery, index))
                .Where(sent => sent.sentQuery == query)
                .Select(sent => Variables[sent.index]?.GetType().GetProperty(variableName)?.GetValue(Variables[sent.index]))];
        }

        public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            Variables.Add(variables);
            long id = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
            if (query == RequestQueries.getTicketById && typeof(T) == typeof(WfTicket))
            {
                return Task.FromResult((T)(object)StoredTicket(id));
            }
            if (typeof(T) == typeof(ReturnId))
            {
                return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = id, DeletedIdLong = id, AffectedRows = 1 });
            }
            if (typeof(T) == typeof(ReturnIdWrapper))
            {
                return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = NewId, InsertedIdLong = NewId, AffectedRows = 1 }] });
            }
            if (typeof(T).IsArray)
            {
                return Task.FromResult((T)(object)Array.CreateInstance(typeof(T).GetElementType()!, 0));
            }
            if (typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(List<>))
            {
                return Task.FromResult(Activator.CreateInstance<T>());
            }
            throw new AssertionException($"Unexpected query: {query}");
        }
    }
}

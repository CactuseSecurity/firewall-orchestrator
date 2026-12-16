using FWO.Ai.Harness.Mcp;
using FWO.Data.Ai;
using Microsoft.Extensions.AI;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FWO.Ai.Harness.Agent;

/// <summary>Short-lived, single-use approvals issued for MCP tool calls.</summary>
internal sealed class ToolApprovalStore(TimeProvider? timeProvider = null)
{
    private const int kMaxPendingApprovals = 512;
    private static readonly TimeSpan kLifetime = TimeSpan.FromMinutes(5);
    private readonly object sync = new();
    private readonly Dictionary<string, PendingApproval> pending = new(StringComparer.Ordinal);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    /// <summary>Issues a server-generated ID for the exact call that the agent is asking the user to confirm.</summary>
    internal ToolApprovalRequestContent Issue(ToolApprovalOwner owner, ExternalMcpServer? server, ToolApprovalRequestContent request)
    {
        FunctionCallContent call = (FunctionCallContent)request.ToolCall;
        DateTimeOffset now = clock.GetUtcNow();
        string id = Guid.NewGuid().ToString("N");
        if (server != null)
        {
            id = ExternalMcpServerSettings.kApprovalIdPrefix + id;
        }
        PendingApproval approval = new(owner, server, call.CallId, call.Name, HashArguments(call), now + kLifetime);
        lock (sync)
        {
            foreach (string expired in pending.Where(item => item.Value.Expires <= now).Select(item => item.Key).ToList())
            {
                pending.Remove(expired);
            }
            if (pending.Count >= kMaxPendingApprovals)
            {
                throw new InvalidOperationException("The MCP tool approval queue is full.");
            }
            pending.Add(id, approval);
        }
        return new ToolApprovalRequestContent(id, call);
    }

    /// <summary>Consumes a matching answer from the same user and conversation for the original target and arguments.</summary>
    internal bool TryConsume(ToolApprovalOwner owner, ExternalMcpServer? server, ToolApprovalResponseContent answer)
    {
        if (answer.ToolCall is not FunctionCallContent call)
        {
            return false;
        }
        lock (sync)
        {
            return pending.TryGetValue(answer.RequestId, out PendingApproval? approval)
                && approval.Owner == owner && approval.Expires > clock.GetUtcNow()
                && ReferenceEquals(approval.Server, server)
                && approval.Name == call.Name && approval.CallId == call.CallId
                && approval.Arguments == HashArguments(call)
                && pending.Remove(answer.RequestId);
        }
    }

    /// <summary>Fingerprints the argument values independently of property order, without retaining their contents.</summary>
    private static string HashArguments(FunctionCallContent call)
    {
        JsonElement element = JsonSerializer.SerializeToElement(call.Arguments ?? new Dictionary<string, object?>());
        using MemoryStream data = new();
        using (Utf8JsonWriter writer = new(data))
        {
            WriteOrdered(writer, element);
        }
        return Convert.ToHexString(SHA256.HashData(data.GetBuffer().AsSpan(0, checked((int)data.Length))));
    }

    /// <summary>Writes JSON with deterministic object property order and preserves array order and primitive values.</summary>
    private static void WriteOrdered(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteOrdered(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement value in element.EnumerateArray())
                {
                    WriteOrdered(writer, value);
                }
                writer.WriteEndArray();
                break;
            default:
                element.WriteTo(writer);
                break;
        }
    }

    private sealed record PendingApproval(ToolApprovalOwner Owner, ExternalMcpServer? Server, string CallId, string Name,
        string Arguments, DateTimeOffset Expires);
}

/// <summary>The authenticated FWO user and a fixed-size identifier of the AG-UI conversation.</summary>
internal sealed record ToolApprovalOwner
{
    /// <summary>Creates a key without keeping the potentially large thread identifier supplied by a client.</summary>
    internal ToolApprovalOwner(string userId, string threadId)
    {
        UserId = userId;
        ThreadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(threadId)));
    }

    internal string UserId { get; }
    internal string ThreadHash { get; }
}

/// <summary>The approval store and identity to use across turns of the same chat.</summary>
internal sealed record ToolApprovalScope(ToolApprovalStore Store, ToolApprovalOwner Owner);

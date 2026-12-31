# AI harness (FWO.Ai.Harness)

`roles/ai/files/FWO.Ai.Harness` is an ASP.NET server that runs an AI agent against the FWO MCP server
(`roles/ai/files/FWO.Ai.Mcp`, see [AI MCP server](ai-mcp.md)) and offers it to user interfaces over
[AG-UI](https://docs.ag-ui.com/) (Agent-User Interaction Protocol). It is built on the
[Microsoft Agent Framework](https://learn.microsoft.com/agent-framework/) (`Microsoft.Agents.AI`, `ChatClientAgent`,
AG-UI hosting `Microsoft.Agents.AI.Hosting.AGUI.AspNetCore`), which itself is built on
[Microsoft.Extensions.AI](https://learn.microsoft.com/dotnet/ai/microsoft-extensions-ai). A UI posts
AG-UI runs with the JWT of the user and receives the answer as server-sent events. The FWO UI does so with the AG-UI
chat client of [FWO.Ai.Client](ai-client.md), e.g. to check the functional reason of a modelled connection.

See [Deployment](#deployment) for how the installer deploys it.

| Feature | Provided by |
|---|---|
| UI protocol | AG-UI endpoint `POST /agui` (`AgUiRunEndpoint`, on the AG-UI event conversion of the Agent Framework), answers as server-sent events; stop request `POST /agui/stop` (`RunStopEndpoint`); settings refresh `POST /agui/settings/refresh` for admins (`AiSettingsRefreshEndpoint`) |
| AI API abstraction | `IChatClient` of Microsoft.Extensions.AI, created from the provider SDKs: `OllamaSharp`, `Microsoft.Extensions.AI.OpenAI`, `Anthropic`, `Google.GenAI` |
| Agent | Per request a `ChatClientAgent` on the provider client shared by all users (`FwoAgentFactory`), keeping no history, inside an `FwoUserAgent` with the user's JWT |
| Conversation | Stateless: every run sends the whole conversation (`TurnInput`, `ConversationFilter`), and the harness returns it at the end of the run as `MESSAGES_SNAPSHOT` (`ConversationSnapshot`) |
| Tool management | The tools of the FWO MCP server that the user may call, loaded with the user's JWT for each run (`McpClientTool` of the MCP C# SDK) |
| Prompt management | A run names an MCP prompt in `forwardedProps.prompt` |
| Instructions | The MCP prompt `fwo_agent_instructions`, got with the user's JWT for each run and sent as instructions (system prompt) |
| Agent loop | Function invocation of Microsoft.Extensions.AI, configured by the harness |
| Tool confirmation | AG-UI interrupt for every tool that is not read-only, answered by a resume entry |
| Stopping a run | Stop request of the user; the run ends with what it finished (`RunStop`, `StoppableModelClient`, `StoppableTool`) |
| AI functions | Chat and reason check, switched on and off in the AI settings; runs of a function switched off are refused (`AgentFeatureGate`) |
| Context compaction | Summary of the older history by the model, triggered by the estimated size of the history |

## AG-UI endpoint

`POST /agui` takes an AG-UI `RunAgentInput` and answers with the AG-UI events of the run (`RUN_STARTED`,
`TEXT_MESSAGE_*`, `TOOL_CALL_*`, `MESSAGES_SNAPSHOT`, `RUN_FINISHED` or `RUN_ERROR`). The request needs
`Authorization: Bearer <JWT>` with a JWT of the middleware server (see `FWO.Ai.Harness.http`):

```json
{
    "threadId": "thread-1",
    "runId": "run-1",
    "messages": [ { "id": "message-1", "role": "user", "content": "Which roles do I have?" } ]
}
```

- **Run id**: `runId` is required (at most 128 characters, no control characters, else 400) and names the run for the
  [stop request](#stopping-a-run); a second run of the same user with the run id of a run going on is refused with 409.
  The FWO client creates a new one per run (`AgentConversation.CreateRunId`).
- **Client tools** (`tools` of the input) are not supported; such a run fails with `RUN_ERROR`.
- **Page**: `forwardedProps.page` names the page of the FWO UI the user is on, see [UI page](#ui-page).
- **Language**: `forwardedProps.language` names the language the user has chosen in the FWO UI, see
  [UI language](#ui-language).
- **Errors** reach the client as `RUN_ERROR` without details; the harness logs them. The code of the `RUN_ERROR` is
  `StreamingError` of the SDK, except for a run that failed for a reason the client can explain to its user: then it is
  the code of that reason (`AiRunErrorCodes` in FWO.Data, set by `RunErrorCode`), so far only `ProviderAnswerInvalid`, see
  [Errors of the provider](#errors-of-the-provider).
- `state` and `context` of the input are ignored.
- **Keep-alive**: while the agent sends nothing for 15 seconds (e.g. while the history is compacted, the model reads a
  long conversation before its first token, or a tool runs), the harness sends `{"type":"CUSTOM","name":"keepalive","value":null}`,
  and again after each further 15 seconds (`KeepAliveAgent`, wrapped around the agent of each request). A client can
  therefore end a run after a short idle timeout (the UI after 60 seconds, see [Timeouts and limits](ai-client.md#timeouts-and-limits))
  without ending runs whose model takes long; the [request timeout](#request-timeout) bounds the model. The AG-UI
  protocol defines no heartbeat, and SSE comment lines are the usual keep-alive, but the AG-UI hosting starts the
  response only with the first update of the agent and writes nothing but events. So the keep-alive is an event, which
  clients ignore, and the first one also starts the response with `RUN_STARTED`. It is not part of the snapshot.

### Conversation

The harness is stateless: it keeps no conversation, and a run sends the whole conversation in `messages`. A run takes
from it (`ConversationFilter`):

- user messages with texts, assistant messages with texts and tool calls, and tool messages with tool results; the
  contents are copied, only their values are taken over,
- not: system and developer messages, messages of other roles, and other contents (images, reasoning, metadata), so
  that the instructions only come from the MCP server,
- not: a tool call without a later result, or a result without an earlier call, as the providers reject such a history.

The new input of a run (`TurnInput`) is one of:

- the last message, a user message; its length is bounded by the request body limit only (see [Limits](#limits)), as
  it may hold large data such as the output of a tool; the note naming the [page of the UI](#ui-page) is appended to it,
- an MCP prompt, with no new user message (see [MCP prompts](#mcp-prompts)),
- the answers to the tool approvals of the interrupted run (see [Tool confirmation](#tool-confirmation)), with the
  conversation of that run and no new user message.

A run with none of them, or with more than one, fails with `RUN_ERROR`. The messages before the new input are the
history, which is compacted if it is too large (see [Context compaction](#context-compaction)).

At the end of a successful run, right before `RUN_FINISHED`, the harness sends a `MESSAGES_SNAPSHOT` with the
conversation as it used it: the history (compacted, if it was), the new input (the messages of an MCP prompt instead of
its name), and the response of the run with its tool calls and results. The client sends it with its next run, followed
by the new user message. Left out of the snapshot are the tool approvals, as an open approval reaches the client as
interrupt and an answered one as the tool call and result it caused, and the tool calls the agent loop left unanswered.
A failed run sends no snapshot, so the client keeps the conversation it sent, unless it failed after it ran a tool,
e.g. when the provider fails after an approved call: then it sends a snapshot up to the last tool result before
`RUN_ERROR` (`ConversationSnapshot.CreateUpToLastToolResult`, text after the last tool result is left out). The same
snapshot is sent right after the result of a tool call the user approved in the answers of the run
(`ConversationSnapshot.GetApprovedCallIds`, `HoldsResultOf`), before the model is asked for the answer, so that a
client that cancels the run then, or loses it, still keeps the call. The tool calls ran, possibly changing data, so
they stay in the conversation, and the model does not ask for an approved call again. Only approved calls get this
snapshot, which keeps the response small: approved calls run once at the start of a resumed run, while read-only calls
can be made again. A run the user stopped ends with a snapshot as well (see [Stopping a run](#stopping-a-run)); a run
whose connection the client drops sends nothing further. The AG-UI event conversion closes the last text message of the
run only after the snapshot, which AG-UI allows.

The `threadId` only groups the runs of a conversation for the client; a run without one gets a new id, which the
client reads from `RUN_STARTED`. As the harness keeps no state of a thread, several runs on the same thread may run at
the same time.

A user can only mislead the agent of their own conversation: the harness takes the conversation of the client as it is,
but its tools still run with the user's JWT.

### MCP prompts

A run can send a prompt of the MCP server as the user's turn instead of a text:

```json
{
    "threadId": "thread-2",
    "runId": "run-1",
    "messages": [],
    "forwardedProps": {
        "prompt": { "name": "check_access_request_reason", "arguments": { "reason": "..." } }
    }
}
```

The harness gets the prompt from the MCP server with the user's JWT, so the MCP server decides which prompts the user
may get and checks the arguments. Arguments are strings; at most 16 arguments and a name of at most 128 characters are
accepted, the values are bounded by the request body limit only. A run naming a prompt sends the conversation so far
and no new user message; a run of the reason check sends no conversation (see [AI functions](#ai-functions)). The
prompts a user may get are listed by the MCP server itself (`prompts/list`), not by the harness.

### UI page

A run can name the page of the FWO UI the user is on, as path relative to the base of the UI without query and
fragment (empty for the start page); the AI chat of the UI sends it with every run (see [AI chat in the UI](ai-client.md#ai-chat-in-the-ui)):

```json
{
    "threadId": "thread-1",
    "runId": "run-2",
    "messages": [ { "id": "message-1", "role": "user", "content": "What can I do on this page?" } ],
    "forwardedProps": { "page": "report/generation" }
}
```

The harness (`UiPage`) appends a note of its own naming the page to the new user message, as a text of its own after a
blank line:

```text
What can I do on this page?

<ui_page>The user sent this message from the page "/report/generation" of the Firewall Orchestrator user interface. It may or may not be related to the message.</ui_page>
```

The note is part of the conversation: the snapshot returns the user message with it, and the client sends it again
with the next runs. So the model knows the page of every message, not only of the newest one, and the
[instructions](#agent-loop) stay the same during a conversation, which keeps the prompt cache of the provider (and the
KV cache of Ollama) usable when the user changes the page. Only a string of at most 128 characters
(`UiPage.kMaxPageLength`) of ASCII letters, digits, `/`, `-`, `_` and `.` is accepted, so that a client cannot place
text of its own in the note; any other value fails the run with `RUN_ERROR` before it reaches the AI provider. A run
naming an MCP prompt or answering tool approvals has no new user message, so the page it names gets no note.

### UI language

A run can also name the language the user has chosen in the FWO UI, as the UI names it (e.g. `English`, `German`); the
AI chat of the UI sends it with every run:

```json
"forwardedProps": { "page": "report/generation", "language": "German" }
```

The harness (`UiLanguage`) passes it as argument `language` to the MCP prompt holding the instructions of the agent
(`fwo_agent_instructions`, see [AI MCP server](ai-mcp.md#prompts)), which then tells the model to answer in this
language unless the user writes in another one, and to read the online help (`get_help_page`) in it. Only a language
name of letters, spaces and hyphens starting with a letter, of at most 32 characters (`UiLanguage.kMaxLanguageLength`),
is accepted, so that a client cannot place text of its own in the instructions; any other value fails the run with
`RUN_ERROR` before it reaches the AI provider. The language changes the instructions only when the user changes the
language, so the prompt cache of the provider stays usable during a conversation. A run naming no language gets the
instructions without one.

### AI functions

The AI settings switch two functions on and off: the chat (`aiChat`) and the reason check (`aiReasonCheck`), both off
by default (see [Settings](#settings)). Each function can be limited to roles (`aiChatRoles`, `aiReasonCheckRoles`): a
user may run it only if the JWT of the request holds at least one of these roles (claim `role`); no roles allow every
user. Right after reading the input of a run (`TurnInput`), before connecting to the MCP server, the agent checks the
function the run belongs to (`AgentFeatureGate`):

- the MCP prompt `check_connection_reason` belongs to the reason check (`AgentFeatureGate.kReasonCheckPromptName`; keep
  it in step with the MCP server and with `ConnectionReasonCheck.kPromptName` of the client, `ClientConformanceTest`
  checks it). A run of the reason check starts a new conversation: it sends no messages besides the prompt, otherwise
  it fails with `RUN_ERROR` (`TurnInput.IsPromptOnly`), and it is offered no tools (`AgentFeatureGate.OffersTools`).
  Otherwise a user allowed the reason check but not the chat could send a conversation along with the prompt and use
  the reason check as chat,
- everything else belongs to the chat: a new user message, the answers to tool approvals and any other MCP prompt. A
  new prompt without a switch of its own is thus refused while the chat is off or not allowed for the user (fail
  closed).

A run of a function switched off fails with `RUN_ERROR` (`AgentFeatureDisabledException`, logged as warning), a run of a
user holding none of its roles likewise (`AgentFeatureNotPermittedException`); neither reaches the MCP server or the AI
provider. The switches and roles hold for every client of the AG-UI endpoint, not only for the UI, which hides the
functions that are off or not allowed for the user. A stored role list that is not a JSON array of role names switches
its function off (`AiFunctionRoles.TryParse`), so that it is not offered to every user by mistake. As the roles are read
from the JWT, a changed role assignment applies with the next JWT of the user. A change of a switch or of the roles
replaces the agent factory like any other change of the AI settings.

### Tool confirmation

Every MCP tool that the server does not mark as read-only (`[McpServerTool(ReadOnly = true)]`) requires the
confirmation of the user. Instead of running the tool, the run streams the tool call (`TOOL_CALL_START`, `TOOL_CALL_ARGS`,
`TOOL_CALL_END`) and finishes with an interrupt:

```json
{ "type": "RUN_FINISHED", "outcome": { "type": "interrupt", "interrupts": [ { "id": "<interrupt id>", "reason": "tool_call", "toolCallId": "<call id>" } ] } }
```

The client asks the user and answers every interrupt in the next run, which sends the conversation of the snapshot of
the interrupted run and one resume entry per answer:

```json
{
    "threadId": "thread-1",
    "runId": "run-2",
    "messages": [ { "id": "message-1", "role": "user", "content": "Store the value 42." } ],
    "resume": [ { "interruptId": "<interrupt id>", "payload": { "approved": true, "toolCall": { "callId": "<call id>", "name": "<tool>", "arguments": { } } } } ]
}
```

The harness keeps a pending request for five minutes and accepts an answer once. The request binds the user,
chat thread, tool call ID, tool name and arguments. The tool must still be offered when the user answers. For
external tools, the server configuration revision must also still be active. A rejected or invalid answer
produces a rejection result for the model. The internal MCP server checks the calling user's JWT for each call.
The Agent Framework's session-based binding is disabled because each turn creates a new session. Pending requests
live in memory on the harness instance that issued them and expire on restart.

The harness keeps at most 32 pending requests per user (`ToolApprovalStore.kMaxPendingApprovalsPerUser`), across all
of the user's chats; a new request replaces the user's oldest one. All users together have at most 512
(`kMaxPendingApprovals`). When they are reached, the request still reaches the client, but the harness does not record
it, so its answer becomes a rejection for the model and a warning is logged. One user can thus not block the
approvals of the others, and a full store does not end a run.

Known limitation: with Gemini, if a reply holds text and the call of a tool requiring confirmation, the resumed request
holds two assistant messages in a row, which Gemini rejects. The cause is the function invocation of
Microsoft.Extensions.AI (`FunctionInvokingChatClient`), which puts the call into an assistant message of its own after
the text. The harness has no workaround, as Gemini is not used for now.

In a response calling a read-only tool and a tool requiring confirmation, only the latter is asked for. The Agent
Framework keeps the approval of the read-only call in the session of the run, which does not outlive it, so the
read-only call of that response is dropped when the answer arrives; the model can call it again.

A new tool that changes data is confirmed even if nobody remembers to configure it (fail closed).

### Stopping a run

AG-UI defines the outcome `cancelled` of `RUN_FINISHED`, but no request to stop a run: a client can only drop the
connection, which loses what the run did. The harness therefore offers a stop request next to the AG-UI endpoint, with
the JWT of the user like a run:

```json
POST /agui/stop
{ "runId": "run-1" }
```

- **Answer**: 202 if a run of the user with this run id is going on and is now stopped, 404 if none is (also for the
  run of another user, or a run that has ended), 400 for a missing or invalid run id, 401 and 403 like a run. The
  stop request does not wait for the run to end; the run ends on its own event stream.
- **Own runs only**: `RunRegistry` keeps the runs going on by the user's directory identity (the partition of the
  [limits](#limits)) and run id, so a user can only stop their own runs.
- **What is stopped** (`RunStop`, one per run, also ending with the request):
  - the model request going on is cancelled at once, and what it streamed so far is discarded
    (`StoppableModelClient`, between the function invocation and the provider client). This covers the reasoning
    and the answer of the model, and the summary of the [context compaction](#context-compaction): a stopped summary
    leaves the history as it was. The preparation of the turn (MCP connection, tools, instructions) is cancelled as well.
  - tool calls not started yet do not run; their result tells the model so (`StoppableTool.kNotRunResult`).
  - tool calls running get `ToolStopGraceSeconds` (default 5) to finish, and then keep their real result. A call still
    running after that is cancelled: the MCP client sends `notifications/cancelled`, which cancels the
    `CancellationToken` of the tool on the MCP server. Its result tells the model that the user stopped it and that it
    may have partially run (`StoppableTool.kStoppedResult`), as an API request it had sent may still have been done.
  - the agent loop ends after the step going on (`FunctionInvocationContext.Terminate`): no further model request.
- **End of the run**: `MESSAGES_SNAPSHOT` and `RUN_FINISHED` with `{ "outcome": { "type": "cancelled" } }` instead of
  success (`AgUiRunEndpoint.WithStopOutcomeAsync`). A text message the model had started is closed before. The
  snapshot (`ConversationSnapshot.CreateStopped`) holds the history, the new input, the response up to its last tool
  result, and a user message telling the model that the user stopped the previous answer and that it should answer the
  next message (`ConversationSnapshot.kStopNote`), so that the model does not finish the old answer. Approval answers
  are left out as in every snapshot: an approved call that ran is part of the response with its result, one that had
  not run is dropped and does not run later.
- A stop that arrives once the model has written its answer completely changes nothing: the run ends with success.

MCP tools should pass their `CancellationToken` on to the API calls they make, so that a cancelled call ends soon. The
harness gives the MCP server no other way to stop a tool.

### Limits

- Only JWTs of users holding an FWO role that is neither technical nor anonymous and carrying the user's directory
  identity (`x-hasura-uuid`) are accepted, like by the MCP server (401 without, 403 otherwise). The directory identity
  partitions the limits of a user.
- `RunsPerMinute` (default 10) runs per user within any minute; more are rejected with 429 and `Retry-After`. Each
  approval answer is a run, and each [stop request](#stopping-a-run) counts against the same budget. A stop request
  refused with 429 leaves the run going on; the UI then drops its connection (see [AI chat in the UI](ai-client.md#ai-chat-in-the-ui)).
- `MaxConcurrentRunsPerUser` (default 3) runs per user at a time; one more is rejected with 429 right away. Stop
  requests are not counted here.
- A stop request may have at most 1 KiB (`RunStopEndpoint.kMaxRequestBodyBytes`).
- The [page of the UI](#ui-page) a run names may have at most 128 characters (`UiPage.kMaxPageLength`).
- A [settings refresh](#settings-refresh) is allowed for the role `admin` only (policy `HarnessServerSetup.kAdminPolicy`,
  403 otherwise), one per user at a time (policy `HarnessRateLimiting.kSettingsRefreshPolicy`, 429 for a second one
  while the first waits), counts against the budget of runs, and has no body (`AiSettingsRefreshEndpoint.kMaxRequestBodyBytes`).
- `MaxRequestBodyBytes` (default 10 MiB, at most 64 MiB) per request (413 otherwise). It bounds the conversation a run
  sends; the compaction keeps the conversation the harness returns below the context window of the model, and also
  compacts a history of more than 10000 messages, so it can be sent again. The default leaves room for a conversation
  that fills the compaction threshold of a model with a large context window (e.g. 1M tokens). The number of messages
  per run is not limited separately, and the new user message has no length limit of its own.

## Agent loop

The loop is the function invocation of Microsoft.Extensions.AI, configured by the harness:

- `MaxIterationsPerRequest` (default 10) limits the model requests per user turn. If the model still calls tools in the
  last of them, it is asked once more without tools for its answer. A tool call it makes there gets no result and is
  not part of the snapshot.
- `MaxConsecutiveErrorsPerRequest` (default 3) is the number of failed tool call rounds in a row before the turn fails.
- Exception details of failed tools are not passed to the model.
- Tool calls the model requests in one response run at the same time, at most `MaxConcurrentToolCalls` (default 2,
  at most 16) per run; the others wait for a free slot. The MCP server handles 2 requests per user at a time by default
  and queues 4 more (see [AI MCP server](ai-mcp.md)), so a higher value only helps if it allows more.
- Each run gets a `ChatClientAgent` and function invocation of its own on the provider client shared by all runs, so
  that a stop cancels only the requests of its run (see [Stopping a run](#stopping-a-run)).
- Each run connects to the MCP server with the JWT of its request and loads the user's tools and the instructions; the
  connection is closed when the run ends.
- The instructions are the text of the MCP prompt `fwo_agent_instructions` (`FwoUserAgent.kInstructionsPromptName`,
  keep it in step with the MCP server). They are sent with every request of the run and are not part of the
  conversation. A run fails if the MCP server does not offer the prompt.

## Context compaction

Before each turn, the harness checks the history the run sends (the conversation before the new input). If its
estimated size exceeds `ContextWindowTokens - CompactionReserveTokens`, or it holds more than 10000 messages
(`HistoryCompaction.kMaxHistoryMessages`, e.g. many tool calls with small results), the whole history is summarized by
the same model in one call (without tools):

- No message of the history stays verbatim, so the compacted history is far below the threshold even if its last  messages are large (e.g. tool results). Right after a compaction, the previous exchange is only known from the summary.
- The new input of the turn (the new message, the messages of the prompt the run names, or the answers to tool approval requests) is never summarized.
- A history of a single message group (one message, or one tool call with its results) is not compacted, as the Agent Framework leaves it as it is.
- The summary is a user message starting with `[Summary]`, at the start of the history. The Agent Framework writes it
  as an assistant message, but providers expect a history to start with a user message, and Gemini rejects a tool call
  right after a model message, which follows the summary in a turn answering tool approval requests.
- The snapshot of the run holds the summary instead of the summarized messages, so the client sends the summary with
  its next runs and it is written once. Later summaries include the previous summary.
- Tokens are estimated (UTF-8 bytes / 4). The instructions and the tool schemas are not counted, so the reserve must
  hold one full turn (instructions, tool schemas, the new message, the tool results of that turn and the answer) as well
  as the summary call.
- If the summary call fails, the history stays as it is and the next run tries again.
- The summary prompt asks to keep names, UIDs, IP addresses, networks and ports exactly.

The compaction types are experimental in the Agent Framework (diagnostic `MAAI001`, suppressed in the project file).
The AG-UI hosting packages are only published as previews.

## Settings

The harness has two kinds of settings:

- **Server settings** are read at startup from the configuration section `Harness`: environment variables (e.g.
  `Harness__McpEndpoint`) and the command line. The server refuses to start if they are invalid.
- **AI settings** (provider and agent loop) are set by an admin on the AI settings page of the UI (`Settings > AI
  settings`, `/settings/ai`) and stored as global config items. The API key is a credential of the credential store
  (`Settings > Credentials`), which the AI settings reference. The harness reads them at startup, again every
  `SettingsRefreshSeconds`, and at once when the UI asks for it after saving (see [Settings refresh](#settings-refresh)),
  so a change applies without a restart.

### External MCP servers

Administrators can add trusted Streamable HTTP MCP servers in **Settings → AI Settings → External MCP servers**.
New entries are disabled. Once enabled, the server's tools are available to everyone who can use the chat. The model
can include FWO and chat data in tool arguments. The harness keeps external credentials separate from the FWO user JWT.

For OAuth client credentials, select an FWO credential whose username contains the client ID. Discovery takes an
expected issuer and verifies the advertised issuer before using the token endpoint. The manual option takes the
HTTPS token URL and can use HTTP Basic at that endpoint. Add a scope or override the resource identifier when
needed. The latter defaults to the MCP endpoint. An unavailable external server is skipped during tool discovery.

The resolved credentials (for discovery: the resource and issuer metadata) and the access token belong to the server's
configuration revision and are shared by all chat runs (`ExternalMcpTokenSource`), so a turn does not repeat discovery
and the token request. A changed configuration or credential starts a new revision and resolves them again. So does
the next run after one hour (`ExternalMcpTokenSource.kLifetime`), after a failed token request, and after the server
refused a token with 401, so a changed authorization server needs no change in FWO. Concurrent runs share one
resolution, limited to 8 seconds. All servers request their tokens through one token client of `ExternalMcpServers`.
Each run still opens its own MCP connection and lists the tools, as before.

The harness reads enabled entries and their assigned credentials from `v_ai_external_mcp_server`. External
tools use the shared [tool confirmation](#tool-confirmation) flow. Once the settings refresh has applied a
deactivation, the harness blocks new requests to that server and rejects outstanding approvals for it.

Server settings:

- `McpEndpoint` (default `http://127.0.0.1:8890/mcp`, the MCP server on the same host), `McpConnectionTimeout`
  (optional), `RunsPerMinute`, `MaxConcurrentRunsPerUser` and `MaxRequestBodyBytes`, see above.
- `TechnicalUser` (default `ai-harness`) and `TechnicalUserPasswordFile` (default
  `/usr/local/fworch/etc/secrets/ai_harness_pwd`): the technical user the harness reads the AI settings with, see
  [Reading the AI settings](#reading-the-ai-settings).
- `SettingsRefreshSeconds` (default 30, at most 3600): time between two readings of the AI settings.
- `ToolStopGraceSeconds` (default 5, 0 to 20): time the running tool calls of a stopped run may take to finish before
  they are cancelled, see [Stopping a run](#stopping-a-run). The UI waits 30 seconds for a stopped run to end
  (`FwoAgentChatClientFactory.kStopWaitTime`), so the maximum stays below that.
- `MaxConcurrentToolCalls` (default 2, 1 to 16): tool calls of a run at a time, see [Agent loop](#agent-loop).

AI settings (`FWO.Data.Ai.AiSettings`, config keys in `AiSettings.kKeys`):

| Setting | Config key | Meaning |
|---|---|---|
| Provider | `aiProvider` | `None` (default, the agent is not available), `Ollama`, `OpenAi` (Chat Completions API), `OpenAiResponses` (Responses API, see [OpenAI APIs](#openai-apis)), `Anthropic`, `Google` |
| Model | `aiModel` | Model id known to the provider; required |
| Endpoint | `aiEndpoint` | Optional base URL, e.g. of an OpenAI compatible server; Ollama defaults to `http://localhost:11434`. Must be https if an API key or access token is sent to a host other than the local one |
| Authentication | `aiAuthMethod` | `ApiKey` (default) or `OAuth2ClientCredentials`, see [OAuth 2.0](#oauth-20) |
| Token URL | `aiTokenUrl` | Full URL of the OAuth 2.0 token endpoint, e.g. `https://sso.example.com/realms/<realm>/protocol/openid-connect/token` for Keycloak; required for OAuth 2.0, https unless a loopback address |
| Additional headers | `aiCustomHeaders` | JSON array of HTTP headers sent with every request to the provider (not to the token URL), e.g. `[{"name":"x-gateway-profile","value":"my-profile"}]` for an API gateway in front of the model; `[]` (default) for none. See [Additional headers](#additional-headers) |
| Credential | `aiCredentialId` | Id of the credential holding the API key as its secret, or for OAuth 2.0 the client id as user name and the client secret as secret; required except for Ollama. Key pairs are not offered |
| Context window | `aiContextWindowTokens` | Context window of the model in tokens; required |
| Max output tokens | `aiMaxOutputTokens` | 0 for the provider's default; must be smaller than the context window |
| Request timeout | `aiRequestTimeoutSeconds` | Seconds a request to the provider may take, 1 to 3600 (default 600), see [Request timeout](#request-timeout) |
| Reasoning effort | `aiReasoningEffort` | `ProviderDefault` (default, nothing is sent), `None`, `Low`, `Medium`, `High` or `ExtraHigh` for every request to the provider; any other value counts as `ProviderDefault`. See [Reasoning effort](#reasoning-effort) |
| Max iterations | `aiMaxIterationsPerRequest` | Model requests per user turn (default 10), see [Agent loop](#agent-loop) |
| Max consecutive errors | `aiMaxConsecutiveErrorsPerRequest` | Failed tool call rounds in a row before a turn fails (default 3) |
| Compaction reserve | `aiCompactionReserveTokens` | 0 for a quarter of the context window; must be smaller than the context window and larger than the max output tokens if those are set |
| AI chat | `aiChat` | `True` lets the users chat with the agent, see [AI functions](#ai-functions); off (`False`) by default and for any other value |
| AI check of reason | `aiReasonCheck` | `True` lets modellers run the reason check of a connection; off (`False`) by default and for any other value |
| Roles of the AI chat | `aiChatRoles` | JSON array of the role names allowed to chat, e.g. `["admin","modeller"]`; `[]` (default) for every user, see [AI functions](#ai-functions) |
| Roles of the reason check | `aiReasonCheckRoles` | JSON array of the role names allowed to run the reason check; `[]` (default) for every user |

The settings page checks the settings the way the harness does (`AiSettings.Validate`) and does not store invalid ones.
The harness checks them again when it reads them: without a provider, or with settings it cannot use, every run fails
with HTTP 500 and the reason is logged once per change (e.g. a missing credential), never with the API key. If the
settings cannot be read at all, e.g. while the API is not reachable, the last usable settings stay in effect.

### OpenAI APIs

OpenAI and OpenAI compatible servers are offered with two APIs, which share endpoint, authentication, additional
headers, request timeout and error log (`ChatClientFactory.CreateOpenAiClient`):

- `OpenAi`: the Chat Completions API (`/v1/chat/completions`, `OpenAIClient.GetChatClient`), which most OpenAI
  compatible servers offer.
- `OpenAiResponses`: the Responses API (`/v1/responses`, `OpenAIClient.GetResponsesClient`). Some models support function
  tools together with reasoning only there. `StatelessResponsesChatClient` sets on every request, also on one that
  brings options of the Responses API of its own:
  - `store: false`: the provider does not store the answer. So no response id comes back as conversation id, and every
    request carries the whole history, which the agent keeps and compacts itself as with the Chat Completions API; no
    `previous_response_id` is sent.
  - `include: ["reasoning.encrypted_content"]`: a reasoning model returns its reasoning encrypted, and the client sends
    it back with the tool results of the same turn, so the model keeps its reasoning between the tool calls although
    nothing is stored. Without encrypted content, the client leaves the reasoning out of the history.

  Some OpenAI compatible gateways send the timestamps of an answer (`created_at`, `completed_at`) with fractional
  seconds, e.g. `1764665604.512`; the OpenAI SDK reads them as integers and fails with a `FormatException` on the first
  event (`response.created`). SDK 2.14 reads `created_at` this way, later versions `completed_at` too. The maintainers
  of `openai/openai-dotnet` keep this strict on purpose (issues #864, #1006, #1513: only the OpenAI service is supported,
  which sends integers). `ResponsesTimestampPolicy`, a pipeline policy only of this provider, therefore rounds such
  timestamps down to whole seconds before the SDK reads the answer (`ResponsesTimestampNormalizer`): in a buffered answer
  and in the events of a streamed answer, which `TimestampNormalizingEventStream` passes on line by line without
  delaying them. Error answers and answers with whole seconds reach the SDK unchanged.

The Responses API is experimental in the OpenAI SDK 2.14 (`OPENAI001`), so the warning is suppressed only where it is
used (`ChatClientFactory`, `StatelessResponsesChatClient`, `ProviderStreamError`); a change of the API in a later SDK
version shows up when building. The stored value `OpenAi` keeps meaning the Chat Completions API; `OpenAiResponses` is
the last value of `AiProvider`, and the settings page lists both next to each other as "OpenAI (Chat Completions)" and
"OpenAI (Responses)".

### OAuth 2.0

For an OpenAI compatible server behind an authorization server such as Keycloak, the harness can authenticate with an
access token instead of an API key (`aiAuthMethod` = `OAuth2ClientCredentials`, provider `OpenAi` or `OpenAiResponses`
with an endpoint only):

- The token is requested with the client credentials grant (RFC 6749, 4.4) from `aiTokenUrl`, with client id and
  secret in the request body (`client_secret_post`) and without scope. The token client lives in FWO.Basics
  (`FWO.Basics.OAuth.OAuthTokenClient`) and is shared with the Azure login of the autodiscovery and of the firewall
  write library. It follows no redirects, does not decompress answers, reads at most 64 KB, times out after 30 seconds
  and always checks the certificate of the token endpoint.
- `CachedOAuthTokenProvider` keeps the token until 30 seconds before it expires (`expires_in`; a token without expiry
  for a minute, a short-lived one for half its lifetime); parallel runs share one renewal.
- `OAuthBearerPolicy` sets the token as `Authorization: Bearer` on every request of the OpenAI client. If the server
  answers 401, the token is dropped and the request is sent once more with a new token.
- The token provider belongs to the chat client, so a change of the AI settings, e.g. of the credential, starts with a
  new token.

### Additional headers

Some deployments put an API gateway in front of the model that needs headers of its own, e.g. the profile name of the
caller (`x-gateway-profile`) or the issuer of the bearer token (`token-issuer`). `aiCustomHeaders` adds such
headers to every request of the chat client, for every provider: OpenAI through a per-call pipeline policy
(`CustomHeadersPolicy`), Anthropic through `ClientOptions.ExtraHeaders`, Google through `HttpOptions.Headers` and
Ollama through `OllamaApiClient.DefaultRequestHeaders`. They are not sent to the token URL of OAuth 2.0.

The global config is readable by every role, so the headers are no place for secrets. `AiCustomHeaderList` (FWO.Data)
refuses the headers carrying the credentials of the providers (`Authorization`, `Proxy-Authorization`, `Cookie`,
`x-api-key`, `api-key`, `x-goog-api-key`) and those framing the message (`Host`, `Content-Type`, `Content-Length`,
hop-by-hop headers, ...). Names must be RFC 9110 tokens of at most 128 characters and occur once (ignoring case); values
consist of at most 2048 visible ASCII characters, spaces and tabs, so they cannot end the header line. At most 20
headers. The settings page, `AiSettings.Validate` in the harness and `ChatClientFactory` check them; an unreadable stored
value makes the settings unusable until it is saved again.

### Request timeout

The SDKs of the providers have differing default timeouts: 100 seconds for Ollama (`HttpClient.Timeout`) and OpenAI
(`NetworkTimeout`), none at all for Google, and for Anthropic a timeout derived from the maximum number of output tokens
of a request that is not streamed (30 seconds per 1000 tokens, at least 30 and at most 600 seconds, so 30 seconds for the
default of 1024 tokens; for Claude Opus 4 and 4.1 the SDK refuses such a request with more than 8192 tokens). The summary
of a long history (see [Context compaction](#context-compaction)) is such a request: a slow local model can need minutes for it, and as
it is cancelled by a timeout, the turn fails and the next turn tries again.

`aiRequestTimeoutSeconds` (`AiProviderSettings.RequestTimeout`) therefore replaces these defaults for every provider:

| Provider | Set as | Bounds |
|---|---|---|
| Ollama | `HttpClient.Timeout` of an HTTP client owned by the chat client | a request until the answer starts; for one that is not streamed, the whole generation |
| OpenAI | `OpenAIClientOptions.NetworkTimeout` | each attempt (the SDK retries up to 3 times); for a streamed answer each read |
| Anthropic | `ClientOptions.Timeout` | each attempt (the SDK retries up to 2 times); replaces the timeout derived from the output tokens and its refusal |
| Google | `HttpOptions.Timeout` (milliseconds) | each attempt, for a streamed answer the whole answer |

### Reasoning effort

`aiReasoningEffort` (`AiProviderSettings.ReasoningEffort`) sets how much a reasoning model thinks before it answers. It
applies to every request of the harness: the chat, the reason check and the summary of a long history.
`ChatClientFactory` sets it as `ChatOptions.Reasoning` of a request that does not set its own, and the client of each
provider translates it; `ProviderDefault` sets nothing, so the request carries no reasoning parameter and the model uses
its own default:

| Provider | `None` | `Low` to `High` | `ExtraHigh` |
|---|---|---|---|
| OpenAI (Chat Completions) | `reasoning_effort: none` | `reasoning_effort: low`, `medium`, `high` | `reasoning_effort: xhigh` |
| OpenAI (Responses) | `reasoning: {effort: none}` | `reasoning: {effort: low}`, `medium`, `high` | `reasoning: {effort: xhigh}` |
| Anthropic | `thinking: {type: disabled}` | `output_config: {effort: low}`, `medium`, `high` with `thinking: {type: adaptive}` | `output_config: {effort: xhigh}` with adaptive thinking |
| Google | `thinkingConfig: {thinkingBudget: 0}` | `thinkingConfig: {thinkingLevel: LOW}`, `MEDIUM`, `HIGH` | as `High` |
| Ollama | `think: false` | `think: low`, `medium`, `high` | as `High` |

Not every model accepts every value: a model that cannot reason may refuse any value other than `ProviderDefault`, and
a reasoning model may support only some of the values, e.g. many OpenAI models refuse `none` or `xhigh`. As the value
applies to every request, a value the model does not support makes every request fail; the UI shows E9034, and the
warning of `ProviderErrorLog` names the reason of the provider (see [Errors of the provider](#errors-of-the-provider)).
Then choose another value or `ProviderDefault`. Some models behind an OpenAI compatible
endpoint refuse function tools together with reasoning on `/v1/chat/completions`, e.g. an API gateway answering
`Function tools with reasoning_effort are not supported for <model> in /v1/chat/completions` in an event of the stream.
The chat then fails with E9045 (see [Errors of the provider](#errors-of-the-provider)), while the reason check, which
offers no tools, works; `None` or the Responses API (`OpenAiResponses`) lets such a model use the tools of the chat.

### Errors of the provider

The SDKs report an error answer of the provider without the URL they built from the endpoint. With the logger factory
of the harness, `ProviderErrorLog` therefore logs every answer with HTTP 4xx or 5xx as warning: provider, method, URL
(without user info, query and fragment), model, status and the first 500 characters of the content on one line. The
OpenAI client logs it with a per-try pipeline policy (`ProviderErrorLoggingPolicy`), the other clients with a handler
of their HTTP client (`ProviderErrorLoggingHandler`).

An API gateway in front of the model may answer a streamed request itself with HTTP 200, e.g. with a page or a JSON
document of its own. The OpenAI and Anthropic SDKs read such an answer as a stream without data and end it without
error, so the run would end without answer and without a trace in the log (the Google SDK fails on it itself):

- `ProviderErrorLoggingPolicy` logs every answer to a streamed request of the OpenAI client (one whose answer the SDK
  does not buffer) whose content type is not `text/event-stream`, with content type and the start of the content
  (`ProviderErrorLog.LogAnswerWithoutEventStream`), e.g. `... answered the streamed request POST https://.../v1/chat/completions
  for the model gpt-x with HTTP 200 OK and the content type application/json instead of text/event-stream: {...}`.
- The provider or an API gateway may also report an error in an event of the stream, which the SDKs end without
  exception; `ProviderStreamError` reads its text:
  - Chat Completions, e.g. `data: {"error": {"message": "..."}}`: the OpenAI SDK reads it as an update without content
    and without finish reason and keeps the error object only in the raw update.
  - Responses API, event `error`: Microsoft.Extensions.AI turns it into an `ErrorContent`, as it may do for other
    providers too.
  - Responses API, event `response.failed`: an update without content whose raw update holds the failed response with
    its error.
  - Responses API, event `response.incomplete`: the model stopped before the end of its answer, e.g. at
    `aiMaxOutputTokens` (`max_output_tokens`) or at a content filter (`content_filter`). Microsoft.Extensions.AI turns it
    into an update without content and, unlike the answer that is not streamed, without finish reason, so the reason
    would be lost; `ProviderStreamError` reads it as `the response is incomplete: <reason>`.
- `StreamAnswerGuardChatClient`, which `ChatClientFactory.Create` puts around the client of every provider, fails a
  streamed answer with `AiProviderInvalidAnswerException` (FWO.Basics) if an update holds such an error (the
  exception names its text, at most 500 characters on one line), or if the stream ends without any content and without
  finish reason. A model always sends one of them, even for an empty answer. The run is logged as failed with that
  text and ends with `RUN_ERROR` of the code `ProviderAnswerInvalid`, for which the UI tells the user that the AI
  provider sent no usable answer (E9045) instead of the general E9034; the text of the provider stays in the log.

### Reading the AI settings

The harness reads the AI settings with its own identity, the technical LDAP user `ai-harness` with the technical role
`ai-harness` (`Roles.AiHarness`):

- `MiddlewareTechnicalUserLogin` logs it in at the middleware server on the same host (`AuthenticationToken/GetTokenPair`,
  `ConfigFile.MiddlewareServerNativeUri`) with the password from `TechnicalUserPasswordFile`, which is read at every
  login. `FwoAiConfigReader` keeps the token until two minutes before it expires and renews it with the refresh token,
  or by a new login.
- With that token it reads the global config items of `AiSettings.kKeys` (`ai/getAiSettings.graphql`) and the
  credential they reference from the view `v_ai_provider_credential` (`ai/getAiProviderCredential.graphql`).
  `FwoAiSettingsSource` decrypts its secret with the main key of the host (`AesEnc.GetMainKey`).
- `AiSettingsRefresher` creates a new agent factory when the settings, or the API key, have changed, and returns the
  state of the settings in effect (`FWO.Data.Ai.AiSettingsApplyResult`). `AgentFactoryHolder` hands the current factory
  to each run; a replaced factory is disposed when the last run using it has ended. `AiSettingsRefreshService` runs the
  refresher in the background: every `SettingsRefreshSeconds`, or at once when the `AiSettingsRefreshTrigger` wakes it.

### Settings refresh

The UI asks the harness to read the AI settings at once after an admin saved them, or saved the credential they
reference, and shows how the harness applied them. The request has no body and carries the JWT of the admin:

```text
POST /agui/settings/refresh
```

- **Answer**: 200 with `{ "status": "Applied" | "NotConfigured" | "Invalid" | "ReadFailed", "detail": ... }`
  (`AiSettingsApplyResult`); `detail` is the reason for `Invalid` (never a secret), null otherwise. `ReadFailed` means
  the settings could not be read, e.g. as the API was not reachable; the settings in effect before stay. 504 if the
  reading does not finish within 30 seconds (`HarnessSettings.SettingsRefreshWaitTime`); it still applies the settings
  when it finishes. 503 if the harness stops before. 401 and 403 like a run, 403 also for users without the role admin.
- **One reading for all**: the request wakes up `AiSettingsRefreshService` and gets the result of the next reading that
  starts after it (`AiSettingsRefreshTrigger`), so that the reading sees what was saved before. Requests before a
  reading starts share it. The periodic reading stays, for changes made in other ways and when the UI cannot reach
  the harness.

The role `ai-harness` may only read the global config items of `AiSettings.kKeys` and the view
`v_ai_provider_credential` (`roles/database/files/sql/idempotent/fworch-ai.sql`), which returns the one credential the
config item `aiCredentialId` names. It cannot read any other credential or config item, nor change anything. Being a
technical role, it is refused by the AG-UI endpoint and the MCP server (`Roles.IsTechnicalOrAnonymous`).

The JWT public key is read from the FWO config file (`ConfigFile.JwtPublicKey`), like by the MCP server.

## Security

- The MCP server is called with the JWT of the request, so the tools are subject to that user's roles and permissions.
  The harness adds no rights of its own.
- The harness keeps no conversations, so it holds no firewall data between runs. The client holds the conversation,
  including the tool results, i.e. firewall data the user may read.
- The AG-UI input of a client never reaches the AI provider unfiltered: the agent passes only the kept conversation, the
  new input and the user's tools on, never system or developer messages or options of the client. Of the forwarded
  properties, only the [page of the UI](#ui-page) and the [language of the UI](#ui-language) reach the model: the page
  as a short path of letters, digits and `/-_.` in a note worded by the harness on the user's own message, the language
  as a short language name of letters, spaces and hyphens in the instructions worded by the MCP server.
- A JWT, an API key, an OAuth client secret or an access token is only sent over https, or over http to a loopback
  address.
- The API key or the OAuth client secret is stored encrypted in the credential store and never in the environment of
  the service. The harness reads it with a technical user that can read this one credential only, and keeps it in
  memory, like the access token; neither is logged.
- Exception details of failed tool calls are not passed on to the model, and run errors not to the client.
- A user can only stop their own runs; a stop request naming the run of another user is answered like one naming no
  run (404), so run ids of other users cannot be probed.
- Tools that are not marked read-only need an approval answer before they run. The harness takes the answer, and the
  call it names, from the client: the client acts for the user with the user's JWT, which bounds what the call can do.
- Tool results, the replies of the model and the conversation a client sends are untrusted data. The summary is
  written by the same model and replaces the summarized messages, so text injected into them, e.g. through a tool
  result, can carry over into it.

## Deployment

The installer deploys the harness with the MCP server (`install_ai_server`, see
[install-advanced.md](../../installer/install-advanced.md)): `roles/ai` publishes `FWO.Ai.Harness` on the middleware
host and runs it as the service `fworch-ai-harness` (`roles/ai/templates/fworch-ai-harness.service.j2`).

- It listens on `ai_harness_native_uri` (loopback, port `ai_harness_internal_port`, default 8891) and the Apache vhost
  of the middleware publishes the AG-UI endpoint under the same path (`ai_harness_agui_path`, `/agui`):
  `https://<middleware host>:8888/agui`. Keep `ai_harness_agui_path` in step with `HarnessServerSetup.kAgUiPath`.
  As the JWT of the user arrives there, the harness refuses to start if `ASPNETCORE_URLS` binds plain http to anything
  but `localhost` or a loopback address (`EndpointGuard.RequireHttpsOrLoopbackListener` in `FWO.Basics`): it logs the
  reason and exits with code 78.
- The unit sets `McpEndpoint` to `ai_mcp_native_mcp_uri` (`Harness__McpEndpoint`), the MCP server the installer deploys.
- The installer does not configure the AI provider, so runs fail until an admin sets it on the AI settings page, see
  [Settings](#settings).
- The installer creates the technical LDAP user `ai-harness` (`ai_harness_user_dn`, in `tree_operators.ldif.j2` and the
  10.1.0 LDAP upgrade) with a random password in `ai_harness_password_file` (`/usr/local/fworch/etc/secrets/ai_harness_pwd`,
  readable by the fworch user only), and sets it in LDAP on every run (`roles/middleware/tasks/set_ai_harness_password.yml`).
  The unit passes the user, the file and `ai_harness_settings_refresh_seconds` (`Harness__TechnicalUser`,
  `Harness__TechnicalUserPasswordFile`, `Harness__SettingsRefreshSeconds`).
- Like the MCP server, the unit hides the JWT signing key of the middleware (`InaccessiblePaths`).
- An uninstallation stops the service and removes its unit and files. Setting `install_ai_server=no` on an existing
  installation only removes `/agui` from the Apache vhost.

## Tests

The unit tests are in `roles/tests-unit/files/FWO.Ai.Tests`. They run the harness against the MCP server pipeline on a
test server, with a scripted chat client instead of a real AI provider, both directly (`FwoUserAgent`) and through the
AG-UI endpoint on a second test server (`HarnessServerTest`). `HarnessTurnInputTest`, `HarnessConversationFilterTest`
and `HarnessConversationSnapshotTest` test what a run takes from the conversation, what it sends to the provider and
what it returns; `HarnessUiPageTest` tests which pages are accepted and that the note on the user message stays in the
conversation while the instructions do not change. `HarnessUiLanguageTest` tests which languages are accepted and that
the instructions of the MCP server name the language of the run.
`HarnessAgentFeatureGateTest` tests the switches and roles of the AI functions, and that a reason check takes
no conversation and is offered no tools, in the agent and through the AG-UI endpoint. A strict mode of the scripted chat client rejects requests the way
the providers do (`ProviderHistoryRules`).
`HarnessFwoAiConfigReaderTest`, `HarnessFwoAiSettingsSourceTest`, `HarnessAiSettingsRefresherTest`,
`HarnessAgentFactoryHolderTest` and `HarnessTechnicalUserLoginTest` test reading and applying the AI settings;
`AiHarnessAccessGuardTest` in FWO.Test checks the Hasura permissions of the role `ai-harness`.
`HarnessKeepAliveAgentTest` tests the keep-alive events of a silent run, also through the server pipeline.
`HarnessProviderErrorLogTest` and `HarnessProviderErrorLoggingTest` test the log of the error answers and of the answers
without event stream against a provider stub, `HarnessStreamAnswerGuardTest` the failure of a stream holding an error or
without content and finish reason, and `HarnessRunErrorCodeTest` its `RUN_ERROR` code, also through the server pipeline.
`HarnessChatClientFactoryTest` tests the request defaults, the reasoning effort among them, and the requests of both
OpenAI APIs against a provider stub; `HarnessStatelessResponsesTest` tests the options of the Responses API, and
`HarnessResponsesTimestampTest` its answers with timestamps in fractional seconds.
`HarnessRunStopTest`, `HarnessStoppableModelClientTest`, `HarnessStoppableToolTest` and `HarnessRunRegistryTest` test
the parts of a stop; `HarnessFwoUserAgentStopTest` stops runs during the model answer, before the start, during a tool
call that finishes within the grace period or is cancelled on the MCP server after it, during parallel tool calls and
during the compaction; `HarnessRunStopEndpointTest` tests the stop request through the server pipeline (outcome
`cancelled` after the closed text message, runs of other users, refusals, run ids, and that it counts against the budget of runs).
`ClientHarnessTest` runs the chat client of the UI (`FWO.Ai.Client`, see [AI client](ai-client.md)) against the same
endpoint, over several runs of a conversation, through an interrupt, and with a model slower than the idle timeout of
the client, stops a run going on through the stop request of the client, and asks for a settings refresh as admin and
as another user. `HarnessSettingsRefreshEndpointTest` checks the settings refresh (result, roles, 504, rate limits) on a
harness that reads the settings from a fake source. Because they reference the harness sources,
the installer copies `FWO.Ai.Harness` to the middleware host next to `FWO.Ai.Mcp` (`roles/ai`).

The integration test `roles/tests-integration/tasks/test-ai-harness.yml` checks the installed service: its loopback
listener, the hidden JWT signing key, and that the harness and its Apache endpoint refuse runs without a token (401) and
of a user without an FWO role (403), and stop requests and settings refreshes likewise, which also shows that Apache
passes `/agui/stop` and `/agui/settings/refresh` on. It never sends a run of an FWO user, as that would reach the AI provider once one
is configured.

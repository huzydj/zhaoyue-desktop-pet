using System;
using System.Text.Json;

namespace Zhaoyue;

internal enum AgentApp { Codex, Claude, Pi }
internal enum AgentEvent { Ignore, Thinking, Working, Question, AsyncQuestion, Answer, Finished, Stopped, Child }

// Only inspect structural fields. No prompt, answer, tool arguments or results are
// deserialized into strings, kept in the monitor, or passed to the chat backend.
internal static class AgentEvents
{
    static JsonElement Field(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var prop) ? prop : default;
    static string? Tag(JsonElement value, string key) =>
        Field(value, key) is { ValueKind: JsonValueKind.String } prop ? prop.GetString() : null;

    // A session header can contain a very large instructions field. Look only at
    // its identity prefix. Do this even when attaching to an already running job.
    internal static bool? MainCodexThread(ReadOnlySpan<byte> header)
    {
        try
        {
            var reader = new Utf8JsonReader(header, isFinalBlock: false, state: default);
            while (reader.Read())
            {
                if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 2) continue;
                if (reader.ValueTextEquals("parent_thread_id"u8))
                {
                    if (!reader.Read()) return null;
                    if (reader.TokenType != JsonTokenType.Null) return false;
                    continue;
                }
                if (!reader.ValueTextEquals("source"u8)) continue;
                if (!reader.Read()) return null;
                return reader.TokenType == JsonTokenType.String && !reader.ValueTextEquals("subagent"u8);
            }
        }
        catch (JsonException) { return false; }
        return null;
    }

    internal static AgentEvent Parse(AgentApp app, ReadOnlyMemory<byte> line, DateTimeOffset now)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (Field(root, "timestamp") is { ValueKind: JsonValueKind.String } stamp &&
                stamp.TryGetDateTimeOffset(out var at) && now - at > TimeSpan.FromMinutes(2))
                return AgentEvent.Ignore;
            string? type = Tag(root, "type");
            var message = Field(root, "message");
            if (app == AgentApp.Codex) return Codex(type, Field(root, "payload"));
            if (app == AgentApp.Pi)
            {
                if (type != "message") return AgentEvent.Ignore;
                return Tag(message, "role") switch
                {
                    "user" => AgentEvent.Answer,
                    "toolResult" => AgentEvent.Working,
                    "assistant" => Tag(message, "stopReason") switch
                    {
                        "stop" => AgentEvent.Finished,
                        "aborted" or "error" or "length" => AgentEvent.Stopped,
                        "toolUse" => AgentEvent.Working,
                        _ => AgentEvent.Ignore
                    },
                    _ => AgentEvent.Ignore
                };
            }
            if (Field(root, "isSidechain").ValueKind == JsonValueKind.True) return AgentEvent.Child;
            if (type == "user") return AgentEvent.Answer;
            if (type != "assistant") return AgentEvent.Ignore;
            if (Field(root, "isApiErrorMessage").ValueKind == JsonValueKind.True) return AgentEvent.Stopped;
            if (Field(message, "content") is { ValueKind: JsonValueKind.Array } blocks)
                foreach (var block in blocks.EnumerateArray())
                    if (Tag(block, "type") == "tool_use" && Tag(block, "name") is "AskUserQuestion" or "ExitPlanMode")
                        return AgentEvent.Question;
            return Tag(message, "stop_reason") switch
            {
                "end_turn" or "stop_sequence" => AgentEvent.Finished,
                "max_tokens" or "refusal" => AgentEvent.Stopped,
                _ => AgentEvent.Working
            };
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return AgentEvent.Ignore; }
    }

    static AgentEvent Codex(string? type, JsonElement data)
    {
        var kind = Tag(data, "type");
        if (type == "event_msg")
            return kind switch
            {
                "task_started" or "turn_started" => AgentEvent.Answer,
                "agent_reasoning" => AgentEvent.Thinking,
                "user_message" => AgentEvent.Answer,
                "exec_approval_request" or "apply_patch_approval_request" or "request_user_input" => AgentEvent.Question,
                "task_complete" or "turn_complete" => AgentEvent.Finished,
                "turn_aborted" or "task_aborted" or "turn_failed" => AgentEvent.Stopped,
                _ => AgentEvent.Ignore
            };
        if (type != "response_item") return AgentEvent.Ignore;
        if (kind == "message" && Tag(data, "role") == "user") return AgentEvent.Answer;
        if (kind is "function_call" or "custom_tool_call")
            return Tag(data, "name") switch
            {
                "request_user_input_async" => AgentEvent.AsyncQuestion,
                "request_user_input" => AgentEvent.Question,
                _ => AgentEvent.Working
            };
        // request_user_input_async has an immediate tool receipt. User input
        // can arrive much later while other calls and reasoning continue.
        return kind switch
        {
            "reasoning" => AgentEvent.Thinking,
            "function_call_output" or "custom_tool_call_output" => AgentEvent.Working,
            _ => AgentEvent.Ignore
        };
    }
}

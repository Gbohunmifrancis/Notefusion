using System.Text.Json.Nodes;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Infrastructure.Ai;

namespace NoteFusion.Tests.Ai;

/// <summary>The conversation call's request and how it reads a reply.</summary>
public sealed class ClaudeChatBodyTests
{
    private static ClaudeChat Chat(JsonObject? schema = null) => new(
        "rules",
        [
            new ClaudeTool("one", "first", schema ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(), ["required"] = new JsonArray() }),
            new ClaudeTool("two", "second", new JsonObject { ["type"] = "object", ["additionalProperties"] = false }),
        ],
        new JsonArray(new JsonObject { ["role"] = "user", ["content"] = "hi" }),
        new JsonObject { ["type"] = "object" },
        "medium");

    [Fact]
    public void The_chat_body_caches_the_prompt_and_tools_and_never_forces_a_tool()
    {
        var body = ClaudeClient.ChatBody(Chat(), "claude-opus-5-5");
        Assert.Equal("ephemeral", (string?)body["system"]![0]!["cache_control"]!["type"]);
        Assert.Equal("ephemeral", (string?)body["tools"]!.AsArray().Last()!["cache_control"]!["type"]);
        Assert.Null(body["tools"]![0]!["cache_control"]);
        Assert.True((bool)body["tools"]![0]!["strict"]!);
        Assert.False((bool)body["tools"]![0]!["input_schema"]!["additionalProperties"]!);
        Assert.Null(body["tool_choice"]);
        Assert.Equal("default", (string?)body["fallbacks"]);
        Assert.Equal("ephemeral", (string?)body["cache_control"]!["type"]);
        Assert.Equal("medium", (string?)body["output_config"]!["effort"]);
        Assert.Equal("json_schema", (string?)body["output_config"]!["format"]!["type"]);
        Assert.Equal(16000, (int)body["max_tokens"]!);
        Assert.Equal("hi", (string?)body["messages"]![0]!["content"]);
    }

    [Fact]
    public void The_callers_schema_and_messages_are_not_changed()
    {
        var schema = new JsonObject { ["type"] = "object" };
        var chat = Chat(schema);
        var body = ClaudeClient.ChatBody(chat, "m");
        Assert.Null(schema["additionalProperties"]);
        Assert.NotSame(chat.Messages, body["messages"]);
    }

    [Fact]
    public void A_tool_use_reply_is_read_with_its_blocks_and_token_counts()
    {
        var json = """
            {"stop_reason":"tool_use","content":[{"type":"thinking","thinking":"hm","signature":"s"},{"type":"tool_use","id":"t1","name":"one","input":{}}],
             "usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":7}}
            """;
        var reply = ClaudeClient.ReadReply(json);
        Assert.True(reply.IsSuccess);
        Assert.Equal("tool_use", reply.Value.StopReason);
        Assert.Equal(2, reply.Value.Content.Count);
        Assert.Equal("thinking", (string?)reply.Value.Content[0]!["type"]);
        Assert.Equal(new ClaudeUsage(10, 5, 7, 0), reply.Value.Usage);
    }

    [Fact]
    public void A_refused_reply_is_declined_and_only_a_chat_reads_it_so()
    {
        Assert.Equal(AiErrors.Declined, ClaudeClient.ReadReply("""{"stop_reason":"refusal","content":[]}""").Error);
        // Every other Claude caller (AskAsync) keeps its plain failure.
        Assert.Equal("AI_FAILED", ClaudeClient.Read("""{"stop_reason":"refusal","content":[]}""").Error.Code);
    }

    [Fact]
    public void A_reply_cut_off_at_max_tokens_is_a_failure() =>
        Assert.True(ClaudeClient.ReadReply("""{"stop_reason":"max_tokens","content":[]}""").IsFailure);
}

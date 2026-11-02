using System.Text.Json.Nodes;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Infrastructure.Ai;

namespace NoteFusion.Tests.Ai;

/// <summary>The shared Claude client's request and how it reads an answer.</summary>
public sealed class ClaudeClientTests
{
    private static readonly JsonObject Schema = new() { ["type"] = "object" };

    [Fact]
    public void The_request_caches_the_system_prompt_holds_the_answer_to_the_schema_and_puts_files_before_the_question()
    {
        var ask = new ClaudeAsk("rules", "question", Schema, Effort: "low", MaxTokens: 900,
            Files: [new ClaudeFile("image/jpeg", [1, 2, 3]), new ClaudeFile("application/pdf", [4])]);

        var body = ClaudeClient.Body(ask, "claude-opus-5-5");

        Assert.Equal("claude-opus-5-5", (string?)body["model"]);
        Assert.Equal(900, (int)body["max_tokens"]!);
        Assert.Equal("ephemeral", (string?)body["system"]![0]!["cache_control"]!["type"]);
        Assert.Equal("rules", (string?)body["system"]![0]!["text"]);
        Assert.Equal("low", (string?)body["output_config"]!["effort"]);
        Assert.Equal("json_schema", (string?)body["output_config"]!["format"]!["type"]);
        Assert.Equal("default", (string?)body["fallbacks"]);
        Assert.Null(body["thinking"]);   // adaptive is the model's own default
        Assert.Null(body["temperature"]);
        var content = body["messages"]![0]!["content"]!.AsArray();
        Assert.Equal(["image", "document", "text"], content.Select(c => (string?)c!["type"]));
        Assert.Equal("AQID", (string?)content[0]!["source"]!["data"]);
        Assert.Equal("question", (string?)content[2]!["text"]);
    }

    [Fact]
    public void An_answer_is_its_last_text_block_and_a_refusal_or_a_cut_off_answer_is_a_plain_failure()
    {
        static string Answer(string stop = "end_turn", string text = "{\"a\":1}") =>
            $$"""{"stop_reason":"{{stop}}","content":[{"type":"thinking","thinking":""},{"type":"text","text":{{System.Text.Json.JsonSerializer.Serialize(text)}}}]}""";

        Assert.Equal("{\"a\":1}", ClaudeClient.Read(Answer()).Value);
        Assert.Contains("declined", ClaudeClient.Read(Answer("refusal")).Error.Message);
        Assert.Contains("too long", ClaudeClient.Read(Answer("max_tokens")).Error.Message);
        Assert.Equal("AI_FAILED", ClaudeClient.Read("not json").Error.Code);
        Assert.Equal("AI_FAILED", ClaudeClient.Read("""{"stop_reason":"end_turn","content":[]}""").Error.Code);
    }
}

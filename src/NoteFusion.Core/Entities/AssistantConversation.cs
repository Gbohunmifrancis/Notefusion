using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>One thread with Notes, the in-app assistant, optionally about one saved sheet.</summary>
public class AssistantConversation : BaseEntity
{
    public const int TitleMaxLength = 80;
    public const int SummaryMaxLength = 4000;

    private AssistantConversation() { } // EF Core

    public Guid UserId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public Guid? SheetId { get; private set; }

    /// <summary>A short summary of the turns before <see cref="SummarisedThrough"/>.</summary>
    public string? Summary { get; private set; }
    public int SummarisedThrough { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// When the owner deleted it. The row stays so its turns keep counting the credits they held or were charged (credits are
    /// counted from turn rows), but what was said is gone and every route treats it as not found.
    /// </summary>
    public DateTime? DeletedAtUtc { get; private set; }

    public static AssistantConversation Start(Guid userId, Guid? sheetId, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            SheetId = sheetId,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
        };

    public void Rename(string title)
    {
        var text = Guard.NotNullOrWhiteSpace(title).Trim();
        Title = text.Length <= TitleMaxLength ? text : text[..TitleMaxLength];
    }

    public void Summarised(string summary, int throughIndex, DateTime utcNow)
    {
        var text = Guard.NotNullOrWhiteSpace(summary).Trim();
        Summary = text.Length <= SummaryMaxLength ? text : text[..SummaryMaxLength];
        SummarisedThrough = throughIndex;
        UpdatedAtUtc = utcNow;
    }

    public void Touch(DateTime utcNow) => UpdatedAtUtc = utcNow;

    /// <summary>The owner deleted it: hidden for good, its title and summary cleared.</summary>
    public void Delete(DateTime utcNow)
    {
        Title = string.Empty;
        Summary = null;
        SummarisedThrough = 0;
        DeletedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }
}

/// <summary>One question to Notes and its answer, in order within its conversation.</summary>
public class AssistantTurn : BaseEntity
{
    public const int TextMaxLength = 2000;
    public const int StageMaxLength = 120;
    public const int ToolsMaxLength = 400;

    /// <summary>
    /// The <see cref="ErrorCode"/> of a turn Claude declined (the Application's <c>AiErrors.Declined</c>): counted towards
    /// Notes' automatic pause, and kept through <see cref="Scrub"/> so deleting the conversation does not undo it.
    /// </summary>
    public const string DeclinedCode = "AI_DECLINED";

    private AssistantTurn() { } // EF Core

    public Guid ConversationId { get; private set; }
    public Guid UserId { get; private set; }
    public int Index { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public string? PageJobId { get; private set; }
    public string? PageUploadKey { get; private set; }
    public string? PageMediaType { get; private set; }
    public AssistantTurnStatus Status { get; private set; }
    public string? Stage { get; private set; }
    public string? AnswerJson { get; private set; }
    public string? ErrorCode { get; private set; }
    public string ToolsUsed { get; private set; } = string.Empty;
    public AssistantCreditPool Pool { get; private set; }
    public int CreditsHeld { get; private set; }
    public int CreditsCharged { get; private set; }
    public int InputTokens { get; private set; }
    public int OutputTokens { get; private set; }
    public int CacheReadTokens { get; private set; }
    public int CacheWriteTokens { get; private set; }
    public string Effort { get; private set; } = string.Empty;
    public string? DeviceFingerprint { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? StartedAtUtc { get; private set; }
    public DateTime? EndedAtUtc { get; private set; }

    public static AssistantTurn Queue(Guid conversationId, Guid userId, int index, string text, AssistantCreditPool pool,
        int held, string effort, string? device, DateTime utcNow)
    {
        var body = (text ?? string.Empty).Trim();
        return new AssistantTurn
        {
            Id = Guid.NewGuid(),
            ConversationId = Guard.AgainstEmpty(conversationId),
            UserId = Guard.AgainstEmpty(userId),
            Index = index,
            Text = body.Length <= TextMaxLength ? body : body[..TextMaxLength],
            Status = AssistantTurnStatus.Queued,
            Pool = pool,
            CreditsHeld = held,
            Effort = effort,
            DeviceFingerprint = device,
            CreatedAtUtc = utcNow,
        };
    }

    public void AttachPage(string jobId, string uploadKey, string mediaType)
    {
        PageJobId = jobId;
        PageUploadKey = uploadKey;
        PageMediaType = mediaType;
    }

    public void Start(DateTime utcNow)
    {
        Status = AssistantTurnStatus.Running;
        StartedAtUtc = utcNow;
    }

    public void SetStage(string stage)
        => Stage = stage.Length <= StageMaxLength ? stage : stage[..StageMaxLength];

    public void AddUsage(int input, int output, int cacheRead, int cacheWrite)
    {
        InputTokens += input;
        OutputTokens += output;
        CacheReadTokens += cacheRead;
        CacheWriteTokens += cacheWrite;
    }

    public void UsedTool(string name)
    {
        var tools = ToolsUsed.Length == 0 ? name : ToolsUsed + "," + name;
        ToolsUsed = tools.Length <= ToolsMaxLength ? tools : tools[..ToolsMaxLength];
    }

    /// <summary>Settles the turn; what is charged never passes what was held.</summary>
    public void Answer(string json, int charged, DateTime utcNow)
    {
        AnswerJson = json;
        CreditsCharged = Math.Clamp(charged, 0, CreditsHeld);
        Status = AssistantTurnStatus.Answered;
        Stage = null;
        EndedAtUtc = utcNow;
    }

    public void Fail(string code, DateTime utcNow)
    {
        ErrorCode = code;
        CreditsCharged = 0;
        Status = AssistantTurnStatus.Failed;
        Stage = null;
        EndedAtUtc = utcNow;
    }

    /// <summary>
    /// Its conversation was deleted: what was asked and answered is cleared, while the pool, the credits held and charged, the
    /// token counts, the device and the time stay, so the credits and the console still count it, and so does a declined
    /// turn's code (<see cref="DeclinedCode"/>), so the requests Claude declined still count. The page goes separately.
    /// </summary>
    public void Scrub()
    {
        Text = string.Empty;
        AnswerJson = null;
        Stage = null;
        if (ErrorCode != DeclinedCode)
            ErrorCode = null;
    }

    /// <summary>The photo or PDF behind the question is gone from the store; the turn no longer points at it.</summary>
    public void ForgetPage()
    {
        PageJobId = null;
        PageUploadKey = null;
        PageMediaType = null;
    }
}

/// <summary>An edit to a saved sheet Notes offered; nothing changes until the owner applies it.</summary>
public class AssistantProposal : BaseEntity
{
    public const int ReasonMaxLength = 300;

    private AssistantProposal() { } // EF Core

    public Guid TurnId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid SheetId { get; private set; }
    public string EditsJson { get; private set; } = "[]";
    public string Reason { get; private set; } = string.Empty;
    public AssistantProposalStatus Status { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? DecidedAtUtc { get; private set; }

    public static AssistantProposal Offer(Guid turnId, Guid userId, Guid sheetId, string editsJson, string reason, DateTime utcNow)
    {
        var why = (reason ?? string.Empty).Trim();
        return new AssistantProposal
        {
            Id = Guid.NewGuid(),
            TurnId = Guard.AgainstEmpty(turnId),
            UserId = Guard.AgainstEmpty(userId),
            SheetId = Guard.AgainstEmpty(sheetId),
            EditsJson = Guard.NotNullOrWhiteSpace(editsJson),
            Reason = why.Length <= ReasonMaxLength ? why : why[..ReasonMaxLength],
            Status = AssistantProposalStatus.Offered,
            CreatedAtUtc = utcNow,
        };
    }

    public void Decide(bool applied, DateTime utcNow)
    {
        Status = applied ? AssistantProposalStatus.Applied : AssistantProposalStatus.Dismissed;
        DecidedAtUtc = utcNow;
    }
}

using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

// Notes' API (AssistantController): the home (credits and conversations), a conversation opened (on a sheet the caller may read),
// its thread, its delete, a message (with a page sent for transcription as it goes) and a proposal applied or dismissed. Every one
// asks AssistantAccess first, so while Notes is off or not allowed each answers 404 ASSISTANT_OFF; anything that is not the
// caller's own, or a conversation they deleted, is ASSISTANT_NOT_FOUND.

/// <summary>
/// The keys a message holds on the quota gate while it counts and holds its credits: the account's, and for a free account its
/// phone's and inbox's (a free account's credits are shared across them). Notes' own, never the transcription's
/// (<see cref="QuotaGateExtensions"/>): a page's <see cref="SubmitTranscriptionCommand"/> takes those inside the message's lease,
/// and the in-process gate is not re-entrant.
/// </summary>
public static class AssistantGate
{
    public static string UserKey(Guid userId) => $"assistant-user:{userId}";

    public static string? DeviceKey(string? fingerprint) => fingerprint is null ? null : $"assistant-device:{fingerprint}";

    public static string? MailboxKey(string? canonicalEmail) => canonicalEmail is null ? null : $"assistant-mailbox:{canonicalEmail}";
}

/// <summary>A page's file: a photo (JPG, PNG, WebP) or a PDF, by its name's extension, as the Sheet music tab takes them.</summary>
public static class AssistantPageFiles
{
    public const string Staff = "staff", Solfa = "solfa";

    /// <summary>The media type of a page named <paramref name="fileName"/>; null for anything that is not one.</summary>
    public static string? MediaTypeOf(string? fileName) => Path.GetExtension(fileName ?? "").ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        _ => null,
    };

    public static bool IsSolfa(string? notation) => string.Equals(notation?.Trim(), Solfa, StringComparison.OrdinalIgnoreCase);

    public static bool IsNotation(string? notation)
        => string.IsNullOrWhiteSpace(notation) || IsSolfa(notation) || string.Equals(notation.Trim(), Staff, StringComparison.OrdinalIgnoreCase);
}

// ── Home ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

public sealed record GetAssistantHomeQuery : IRequest<Result<AssistantHomeDto>>
{
    /// <summary>The newest conversations listed.</summary>
    public const int Conversations = 50;
}

public sealed class GetAssistantHomeQueryHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IDeviceFingerprint device, AssistantSettings settings,
    IClaude claude)
    : IRequestHandler<GetAssistantHomeQuery, Result<AssistantHomeDto>>
{
    public async Task<Result<AssistantHomeDto>> Handle(GetAssistantHomeQuery request, CancellationToken ct)
    {
        var access = await AssistantAccess.CheckAsync(settings, user, db, ct);
        if (access.IsFailure)
            return access.Error;
        var userId = user.UserId!.Value;

        var balance = await AssistantCredits.ReadAsync(db, clock, settings, userId, device.Current, ct);
        var conversations = await db.AssistantConversations.AsNoTracking()
            .Where(c => c.UserId == userId && c.DeletedAtUtc == null)
            .OrderByDescending(c => c.UpdatedAtUtc)
            .Take(GetAssistantHomeQuery.Conversations)
            .Select(c => new AssistantConversationDto(c.Id, c.Title, c.SheetId, c.UpdatedAtUtc))
            .ToListAsync(ct);
        var state = await AssistantAbuse.StateAsync(db, userId, settings, clock.UtcNow, ct);
        var restriction = state.Blocked || state.Paused
            ? new AssistantRestrictionDto(state.Blocked, state.Paused, state.PausedUntilUtc)
            : null;
        int? messagesLeft = settings.MessagesPerDay > 0 ? Math.Max(0, settings.MessagesPerDay - state.MessagesToday) : null;
        return new AssistantHomeDto(AssistantDtoMapping.Credits(balance, settings), conversations, restriction, messagesLeft, !claude.Ready);
    }
}

// ── A conversation ───────────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Opens a conversation, about <paramref name="SheetId"/> when given: the caller's own sheet or one their choir shares.</summary>
public sealed record StartAssistantConversationCommand(Guid? SheetId) : IRequest<Result<AssistantConversationDto>>;

public sealed class StartAssistantConversationCommandHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, AssistantSettings settings, SheetTools sheets)
    : IRequestHandler<StartAssistantConversationCommand, Result<AssistantConversationDto>>
{
    public async Task<Result<AssistantConversationDto>> Handle(StartAssistantConversationCommand request, CancellationToken ct)
    {
        var access = await AssistantAccess.CheckAsync(settings, user, db, ct);
        if (access.IsFailure)
            return access.Error;
        var userId = user.UserId!.Value;

        // The same rule the tools read the sheet by: someone else's, or a choir's the caller is no longer in, is not found.
        if (request.SheetId is { } sheetId && (await sheets.SummaryAsync(userId, sheetId, null, ct)).IsFailure)
            return AssistantErrors.NotFound;

        var conversation = AssistantConversation.Start(userId, request.SheetId, clock.UtcNow);
        db.AssistantConversations.Add(conversation);
        await db.SaveChangesAsync(ct);
        return AssistantDtoMapping.Conversation(conversation);
    }
}

/// <summary>A conversation of the caller's and its newest <see cref="Turns"/> turns, oldest first.</summary>
public sealed record GetAssistantThreadQuery(Guid ConversationId) : IRequest<Result<AssistantThreadDto>>
{
    public const int Turns = 200;
}

public sealed class GetAssistantThreadQueryHandler(IApplicationDbContext db, ICurrentUser user, AssistantSettings settings)
    : IRequestHandler<GetAssistantThreadQuery, Result<AssistantThreadDto>>
{
    public async Task<Result<AssistantThreadDto>> Handle(GetAssistantThreadQuery request, CancellationToken ct)
    {
        var access = await AssistantAccess.CheckAsync(settings, user, db, ct);
        if (access.IsFailure)
            return access.Error;
        var userId = user.UserId!.Value;

        var conversation = await db.AssistantConversations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.ConversationId && c.UserId == userId && c.DeletedAtUtc == null, ct);
        if (conversation is null)
            return AssistantErrors.NotFound;

        var turns = await db.AssistantTurns.AsNoTracking()
            .Where(t => t.ConversationId == conversation.Id)
            .OrderByDescending(t => t.Index)
            .Take(GetAssistantThreadQuery.Turns)
            .ToListAsync(ct);
        turns.Reverse();
        var turnIds = turns.Select(t => t.Id).ToList();
        var proposals = await db.AssistantProposals.AsNoTracking()
            .Where(p => p.UserId == userId && turnIds.Contains(p.TurnId))
            .ToDictionaryAsync(p => p.Id, ct);

        return new AssistantThreadDto(
            AssistantDtoMapping.Conversation(conversation),
            [.. turns.Select(t => AssistantDtoMapping.Turn(t, proposals))]);
    }
}

/// <summary>
/// Deletes a conversation of the caller's. Its row and its turns' rows stay, so the credits they held or were charged still count
/// (credits are counted from turn rows; deleting them handed the credits back), but what was said goes: the conversation is
/// hidden and its title and summary cleared, each turn's question and answer cleared (<see cref="AssistantTurn.Scrub"/>), a turn
/// still waiting ended uncharged so it never runs, the proposals deleted, and the pages deleted from the store once that is saved
/// (a page the store kept stays named for the 7-day sweep). Refused with <see cref="AssistantErrors.Busy"/> while a turn is being
/// answered, or when the worker claims one as the delete is written. Holds the account's message lease
/// (<see cref="AssistantGate.UserKey"/>), so a message and a delete never interleave.
/// </summary>
public sealed record DeleteAssistantConversationCommand(Guid ConversationId) : IRequest<Result>;

public sealed class DeleteAssistantConversationCommandHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, IQuotaGate gate, IAssistantUploads uploads,
    AssistantSettings settings)
    : IRequestHandler<DeleteAssistantConversationCommand, Result>
{
    /// <summary>A waiting turn's end when its conversation is deleted (cleared by the scrub with the rest).</summary>
    private const string Deleted = "ASSISTANT_DELETED";

    public async Task<Result> Handle(DeleteAssistantConversationCommand request, CancellationToken ct)
    {
        var access = await AssistantAccess.CheckAsync(settings, user, db, ct);
        if (access.IsFailure)
            return access.Error;
        var userId = user.UserId!.Value;
        await using var lease = await gate.AcquireAsync(AssistantGate.UserKey(userId), ct);

        var conversation = await db.AssistantConversations
            .FirstOrDefaultAsync(c => c.Id == request.ConversationId && c.UserId == userId && c.DeletedAtUtc == null, ct);
        if (conversation is null)
            return AssistantErrors.NotFound;

        var turns = await db.AssistantTurns.Where(t => t.ConversationId == conversation.Id).ToListAsync(ct);
        if (turns.Any(t => t.Status == AssistantTurnStatus.Running))
            return AssistantErrors.Busy;
        // Proposals point at their turn without a foreign key, so they go by hand.
        var turnIds = turns.Select(t => t.Id).ToList();
        var proposals = await db.AssistantProposals.Where(p => turnIds.Contains(p.TurnId)).ToListAsync(ct);

        var now = clock.UtcNow;
        db.AssistantProposals.RemoveRange(proposals);
        foreach (var turn in turns)
        {
            if (turn.Status == AssistantTurnStatus.Queued)
                turn.Fail(Deleted, now);
            turn.Scrub();
        }
        conversation.Delete(now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A turn's status is a concurrency token: the worker started a queued one as we wrote. Nothing was changed.
            return AssistantErrors.Busy;
        }

        // The pages, now the scrub is saved (a refused delete keeps them), whatever happens to the request from here.
        await AssistantPages.DeleteAsync(db, uploads, turns);
        return Result.Success();
    }
}

/// <summary>The owner applied (the sheet already changed, through Fix a note) or dismissed a proposal Notes offered.</summary>
public sealed record DecideAssistantProposalCommand(Guid ProposalId, bool Applied) : IRequest<Result>;

public sealed class DecideAssistantProposalCommandHandler(
    IApplicationDbContext db, ICurrentUser user, IDateTimeProvider clock, AssistantSettings settings)
    : IRequestHandler<DecideAssistantProposalCommand, Result>
{
    public async Task<Result> Handle(DecideAssistantProposalCommand request, CancellationToken ct)
    {
        var access = await AssistantAccess.CheckAsync(settings, user, db, ct);
        if (access.IsFailure)
            return access.Error;
        var userId = user.UserId!.Value;

        // Only while its conversation stands (a deleted one's proposals are deleted with it).
        var proposal = await db.AssistantProposals.FirstOrDefaultAsync(
            p => p.Id == request.ProposalId && p.UserId == userId
                 && db.AssistantTurns.Any(t => t.Id == p.TurnId
                                              && db.AssistantConversations.Any(c => c.Id == t.ConversationId && c.DeletedAtUtc == null)),
            ct);
        if (proposal is null)
            return AssistantErrors.NotFound;
        proposal.Decide(request.Applied, clock.UtcNow);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

// ── A message ────────────────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// A message to Notes in one of the caller's conversations, with a photo or PDF of a page when given (<paramref name="Notation"/>
/// "staff", the default, or "solfa", as the Sheet music tab reads it). Queued for the turn worker, holding its credits.
/// </summary>
/// <remarks>
/// Checked in the handler, after <see cref="AssistantAccess"/> (a pipeline validator would answer 422 before it, telling a caller
/// Notes is hidden from that the route exists): words up to <see cref="AssistantTurn.TextMaxLength"/>, needed unless a page
/// comes; a page named as a photo or PDF; the notation "staff", "solfa" or none.
/// </remarks>
public sealed record SendAssistantMessageCommand(
    Guid ConversationId, string Text, Stream? Page, string? PageFileName, string? PageContentType, string? Notation)
    : IRequest<Result<AssistantTurnDto>>;

/// <summary>
/// In order: access; the message itself (<see cref="SendAssistantMessageCommand"/>'s rules); Claude set up (<see cref="AiErrors.Off"/>);
/// the message's own gate lease (<see cref="AssistantGate"/>); the caller's conversation, read under the lease (a delete holds it
/// too); the misuse rules, also under the lease (<see cref="AssistantAbuse"/>: an admin's block, the automatic pause, which never
/// stops an admin, and the day's count of messages, <see cref="AssistantSettings.MessagesPerDay"/>, whatever they cost); the
/// day's ceiling, then the credits (<see cref="AssistantErrors.DailyLimit"/> before <see cref="AssistantErrors.NoCredits"/>);
/// a phone named for a free account's credits (<see cref="AssistantErrors.DeviceRequired"/>); with a page, the page made ready for
/// Claude and kept, then sent for transcription as it was uploaded (a refusal deletes the kept page and is the message's refusal,
/// with the transcription's own code); and the turn queued holding its credits, which rings the turn worker as it is saved.
/// Nothing is held, kept or queued for a message that is refused, and once the page's transcription has started the turn is saved
/// whatever happens to the request.
/// </summary>
public sealed class SendAssistantMessageCommandHandler(
    IApplicationDbContext db,
    ICurrentUser user,
    IDateTimeProvider clock,
    IDeviceFingerprint device,
    IQuotaGate gate,
    ISender sender,
    IAssistantUploads uploads,
    IPageImages pages,
    IClaude claude,
    AssistantSettings settings)
    : IRequestHandler<SendAssistantMessageCommand, Result<AssistantTurnDto>>
{
    public async Task<Result<AssistantTurnDto>> Handle(SendAssistantMessageCommand request, CancellationToken ct)
    {
        var access = await AssistantAccess.CheckAsync(settings, user, db, ct);
        if (access.IsFailure)
            return access.Error;
        if (Check(request) is { } invalid)
            return invalid;
        // Without Claude every turn would fail: nothing is held, kept or sent for transcription for one.
        if (!claude.Ready)
            return AiErrors.Off;
        var userId = user.UserId!.Value;

        // Read once: the gate and the turn must name the same phone.
        var fingerprint = device.Current;
        var pro = (await ProStatus.ReadAsync(db, clock, userId, ct)).IsPro;
        var mailbox = pro ? null : await TrialUsage.MailboxOfAsync(db, userId, ct);
        await using var lease = await gate.AcquireAllAsync(
            pro
                ? [AssistantGate.UserKey(userId)]
                : [AssistantGate.UserKey(userId), AssistantGate.DeviceKey(fingerprint), AssistantGate.MailboxKey(mailbox)],
            ct);

        // Under the lease, which a delete holds too: the conversation cannot be deleted between this read and the turn's save.
        var conversation = await db.AssistantConversations
            .FirstOrDefaultAsync(c => c.Id == request.ConversationId && c.UserId == userId && c.DeletedAtUtc == null, ct);
        if (conversation is null)
            return AssistantErrors.NotFound;

        // Under the lease too, so a block or a pause written as this message waited for it still stops it.
        var state = await AssistantAbuse.StateAsync(db, userId, settings, clock.UtcNow, ct);
        if (state.Blocked)
            return AssistantErrors.Blocked;
        if (state.Paused)
            return AssistantErrors.Paused;
        if (settings.MessagesPerDay > 0 && state.MessagesToday >= settings.MessagesPerDay)
            return AssistantErrors.DailyLimit;

        var hasPage = request.Page is not null;
        var hold = AssistantCredits.HoldFor(hasPage, settings);
        var balance = await AssistantCredits.ReadAsync(db, clock, settings, userId, fingerprint, ct);
        if (hold > balance.DailyLeft(settings))
            return AssistantErrors.DailyLimit;
        if (balance.PoolFor(hold, settings) is not { } pool)
            return AssistantErrors.NoCredits(balance.ResetsAtUtc);
        // A free account's credits are counted per phone as well as per account and inbox, as the trial's are: with no phone named
        // only the inbox could be, and every new account would bring its ten again. An admin is not asked for one.
        if (pool == AssistantCreditPool.Free && fingerprint is null
            && !await db.Users.AnyAsync(u => u.Id == userId && u.Role == UserRole.Admin && u.IsActive, ct))
            return AssistantErrors.DeviceRequired;

        (string JobId, string Key, string MediaType)? page = null;
        if (request.Page is not null)
        {
            var sent = await SendPageAsync(userId, request, ct);
            if (sent.IsFailure)
                return sent.Error;
            page = sent.Value;
        }

        // From here a page's transcription may be running: the turn is saved whatever the request does, so no job is ever left
        // without the turn that asked for it.
        var done = page is null ? ct : CancellationToken.None;
        var index = (await db.AssistantTurns.Where(t => t.ConversationId == conversation.Id).MaxAsync(t => (int?)t.Index, done) ?? -1) + 1;
        var now = clock.UtcNow;
        var turn = AssistantTurn.Queue(
            conversation.Id, userId, index, request.Text ?? "", pool, hold, AssistantTurnRunner.EffortFor(hasPage), fingerprint, now);
        if (page is { } attached)
            turn.AttachPage(attached.JobId, attached.Key, attached.MediaType);
        db.AssistantTurns.Add(turn);
        conversation.Touch(now);
        await db.SaveChangesAsync(done);
        return AssistantDtoMapping.Turn(turn, new Dictionary<Guid, AssistantProposal>());
    }

    /// <summary>The message's own rules, or null when it keeps them.</summary>
    private static Error? Check(SendAssistantMessageCommand request)
    {
        if (request.Text is { Length: > AssistantTurn.TextMaxLength })
            return AssistantErrors.MessageTooLong;
        if (request.Page is null && string.IsNullOrWhiteSpace(request.Text))
            return AssistantErrors.EmptyMessage;
        if (request.Page is not null && AssistantPageFiles.MediaTypeOf(request.PageFileName) is null)
            return AssistantErrors.PageType;
        if (!AssistantPageFiles.IsNotation(request.Notation))
            return AssistantErrors.Notation;
        return null;
    }

    /// <summary>
    /// The page made ready for Claude (refused before anything starts when it is no page) and kept, then sent for transcription
    /// as it was uploaded (the engine reads its own copy); when the transcription is refused, the kept page is deleted. Returns
    /// the job, the kept page's key and its media type.
    /// </summary>
    private async Task<Result<(string JobId, string Key, string MediaType)>> SendPageAsync(
        Guid userId, SendAssistantMessageCommand request, CancellationToken ct)
    {
        var mediaType = AssistantPageFiles.MediaTypeOf(request.PageFileName)!;
        byte[] original;
        using (var buffer = new MemoryStream())
        {
            await request.Page!.CopyToAsync(buffer, ct);
            original = buffer.ToArray();
        }
        var ready = pages.Prepare(original, mediaType);
        if (ready.IsFailure)
            return ready.Error;
        // Kept first: a store that is down refuses the message before a transcription is spent on it.
        var key = await uploads.SaveAsync(userId, ready.Value.Data, ready.Value.MediaType, ct);
        if (key.IsFailure)
            return key.Error;

        Result<string> job;
        try
        {
            job = await sender.Send(new SubmitTranscriptionCommand(
                new MemoryStream(original, writable: false), request.PageFileName!, TranscriptionMode.Melody, null, null,
                ContentType: request.PageContentType, SizeBytes: original.Length,
                SolfaPage: AssistantPageFiles.IsSolfa(request.Notation)), ct);
        }
        catch
        {
            await uploads.DeleteAsync([key.Value], CancellationToken.None);
            throw;
        }
        if (job.IsFailure)
        {
            await uploads.DeleteAsync([key.Value], CancellationToken.None);
            return job.Error;
        }
        return (job.Value, key.Value, ready.Value.MediaType);
    }
}

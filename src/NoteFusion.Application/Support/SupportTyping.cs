using System.Collections.Concurrent;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Support;

// "Typing…" and "online / last seen" in the support chat. Nothing here is stored but the customer's last-seen stamp: a
// typing note is a live event on the thread's own stream (the customer's chat) or the console's feed, said again every few
// seconds while someone types and forgotten by the clients a few seconds after the last one.

/// <summary>Who is typing, as the live event says it: <c>{ name }</c> to the customer, <c>{ conversationId }</c> to the console.</summary>
public sealed record SupportTypingDto(string? Name = null, Guid? ConversationId = null);

public static class SupportTyping
{
    /// <summary>How long the clients show "typing…" after the last note (they send one at most every 3 s while typing).</summary>
    public static readonly TimeSpan ShownFor = TimeSpan.FromSeconds(6);

    /// <summary>One note per typer per thread in this long is passed on; the rest are dropped here.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(2.5);

    /// <summary>The customer's last-seen stamp is written at most this often while they type.</summary>
    public static readonly TimeSpan SeenEvery = TimeSpan.FromSeconds(30);

    private static readonly ConcurrentDictionary<string, DateTime> Last = new(StringComparer.Ordinal);

    /// <summary>True when a note from <paramref name="who"/> should go on now (one instance, as the quota gate assumes).</summary>
    internal static bool Pass(string who, DateTime now)
    {
        if (Last.TryGetValue(who, out var at) && now - at < Every)
            return false;
        Last[who] = now;
        if (Last.Count > 2000)
            foreach (var old in Last.Where(e => now - e.Value > TimeSpan.FromMinutes(1)).Select(e => e.Key).ToList())
                Last.TryRemove(old, out _);
        return true;
    }

    /// <summary>Tells the customer's open chat that our side is typing, as <paramref name="name"/>.</summary>
    public static void TellCustomer(IJobEvents events, Guid conversationId, string? name)
        => events.Publish(SupportRules.EventKey(conversationId), new JobEvent(SupportEvents.Typing, Data: new SupportTypingDto(Name: name)));
}

/// <summary>The customer is typing in their chat: the console is told (no thread yet, nothing to tell). Always succeeds.</summary>
public sealed record SupportCustomerTypingCommand(string? VisitorKey) : IRequest<Result>;

public sealed class SupportCustomerTypingCommandHandler : IRequestHandler<SupportCustomerTypingCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;

    public SupportCustomerTypingCommandHandler(IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock, IJobEvents events)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
        _events = events;
    }

    public async Task<Result> Handle(SupportCustomerTypingCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var conversation = await SupportCaller.FindAsync(_db, _caller.UserId, request.VisitorKey, ct);
        if (conversation is null || !SupportTyping.Pass($"c:{conversation.Id}", now))
            return Result.Success();
        if (conversation.CustomerSeenAtUtc is not { } seen || now - seen >= SupportTyping.SeenEvery)
        {
            conversation.SeenCustomer(now);
            await _db.SaveChangesAsync(ct);
        }
        _events.Publish(AdminLiveFeed.Key, new JobEvent(SupportEvents.ConsoleTyping, Data: new SupportTypingDto(ConversationId: conversation.Id)));
        return Result.Success();
    }
}

/// <summary>An admin is typing an answer: the customer's open chat is told, with the admin's first name.</summary>
public sealed record SupportAdminTypingCommand(Guid Id) : IRequest<Result>;

public sealed class SupportAdminTypingCommandHandler : IRequestHandler<SupportAdminTypingCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;

    public SupportAdminTypingCommandHandler(IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock, IJobEvents events)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
        _events = events;
    }

    public async Task<Result> Handle(SupportAdminTypingCommand request, CancellationToken ct)
    {
        if (_caller.UserId is not { } adminId)
            return AdminErrors.NotAuthenticated;
        // Nobody is looking at the chat: nothing to tell, nothing to read.
        if (!_events.IsWatched(SupportRules.EventKey(request.Id)) || !SupportTyping.Pass($"a:{request.Id}:{adminId}", _clock.UtcNow))
            return Result.Success();
        var name = await _db.Users.AsNoTracking().Where(u => u.Id == adminId).Select(u => u.FullName).FirstOrDefaultAsync(ct);
        SupportTyping.TellCustomer(_events, request.Id, name?.Split(' ')[0]);
        return Result.Success();
    }
}

/// <summary>
/// The customer opened or closed their chat (its live stream began or ended): their last-seen stamp moves, and the console's
/// open thread reads again so "online" and "last seen" follow.
/// </summary>
public sealed record SupportCustomerPresenceCommand(string? VisitorKey) : IRequest<Result>;

public sealed class SupportCustomerPresenceCommandHandler : IRequestHandler<SupportCustomerPresenceCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _caller;
    private readonly IDateTimeProvider _clock;
    private readonly IJobEvents _events;

    public SupportCustomerPresenceCommandHandler(IApplicationDbContext db, ICurrentUser caller, IDateTimeProvider clock, IJobEvents events)
    {
        _db = db;
        _caller = caller;
        _clock = clock;
        _events = events;
    }

    public async Task<Result> Handle(SupportCustomerPresenceCommand request, CancellationToken ct)
    {
        var conversation = await SupportCaller.FindAsync(_db, _caller.UserId, request.VisitorKey, ct);
        if (conversation is null)
            return Result.Success();
        conversation.SeenCustomer(_clock.UtcNow);
        await _db.SaveChangesAsync(ct);
        AdminLiveFeed.Tell(_events, SupportEvents.ConsoleFeed);
        return Result.Success();
    }
}

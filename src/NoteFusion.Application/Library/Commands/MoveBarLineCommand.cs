using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Notation;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Commands;

/// <summary>
/// "Move the bar line" (<c>PUT api/library/{id}/bar-line</c>): the meter, and every note moved one and the same number of
/// beats so bar 1 starts where the owner hears it (<see cref="BarLine"/>). Free for every owner, like the key, tempo and
/// meter: no note is corrected, only where the bars fall. <paramref name="MoveBeats"/> is the move the client made
/// (<c>bar-line.js</c> / <c>barLine.ts</c> <c>apply</c>), checked here: whole sixteenths, the first note left in the
/// first bar. <paramref name="MusicXml"/> and <paramref name="PartsMusicXml"/> are the staves the client wrote from the
/// moved notes.
/// </summary>
public sealed record MoveBarLineCommand(Guid Id, string TimeSignature, double MoveBeats, string? MusicXml = null, string? PartsMusicXml = null)
    : IRequest<Result<SavedTranscriptionDto>>;

public sealed class MoveBarLineCommandValidator : AbstractValidator<MoveBarLineCommand>
{
    public MoveBarLineCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.TimeSignature)
            .NotEmpty()
            .Matches(@"^[1-9][0-9]?/(1|2|4|8|16|32)$")
            .WithMessage("Time signature must be in format N/D (e.g. 4/4, 3/4, 6/8).");
        RuleFor(x => x.MoveBeats)
            .Must(b => double.IsFinite(b) && Math.Abs(b) <= BarLine.MaxMove)
            .WithMessage("The bar line moves by a few beats at most.");
        RuleFor(x => x.MusicXml).WithinScoreSize();
        RuleFor(x => x.PartsMusicXml).WithinScoreSize();
    }
}

public sealed class MoveBarLineCommandHandler : IRequestHandler<MoveBarLineCommand, Result<SavedTranscriptionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;

    public MoveBarLineCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
    }

    public async Task<Result<SavedTranscriptionDto>> Handle(MoveBarLineCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        var item = await _db.Transcriptions.FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken);
        if (item is null)
            return LibraryErrors.NotFound;
        if (item.UserId != userId)
            return LibraryErrors.NotOwnedByUser;
        // Pay per song: a sheet that shows only part of itself, or is rough, keeps its music until it is unlocked.
        var viewer = await SongView.OwnerAsync(_db, _clock, item, cancellationToken);
        if (SongView.SheetIsCut(item, viewer))
            return LibraryErrors.SongLocked;
        if (!BarLine.IsMove(item.Notes.Select(n => n.StartBeat), request.TimeSignature, request.MoveBeats))
            return LibraryErrors.InvalidBarLine;

        item.MoveBarLine(request.TimeSignature, request.MoveBeats, request.MusicXml, request.PartsMusicXml);
        await _db.SaveChangesAsync(cancellationToken);

        return SavedTranscriptionMapper.ToDto(item, includeNotes: true, viewer);
    }
}

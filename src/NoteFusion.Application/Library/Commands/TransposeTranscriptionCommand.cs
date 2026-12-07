using System.Xml;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Commands;

/// <summary>
/// Transpose for a choir's range. Unlike a key override this moves the notes — every pitch in the
/// melody and the parts, every chord, the key, and both engraved scores — while the solfa reads exactly as
/// before, because in movable-do only Doh moves.
/// </summary>
public sealed record TransposeTranscriptionCommand(Guid Id, int Semitones) : IRequest<Result<SavedTranscriptionDto>>;

public sealed class TransposeTranscriptionCommandValidator : AbstractValidator<TransposeTranscriptionCommand>
{
    public TransposeTranscriptionCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Semitones).InclusiveBetween(-12, 12);
    }
}

public sealed class TransposeTranscriptionCommandHandler : IRequestHandler<TransposeTranscriptionCommand, Result<SavedTranscriptionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    // Who reads the sheet (SongView): null in a test that does not care, which reads it as not Pro.
    private readonly IDateTimeProvider? _clock;

    public TransposeTranscriptionCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider? clock = null)
    {
        _clock = clock;
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<SavedTranscriptionDto>> Handle(TransposeTranscriptionCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        if (request.Semitones is < -12 or > 12)
            return LibraryErrors.InvalidTransposition;

        var item = await _db.Transcriptions.FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken);
        if (item is null)
            return LibraryErrors.NotFound;
        if (item.UserId != userId)
            return LibraryErrors.NotOwnedByUser;
        // Pay per song: a sheet that shows only part of itself, or is rough, keeps its music until it is unlocked.
        var viewer = await SongView.OwnerAsync(_db, _clock, item, cancellationToken);
        if (SongView.SheetIsCut(item, viewer))
            return LibraryErrors.SongLocked;

        try
        {
            item.Transpose(request.Semitones);
        }
        catch (XmlException)
        {
            return LibraryErrors.InvalidScore;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return SavedTranscriptionMapper.ToDto(item, includeNotes: true, viewer);
    }
}

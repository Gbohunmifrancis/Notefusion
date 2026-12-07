using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Commands;

/// <summary>
/// Attaches (or removes, with null) the four parts written for a saved sheet after it was saved. The
/// parts are written on request (<c>POST api/transcriptions/harmonise</c>), so a sheet saved before the
/// user asked for them needs this to keep them.
/// </summary>
public sealed record UpdateTranscriptionPartsCommand(
    Guid Id,
    IReadOnlyDictionary<string, PartDto>? Parts,
    string? PartsMusicXml) : IRequest<Result<SavedTranscriptionDto>>;

public sealed class UpdateTranscriptionPartsCommandValidator : AbstractValidator<UpdateTranscriptionPartsCommand>
{
    public UpdateTranscriptionPartsCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Parts).WithinPartsSize();
        RuleFor(x => x.PartsMusicXml).WithinScoreSize();
    }
}

public sealed class UpdateTranscriptionPartsCommandHandler : IRequestHandler<UpdateTranscriptionPartsCommand, Result<SavedTranscriptionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    // Who reads the sheet (SongView): null in a test that does not care, which reads it as not Pro.
    private readonly IDateTimeProvider? _clock;

    public UpdateTranscriptionPartsCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider? clock = null)
    {
        _clock = clock;
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<SavedTranscriptionDto>> Handle(UpdateTranscriptionPartsCommand request, CancellationToken cancellationToken)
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

        item.SetParts(PartNotes.FromDtos(request.Parts), request.PartsMusicXml);
        await _db.SaveChangesAsync(cancellationToken);
        return SavedTranscriptionMapper.ToDto(item, includeNotes: true, viewer);
    }
}

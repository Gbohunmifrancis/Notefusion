using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Commands;

/// <summary>
/// Sets who a saved sheet's song is by, as its PDF credits them ("By …"); empty clears it. The owner's own word: the
/// clients ask for it when a song's PDF is downloaded and nothing named the artist (a recording with no tags).
/// </summary>
public sealed record SetSheetArtistCommand(Guid Id, string? Artist) : IRequest<Result<SavedTranscriptionDto>>;

public sealed class SetSheetArtistCommandValidator : AbstractValidator<SetSheetArtistCommand>
{
    public SetSheetArtistCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Artist).MaximumLength(Transcription.ArtistMaxLength);
    }
}

public sealed class SetSheetArtistCommandHandler : IRequestHandler<SetSheetArtistCommand, Result<SavedTranscriptionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    // Who reads the sheet (SongView): null in a test that does not care, which reads it as not Pro.
    private readonly IDateTimeProvider? _clock;

    public SetSheetArtistCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider? clock = null)
    {
        _clock = clock;
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<SavedTranscriptionDto>> Handle(SetSheetArtistCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        var item = await _db.Transcriptions.FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken);
        if (item is null)
            return LibraryErrors.NotFound;
        if (item.UserId != userId)
            return LibraryErrors.NotOwnedByUser;

        item.SetArtist(request.Artist);
        await _db.SaveChangesAsync(cancellationToken);

        return SavedTranscriptionMapper.ToDto(item, includeNotes: false, await SongView.OwnerAsync(_db, _clock, item, cancellationToken));
    }
}

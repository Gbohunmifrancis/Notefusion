using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Queries;

/// <summary>Gets one saved transcription with its full note list (for editing/solfa view).</summary>
public sealed record GetTranscriptionQuery(Guid Id) : IRequest<Result<SavedTranscriptionDto>>;

public sealed class GetTranscriptionQueryHandler : IRequestHandler<GetTranscriptionQuery, Result<SavedTranscriptionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    // Who reads the sheet (SongView): null in a test that does not care, which reads it as not Pro.
    private readonly IDateTimeProvider? _clock;

    public GetTranscriptionQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider? clock = null)
    {
        _clock = clock;
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<SavedTranscriptionDto>> Handle(GetTranscriptionQuery request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        var item = await _db.Transcriptions
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken);

        if (item is null)
            return LibraryErrors.NotFound;
        if (item.UserId != userId)
            return LibraryErrors.NotOwnedByUser;

        var dto = SavedTranscriptionMapper.ToDto(item, includeNotes: true, await SongView.OwnerAsync(_db, _clock, item, cancellationToken));
        // Written by Write a song: the job it was filed from was the song's reading.
        if (item.SourceJobId is { } jobId
            && await _db.TranscriptionJobs.AsNoTracking().Where(j => j.JobId == jobId && j.UserId == userId).Select(j => j.MusicSongId)
                .FirstOrDefaultAsync(cancellationToken) is { } songId)
            dto = dto with { WrittenSong = true, MusicSongId = songId };
        return dto;
    }
}

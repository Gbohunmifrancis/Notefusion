using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Library.Commands;

public sealed record DeleteTranscriptionCommand(Guid Id) : IRequest<Result>;

public sealed class DeleteTranscriptionCommandHandler : IRequestHandler<DeleteTranscriptionCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;

    public DeleteTranscriptionCommandHandler(IApplicationDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result> Handle(DeleteTranscriptionCommand request, CancellationToken cancellationToken)
    {
        if (_currentUser.UserId is not { } userId)
            return UserErrors.NotFound;

        var item = await _db.Transcriptions.FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken);
        if (item is null)
            return LibraryErrors.NotFound;
        if (item.UserId != userId)
            return LibraryErrors.NotOwnedByUser;

        _db.Transcriptions.Remove(item);
        // A song NoteFusion wrote: its recording goes with its sheet, in the same save (the file once it commits,
        // BackingCleanupInterceptor); the song's row stays for the counts. A Save replacing the filed copy keeps the job,
        // and so the recording, on the new copy: only this delete lets it go.
        if (item.SourceJobId is { } jobId
            && await _db.TranscriptionJobs.Where(j => j.JobId == jobId && j.UserId == userId).Select(j => j.MusicSongId)
                .FirstOrDefaultAsync(cancellationToken) is { } songId
            && await _db.MusicSongs.FirstOrDefaultAsync(s => s.Id == songId && s.UserId == userId, cancellationToken) is { AudioKey: not null } song)
            song.ForgetAudio();
        await _db.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}

using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Transcriptions;

/// <summary>
/// What a free account is handed of a finished transcription. Downloads are Pro — PDF, MusicXML and MIDI —
/// and the clients enforce that on their export buttons, but the MIDI bytes are the one export the client
/// cannot rebuild from the note list, so the API withholds them too rather than trusting a button. The
/// four-part harmony is Pro as well: a free account sees that parts exist, not the parts. So are playback and
/// Learn my part, which the clients lock on a sheet whose job says <see cref="TranscriptionJobDto.ProFeatures"/> false.
/// A free account's trial transcriptions and bought ones are handed over whole (<see cref="TranscriptionJob.Unlocked"/>).
/// </summary>
public static class ProGate
{
    /// <summary>Whether <paramref name="job"/>'s sheet has Pro's features for its owner now.</summary>
    public static bool Full(TranscriptionJob job, bool isPro) => isPro || job.Unlocked;

    /// <summary>
    /// The job's answer as its owner may see it, and saying what that is (<see cref="SongView"/>, the one gate): a job
    /// made before pay per song whole or <see cref="ForFree"/>, as always; one made since cut to what is paid for.
    /// </summary>
    public static TranscriptionJobDto For(TranscriptionJobDto dto, TranscriptionJob job, bool isPro)
    {
        var access = SongView.ForOwner(SongView.Of(job, isPro, dto.Result), job);
        var result = dto.Result is null ? null : SongView.Result(dto.Result, job, isPro);
        return dto with { Result = result, ProFeatures = SongView.OldClientsPlay(access), Access = access };
    }

    public static TranscriptionResultDto ForFree(TranscriptionResultDto result)
        => result with { MidiBase64 = string.Empty, Parts = null, PartsMusicXml = string.Empty };
}

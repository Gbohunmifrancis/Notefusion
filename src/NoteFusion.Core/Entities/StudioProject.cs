using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One song in the admin console's publishing studio (docs/ARRANGEME.md): an arrangement made for sale on
/// ArrangeMe. It holds the catalogue entry's words as the admin pasted them (title, artist, the writer
/// credit and the copyright notice, which ArrangeMe wants exactly as its Song Search gives them), the song's
/// source, the engine's reading of it once read (a studio-lane job: <c>priority=studio</c>, never a user's
/// <see cref="TranscriptionJob"/>, allowance or library), and the latest arrangement: its PDF, MusicXML and
/// the checks against ArrangeMe's rules. Nothing about it reaches a user.
/// </summary>
public sealed class StudioProject : BaseEntity
{
    public const int TitleMaxLength = 200;
    public const int ArtistMaxLength = 200;
    public const int WritersMaxLength = 1000;
    public const int CopyrightMaxLength = 2000;
    public const int ArrangerMaxLength = 120;
    public const int LyricsMaxLength = 20_000;
    public const int SourceUrlMaxLength = 500;
    public const int FileNameMaxLength = 255;
    public const int DetailMaxLength = 500;
    public const string DefaultArranger = "NoteFusion Editions";

    public static readonly string[] Formats = ["satb", "easy_piano"];

    private StudioProject() { } // EF Core

    public static StudioProject Create(Guid createdBy, DateTime now) => new()
    {
        CreatedByUserId = createdBy,
        CreatedAtUtc = now,
        UpdatedAtUtc = now,
        Arranger = DefaultArranger,
        Format = "satb",
        Status = StudioStatus.Draft,
    };

    public Guid CreatedByUserId { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Artist { get; private set; } = string.Empty;

    /// <summary>The credit line exactly as it is to print ("Words and Music by …").</summary>
    public string Writers { get; private set; } = string.Empty;

    /// <summary>The catalogue's copyright notice, word for word, for the bottom of the first page.</summary>
    public string CopyrightNotice { get; private set; } = string.Empty;

    public string Arranger { get; private set; } = DefaultArranger;

    /// <summary>"satb" or "easy_piano".</summary>
    public string Format { get; private set; } = "satb";

    /// <summary>The words as typed: spaces between words, hyphens between syllables, <c>_</c> for a held note.</summary>
    public string Lyrics { get; private set; } = string.Empty;

    public string? SourceUrl { get; private set; }
    public string? SourceFileName { get; private set; }

    public StudioStatus Status { get; private set; }
    public string? StatusDetail { get; private set; }
    public string? WorkerJobId { get; private set; }

    /// <summary>The engine's reading (tune, chords, key, bars) as the worker's studio route gives it.</summary>
    public string? ReadingJson { get; private set; }
    public DateTime? ReadAtUtc { get; private set; }

    public byte[]? PdfBytes { get; private set; }
    public string? MusicXml { get; private set; }
    public string? ChecksJson { get; private set; }
    public string? SummaryJson { get; private set; }
    public string? ArrangedFormat { get; private set; }
    public DateTime? ArrangedAtUtc { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    public void Describe(string title, string artist, string writers, string copyright, string arranger, string format,
        string lyrics, DateTime now)
    {
        Title = title.Trim();
        Artist = artist.Trim();
        Writers = writers.Trim();
        CopyrightNotice = copyright.Trim();
        Arranger = string.IsNullOrWhiteSpace(arranger) ? DefaultArranger : arranger.Trim();
        Format = Formats.Contains(format) ? format : "satb";
        Lyrics = lyrics;
        UpdatedAtUtc = now;
    }

    /// <summary>The song went to the engine: a link or an upload, read again from scratch.</summary>
    public void StartReading(string jobId, string? url, string? fileName, DateTime now)
    {
        WorkerJobId = jobId;
        SourceUrl = url;
        SourceFileName = fileName;
        Status = StudioStatus.Reading;
        StatusDetail = null;
        ReadingJson = null;
        ReadAtUtc = null;
        UpdatedAtUtc = now;
    }

    public void ReadingProgress(string? detail, DateTime now)
    {
        StatusDetail = detail;
        UpdatedAtUtc = now;
    }

    public void Read(string readingJson, DateTime now)
    {
        ReadingJson = readingJson;
        ReadAtUtc = now;
        Status = StudioStatus.Read;
        StatusDetail = null;
        UpdatedAtUtc = now;
    }

    public void ReadingFailed(string detail, DateTime now)
    {
        Status = StudioStatus.Failed;
        StatusDetail = detail.Length > DetailMaxLength ? detail[..DetailMaxLength] : detail;
        UpdatedAtUtc = now;
    }

    public void Arranged(byte[] pdf, string musicXml, string checksJson, string summaryJson, DateTime now)
    {
        PdfBytes = pdf;
        MusicXml = musicXml;
        ChecksJson = checksJson;
        SummaryJson = summaryJson;
        ArrangedFormat = Format;
        ArrangedAtUtc = now;
        UpdatedAtUtc = now;
    }
}

public enum StudioStatus
{
    /// <summary>Details only; the song has not been sent to the engine.</summary>
    Draft = 0,

    /// <summary>On the engine's studio lane, waiting for a quiet queue or being read.</summary>
    Reading = 1,

    /// <summary>Read: ready to arrange (and re-arrange) without reading the song again.</summary>
    Read = 2,

    /// <summary>The engine could not read it (<see cref="StudioProject.StatusDetail"/> says why).</summary>
    Failed = 3,
}

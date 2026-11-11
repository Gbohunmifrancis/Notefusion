using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant.Tools;

/// <summary>Notes' reference reading: Wikipedia for facts, Wikimedia Commons for pictures whose licence allows showing them.</summary>
public interface IReference
{
    /// <summary>At most 5 hits.</summary>
    Task<Result<IReadOnlyList<WikiHit>>> SearchAsync(string query, CancellationToken ct);

    /// <summary>The plain-text extract, at most 6,000 characters.</summary>
    Task<Result<WikiPage>> PageAsync(string title, CancellationToken ct);

    /// <summary>At most 3 pictures, each public domain, CC0, CC BY or CC BY-SA.</summary>
    Task<Result<IReadOnlyList<Picture>>> PicturesAsync(string subject, CancellationToken ct);
}

public sealed record WikiHit(string Title, string Url, string Snippet);

public sealed record WikiPage(string Title, string Url, string Extract);

/// <summary><c>Id</c> is the Commons file title here; the turn runner maps it to a short opaque id before Claude sees it.</summary>
public sealed record Picture(string Id, string FilePage, string ThumbUrl, string Author, string Licence, string Credit);

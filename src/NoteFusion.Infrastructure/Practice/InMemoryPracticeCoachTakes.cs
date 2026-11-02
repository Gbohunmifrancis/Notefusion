using System.Collections.Concurrent;
using System.Security.Cryptography;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice.Coach;

namespace NoteFusion.Infrastructure.Practice;

/// <summary>
/// <see cref="IPracticeCoachTakes"/> in process memory: each marked take for <see cref="KeepFor"/>, under a random id,
/// at most <see cref="MostKept"/> at once (the oldest go first). A take lost to a restart only means no tip is shown.
/// </summary>
internal sealed class InMemoryPracticeCoachTakes : IPracticeCoachTakes
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(30);
    public const int MostKept = 5000;

    private readonly ConcurrentDictionary<string, (CoachTake Take, DateTime At)> _takes = new();
    private readonly IDateTimeProvider _clock;

    public InMemoryPracticeCoachTakes(IDateTimeProvider clock) => _clock = clock;

    public string Keep(CoachTake take)
    {
        var now = _clock.UtcNow;
        foreach (var (key, kept) in _takes)
            if (now - kept.At > KeepFor)
                _takes.TryRemove(key, out _);
        while (_takes.Count >= MostKept && _takes.MinBy(t => t.Value.At) is { Key: { } oldest })
            _takes.TryRemove(oldest, out _);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        _takes[id] = (take, now);
        return id;
    }

    public CoachTake? Find(string id)
        => _takes.TryGetValue(id, out var kept) && _clock.UtcNow - kept.At <= KeepFor ? kept.Take : null;

    public void Forget(string id) => _takes.TryRemove(id, out _);
}

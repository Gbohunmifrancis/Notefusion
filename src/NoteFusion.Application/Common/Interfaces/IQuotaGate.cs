namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Serialises the check → submit → record sequence of a metered request, one subject at a time. Every
/// allowance is counted from job rows, and a row is written only after the worker accepts the job, so
/// without this, parallel requests from one account could all count, all submit and all be recorded —
/// every one passing a gate that should have let one through.
/// </summary>
/// <remarks>
/// Hold the lease across the count, the worker submit and the <c>SaveChangesAsync</c> that records the
/// job; nothing outside that window is protected. Keys name the subject being metered:
/// <c>user:{id}</c> for a signed-in account (plus <c>device:{fingerprint}</c> and <c>mailbox:{inbox}</c> on a
/// free submit, whose allowance those share), <c>device:{fingerprint}</c> and <c>ip:{address}</c> for an
/// anonymous preview. Take several keys with <see cref="QuotaGateExtensions.AcquireAllAsync"/>, which
/// orders them, so two requests can never each hold a key the other is waiting on.
/// </remarks>
public interface IQuotaGate
{
    /// <summary>Waits until no other request holds <paramref name="key"/>; disposing the lease releases it.</summary>
    Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken ct = default);
}

public static class QuotaGateExtensions
{
    /// <summary>The key for a signed-in account's allowances.</summary>
    public static string UserKey(Guid userId) => $"user:{userId}";

    /// <summary>
    /// The key for a handset's free allowances, which every account on it shares: a free submit holds it
    /// beside the account's, so two accounts on one phone are counted one after the other. Null without a
    /// device, which <see cref="AcquireAllAsync"/> skips.
    /// </summary>
    public static string? DeviceKey(string? fingerprint) => fingerprint is null ? null : $"device:{fingerprint}";

    /// <summary>
    /// The key for an inbox's free allowances, which every account on it shares (<c>TrialUsage.MailboxAccountsAsync</c>):
    /// a free submit holds it beside the account's, so two aliases of one inbox are counted one after the
    /// other. Null without an inbox, which <see cref="AcquireAllAsync"/> skips.
    /// </summary>
    public static string? MailboxKey(string? canonicalEmail) => canonicalEmail is null ? null : $"mailbox:{canonicalEmail}";

    /// <summary>
    /// The key a library save for one account holds: a Save and the auto-save sweep both take it, so the
    /// "replace whatever this job already has" step cannot interleave and leave two sheets for one job.
    /// </summary>
    public static string SaveKey(Guid userId) => $"save:{userId}";

    /// <summary>
    /// The key the completion step holds for one job (<c>NotifyTranscriptionReadyCommand</c>): the worker's webhook,
    /// its retry of one still being worked on and the sweep take a job one after the other, so the second finds it
    /// settled and filed, and its owner is told once.
    /// </summary>
    public static string CompletionKey(Guid jobRowId) => $"job:{jobRowId}";

    /// <summary>
    /// The key every guess at one account's secret holds (a password, an email code): its attempt counters are
    /// read, checked and written back, so parallel guesses would each see the count before the others and a
    /// burst would cost one attempt instead of one each.
    /// </summary>
    public static string SignInKey(string email) => $"signin:{email}";

    /// <summary>
    /// Takes every non-null key in ordinal order, so overlapping sets cannot deadlock, and hands back one
    /// lease that releases them all.
    /// </summary>
    public static async Task<IAsyncDisposable> AcquireAllAsync(
        this IQuotaGate gate, IEnumerable<string?> keys, CancellationToken ct = default)
    {
        var ordered = keys.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var held = new Leases();
        try
        {
            foreach (var key in ordered)
                held.Add(await gate.AcquireAsync(key, ct));
        }
        catch
        {
            await held.DisposeAsync();
            throw;
        }
        return held;
    }

    private sealed class Leases : IAsyncDisposable
    {
        private readonly List<IAsyncDisposable> _held = [];

        public void Add(IAsyncDisposable lease) => _held.Add(lease);

        public async ValueTask DisposeAsync()
        {
            for (var i = _held.Count - 1; i >= 0; i--)
                await _held[i].DisposeAsync();
            _held.Clear();
        }
    }
}

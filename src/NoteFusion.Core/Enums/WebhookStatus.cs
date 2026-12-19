namespace NoteFusion.Core.Enums;

/// <summary>Processing state of a persisted provider webhook (the inbox row that guarantees exactly-once).</summary>
public enum WebhookStatus
{
    /// <summary>Stored and signature-verified; awaiting the background worker.</summary>
    Received = 1,

    /// <summary>Business effect applied exactly once.</summary>
    Processed = 2,

    /// <summary>Processing failed after retries; parked for inspection and reconciliation.</summary>
    Failed = 3,

    /// <summary>
    /// A parked event an admin put away from the console: read, found to need nothing (a notice that was never ours to
    /// apply), and no longer counted as a problem. Kept with its payload, like every row of the inbox.
    /// </summary>
    Dismissed = 4
}

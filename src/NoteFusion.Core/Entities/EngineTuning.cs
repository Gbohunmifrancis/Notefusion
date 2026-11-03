namespace NoteFusion.Core.Entities;

/// <summary>
/// One of the transcription engine's settings as the API has tuned it from what users correct (<c>EngineTuner</c>): its
/// value now, the one before, how many results it was read from and why it stands where it does. Sent with every job
/// (the worker's <c>app/pipeline/tuning.py</c> clamps it again).
/// </summary>
public class EngineTuning
{
    public const int NameMaxLength = 40;
    public const int ReasonMaxLength = 400;

    private EngineTuning()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public double Value { get; private set; }
    public double Previous { get; private set; }
    public int Samples { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; private set; }

    public static EngineTuning Start(string name, double value, DateTime utcNow)
        => new() { Name = name, Value = value, Previous = value, UpdatedAtUtc = utcNow };

    public void Record(double value, int samples, string reason, DateTime utcNow)
    {
        Previous = Value;
        Value = value;
        Samples = samples;
        Reason = reason.Length > ReasonMaxLength ? reason[..ReasonMaxLength] : reason;
        UpdatedAtUtc = utcNow;
    }
}

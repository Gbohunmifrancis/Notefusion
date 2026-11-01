using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Tests.Support;

/// <summary>
/// An <see cref="IDeviceFingerprint"/> that answers whatever a test sets, and null by default — what an install
/// that predates the <c>X-Device-Id</c> header sends. A free submit with none is refused
/// (<c>TRANS_DEVICE_REQUIRED</c>) unless a bought transcription pays, so a test of the free allowance names a
/// handset: <see cref="OwnPhone"/> when it does not care which.
/// </summary>
/// <remarks>
/// The value is opaque everywhere downstream — the real implementation hands over a SHA-256 hex string, but
/// nothing compares it to anything but itself, so a test may use a readable name like <c>"phone-a"</c>.
/// </remarks>
public sealed class StubDeviceFingerprint : IDeviceFingerprint
{
    public StubDeviceFingerprint(string? current = null) => Current = current;

    public string? Current { get; set; }

    /// <summary>The handset an account submits from when a test names none: each account its own phone.</summary>
    public static string OwnPhone(Guid userId) => $"phone-of-{userId:N}";
}

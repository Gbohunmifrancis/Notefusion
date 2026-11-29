namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Who a background job acts as, for the commands that read the caller off the request: the WhatsApp worker sends the
/// same submit commands a client does, with no request in flight, so it says here whose they are. <c>CurrentUser</c> and
/// <c>RequestDeviceFingerprint</c> read it only when there is no request; with one, the request alone decides, so nothing
/// a client sends can reach it. Scoped: one job, one scope, one identity.
/// </summary>
public interface IActingIdentity
{
    /// <summary>The account acted for; null for no account (an anonymous preview).</summary>
    Guid? UserId { get; set; }

    /// <summary>The raw device id acted from (hashed like the X-Device-Id header is), e.g. "whatsapp:" + the contact's id.</summary>
    string? DeviceId { get; set; }
}

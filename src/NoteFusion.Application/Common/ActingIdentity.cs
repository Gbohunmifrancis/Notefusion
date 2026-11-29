using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Application.Common;

/// <summary>The scoped <see cref="IActingIdentity"/>: nobody until a background job says otherwise.</summary>
public sealed class ActingIdentity : IActingIdentity
{
    public Guid? UserId { get; set; }
    public string? DeviceId { get; set; }
}

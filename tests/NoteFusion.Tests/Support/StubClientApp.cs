using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Tests.Support;

public sealed class StubClientApp : IClientApp
{
    public StubClientApp(string? current = "web", string? platform = null) => (Current, Platform) = (current, platform);

    public string? Current { get; set; }

    public string? Platform { get; set; }

    public string? DeviceDetail { get; set; }
}

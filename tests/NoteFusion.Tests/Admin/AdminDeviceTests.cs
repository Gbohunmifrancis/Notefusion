using NoteFusion.Application.Admin.Security;

namespace NoteFusion.Tests.Admin;

public sealed class AdminDeviceTests
{
    private const string WindowsChrome = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string PixelChrome = "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36";
    private const string IPhoneSafari = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_4 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.4 Mobile/15E148 Safari/604.1";
    private const string Samsung = "Mozilla/5.0 (Linux; Android 14; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/25.0 Chrome/121.0.0.0 Mobile Safari/537.36";
    private const string Firefox = "Mozilla/5.0 (Macintosh; Intel Mac OS X 10.15; rv:133.0) Gecko/20100101 Firefox/133.0";

    [Theory]
    [InlineData(WindowsChrome, "browser=Google Chrome; browserVersion=131.0.6778.86; platform=Windows; platformVersion=15.0.0", "Chrome 131.0.6778.86 on Windows 11")]
    [InlineData(WindowsChrome, null, "Chrome 131 on Windows 10 or 11")]
    [InlineData(WindowsChrome, "browserVersion=131.0.6778.86; platform=Windows; platformVersion=0.10.0", "Chrome 131.0.6778.86 on Windows 10")]
    [InlineData(PixelChrome, "model=Pixel 8; platformVersion=14.0.0; browserVersion=131.0.6778.81; platform=Android", "Chrome 131.0.6778.81 on Android 14 (Pixel 8)")]
    [InlineData(PixelChrome, null, "Chrome 131 on Android")]
    [InlineData(IPhoneSafari, null, "Safari 17 on iOS 17.4 (iPhone)")]
    [InlineData(Samsung, null, "Samsung Internet 25 on Android 14 (SM-S918B)")]
    [InlineData(Firefox, null, "Firefox 133 on macOS")]
    [InlineData("okhttp/4.12.0", "app=1.9.2 (412); os=Android; osVersion=14; maker=Google; model=Pixel 8", "NoteFusion app 1.9.2 (412) on Android 14 (Google Pixel 8)")]
    [InlineData("okhttp/4.12.0", null, "Android app")]
    [InlineData("NoteFusion/412 CFNetwork/1494.0.7 Darwin/23.4.0", "app=1.9.2 (412); os=iOS; osVersion=17.4; model=iPhone 15 Pro", "NoteFusion app 1.9.2 (412) on iOS 17.4 (iPhone 15 Pro)")]
    [InlineData("NoteFusion/412 CFNetwork/1494.0.7 Darwin/23.4.0", null, "iOS app")]
    [InlineData("curl/8.4.0", null, "curl/8.4.0")]
    [InlineData("python-requests/2.31.0 extra", null, "python-requests/2.31.0")]
    [InlineData("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", null, "Googlebot/2.1")]
    [InlineData(null, null, null)]
    [InlineData("", null, null)]
    public void Describe_names_the_device_as_exactly_as_it_can(string? ua, string? hints, string? expected)
        => Assert.Equal(expected, AdminDevice.Describe(ua, hints));

    [Fact]
    public void Describe_strips_control_bidi_and_zero_width_characters_and_clips()
    {
        Assert.Equal("curl/8.4.0gnp.exe", AdminDevice.Describe("curl/8.4.0\u202Egnp.exe", null));
        Assert.Equal("Chrome 131 on Android (Pixel 8)", AdminDevice.Describe(PixelChrome, "model=Pixel\r\n8\u200B"));

        var clipped = AdminDevice.Describe("curl/" + new string('a', 395), null)!;
        Assert.True(clipped.Length <= AdminDevice.MaxLength);
        Assert.EndsWith("…", clipped);
    }

    [Fact]
    public void Unknown_hint_keys_are_ignored()
        => Assert.Equal(AdminDevice.Describe(PixelChrome, "model=Pixel 8"), AdminDevice.Describe(PixelChrome, "evil=1; model=Pixel 8"));
}

using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using NoteFusion.Api.Common;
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
    [InlineData(PixelChrome, "model=Pixel 8; platformVersion=14.0.0; browserVersion=131.0.6778.81", "Chrome 131.0.6778.81 on Android 14 (Pixel 8)")]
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
        Assert.Equal("curl/8.4.0", AdminDevice.Describe("curl/8.4.0\u202Egnp.exe", null));
        Assert.Equal("Chrome 131 on Android (Pixel 8)", AdminDevice.Describe(PixelChrome, "model=Pixel\r\n8\u200B"));

        var wide = new string('a', 40);
        var clipped = AdminDevice.Describe("okhttp/4.12.0", $"app={wide}; os={wide}; osVersion={wide}; maker={wide}; model=b{wide}")!;
        Assert.True(clipped.Length <= AdminDevice.MaxLength);
        Assert.EndsWith("…", clipped);
    }

    [Fact]
    public void Unknown_hint_keys_are_ignored()
        => Assert.Equal(AdminDevice.Describe(PixelChrome, "model=Pixel 8"), AdminDevice.Describe(PixelChrome, "evil=1; model=Pixel 8"));

    [Theory]
    [InlineData("Mozilla/5.0 ", "bot.")]
    [InlineData("Mozilla/5.0 (", "(;")]
    [InlineData("Mozilla/5.0 (Linux; Android ", "1.")]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 1", "_1")]
    [InlineData("", "bot/")]
    public void A_long_hostile_user_agent_is_described_at_once(string start, string repeat)
    {
        var ua = start + string.Concat(Enumerable.Repeat(repeat, 16_000 / repeat.Length));
        var header = string.Concat(Enumerable.Repeat("model=a;", 4000));
        AdminDevice.Describe(ua, header);   // warm up

        var clock = Stopwatch.StartNew();
        var line = AdminDevice.Describe(ua, header);
        clock.Stop();

        Assert.True(clock.ElapsedMilliseconds < 200, $"{clock.ElapsedMilliseconds} ms");
        Assert.True(line is null || line.Length <= AdminDevice.MaxLength);
    }

    [Fact]
    public void A_bot_is_still_named_by_its_product_token()
    {
        Assert.Equal("bingbot/2.0", AdminDevice.Describe("Mozilla/5.0 (compatible; bingbot/2.0; +http://www.bing.com/bingbot.htm)", null));
        Assert.Equal("Web", AdminDevice.Describe("Mozilla/5.0 (compatible; a robot; +http://example.com)", null));
    }

    [Theory]
    [InlineData("platform=http://evil.example/now")]
    [InlineData("platform=Call +1 555 0100 now!!!")]
    [InlineData("model=<b>Pixel</b>: http://evil.example/now")]
    public void A_hint_keeps_no_address_markup_or_sentence_marks(string hint)
    {
        var line = AdminDevice.Describe(PixelChrome, hint)!;
        Assert.DoesNotContain("/", line);
        Assert.DoesNotContain(":", line);
        Assert.DoesNotContain("!", line);
        Assert.DoesNotContain("<", line);
    }

    [Fact]
    public void Each_hint_is_narrowed_to_thirty_two_plain_characters()
    {
        Assert.Equal("httpevil.examplenow", AdminDevice.Narrow("http://evil.example/now"));
        Assert.Equal("Call +1 555 0100 now", AdminDevice.Narrow("Call +1 555 0100 now!"));
        Assert.Equal(32, AdminDevice.Narrow(new string('a', 60))!.Length);
        Assert.Null(AdminDevice.Narrow("://!?"));
        Assert.Equal("Chrome 131 on Android 14 (Pixel 8 Pro)", AdminDevice.Describe(PixelChrome, "model=Pixel 8 Pro; platformVersion=14.0.0"));
    }

    [Fact]
    public void A_product_token_that_is_an_address_keeps_only_its_name()
        => Assert.Equal("http", AdminDevice.Describe("http://evil.example/now", null));

    [Fact]
    public void Clipping_never_splits_a_surrogate_pair()
    {
        var value = new string('a', 8) + "\U0001F3B5" + "tail";   // the note's two halves sit at 8 and 9
        var clipped = AdminDevice.Clean(value, 10)!;
        Assert.Equal(new string('a', 8) + "…", clipped);
        Assert.DoesNotContain(clipped, char.IsSurrogate);
    }

    [Fact]
    public void An_alert_tells_the_device_as_its_own_word()
    {
        Assert.Equal("on a device that says it is curl/8.4.0", AdminDevice.Said("curl/8.4.0"));
        Assert.Equal("on \u201Ccurl/8.4.0\u201D", AdminDevice.Quoted("curl/8.4.0"));
        Assert.Null(AdminDevice.Quoted("Unknown device"));
        Assert.Null(AdminDevice.Said("Unknown device"));
        Assert.Null(AdminDevice.Said(" "));
    }

    [Fact]
    public void The_request_s_device_reads_the_client_device_header()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers.UserAgent = PixelChrome;
        context.Request.Headers[AdminDevice.Header] = "model=Pixel 8; platformVersion=14.0.0";
        var app = new RequestClientApp(new HttpContextAccessor { HttpContext = context });

        Assert.Equal("Chrome 131 on Android 14 (Pixel 8)", app.DeviceDetail);
        context.Request.Headers.Remove(AdminDevice.Header);
        Assert.Equal("Chrome 131 on Android", app.DeviceDetail);
    }
}

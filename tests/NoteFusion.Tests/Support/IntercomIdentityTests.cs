using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure;

namespace NoteFusion.Tests.Support;

/// <summary>
/// The website's and the Android app's Intercom Messenger are told who a signed-in person is by a token signed with that
/// platform's secret, so the chat cannot be opened as someone else; without the platform's secret there is no token.
/// </summary>
public sealed class IntercomIdentityTests
{
    private static readonly DateTime Now = new(2026, 11, 27, 9, 0, 0, DateTimeKind.Utc);
    private const string Secret = "test-messenger-secret";
    private const string AndroidSecret = "test-android-secret";

    private static (TestHarness H, User Ada) Setup()
    {
        var h = new TestHarness(Now);
        var ada = User.Create("Ada Obi", "ada@example.com", h.Hasher.Hash("pw"), Now.AddDays(-10));
        h.Db.Users.Add(ada);
        h.Db.SaveChanges();
        return (h, ada);
    }

    private static GetIntercomIdentityQueryHandler Handler(TestHarness h, Guid? user, string secret, string android = "")
        => new(new StubCurrentUser(user), h.Db, h.Clock,
            Options.Create(new IntercomOptions { MessengerSecret = secret, AndroidSecret = android }));

    [Fact]
    public async Task A_signed_in_person_gets_a_token_Intercom_can_check_with_the_secret()
    {
        var (h, ada) = Setup();
        using var _ = h;

        var result = await Handler(h, ada.Id, Secret).Handle(new GetIntercomIdentityQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var parts = result.Value.Jwt!.Split('.');
        Assert.Equal(3, parts.Length);
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(Secret));
        var expected = Convert.ToBase64String(hmac.ComputeHash(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}")))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(expected, parts[2]);

        using var payload = JsonDocument.Parse(Decode(parts[1]));
        Assert.Equal(ada.Id.ToString(), payload.RootElement.GetProperty("user_id").GetString());
        Assert.Equal("ada@example.com", payload.RootElement.GetProperty("email").GetString());
        Assert.Equal(new DateTimeOffset(Now.AddHours(1)).ToUnixTimeSeconds(), payload.RootElement.GetProperty("exp").GetInt64());
        using var header = JsonDocument.Parse(Decode(parts[0]));
        Assert.Equal("HS256", header.RootElement.GetProperty("alg").GetString());
    }

    [Fact]
    public async Task Without_the_secret_there_is_no_token()
    {
        var (h, ada) = Setup();
        using var _ = h;

        var result = await Handler(h, ada.Id, "").Handle(new GetIntercomIdentityQuery(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Jwt);
    }

    [Fact]
    public async Task Nobody_signed_in_is_refused()
    {
        var (h, _) = Setup();
        using var _h = h;

        var result = await Handler(h, null, Secret).Handle(new GetIntercomIdentityQuery(), CancellationToken.None);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public async Task The_android_app_gets_a_token_signed_with_its_own_secret()
    {
        var (h, ada) = Setup();
        using var _ = h;

        var result = await Handler(h, ada.Id, Secret, AndroidSecret)
            .Handle(new GetIntercomIdentityQuery("android"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        var parts = result.Value.Jwt!.Split('.');
        Assert.Equal(Sign(AndroidSecret, parts), parts[2]);
        Assert.NotEqual(Sign(Secret, parts), parts[2]);
        using var payload = JsonDocument.Parse(Decode(parts[1]));
        Assert.Equal(ada.Id.ToString(), payload.RootElement.GetProperty("user_id").GetString());
        Assert.Equal("ada@example.com", payload.RootElement.GetProperty("email").GetString());
        Assert.Equal(new DateTimeOffset(Now.AddHours(1)).ToUnixTimeSeconds(), payload.RootElement.GetProperty("exp").GetInt64());
        Assert.Equal(Now.AddHours(1), result.Value.ExpiresAtUtc);
    }

    [Fact]
    public async Task Without_the_android_secret_the_app_gets_no_token_even_when_the_website_has_one()
    {
        var (h, ada) = Setup();
        using var _ = h;

        var result = await Handler(h, ada.Id, Secret, android: "")
            .Handle(new GetIntercomIdentityQuery("android"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Jwt);
        Assert.Null(result.Value.ExpiresAtUtc);
    }

    [Fact]
    public async Task The_website_never_gets_a_token_signed_with_the_android_secret()
    {
        var (h, ada) = Setup();
        using var _ = h;

        var result = await Handler(h, ada.Id, "", AndroidSecret).Handle(new GetIntercomIdentityQuery(), CancellationToken.None);

        Assert.Null(result.Value.Jwt);
    }

    [Fact]
    public void The_android_secret_is_read_from_the_INTERCOM_SECRET_KEY_variable()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["INTERCOM_SECRET_KEY"] = AndroidSecret,
            ["Intercom:MessengerSecret"] = Secret,
        }).Build();

        var options = new ServiceCollection().AddIntercomIdentity(config).BuildServiceProvider()
            .GetRequiredService<IOptions<IntercomOptions>>().Value;

        Assert.Equal(AndroidSecret, options.AndroidSecret);
        Assert.Equal(Secret, options.MessengerSecret);
    }

    [Fact]
    public void An_unset_INTERCOM_SECRET_KEY_leaves_the_android_secret_empty()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();

        var options = new ServiceCollection().AddIntercomIdentity(config).BuildServiceProvider()
            .GetRequiredService<IOptions<IntercomOptions>>().Value;

        Assert.Equal("", options.AndroidSecret);
    }

    private static string Sign(string secret, string[] parts)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}")))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static string Decode(string part)
    {
        var s = part.Replace('-', '+').Replace('_', '/');
        return Encoding.UTF8.GetString(Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=')));
    }
}

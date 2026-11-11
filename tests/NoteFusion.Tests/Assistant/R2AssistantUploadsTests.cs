using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Infrastructure.Assistant;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Tests.Media;

namespace NoteFusion.Tests.Assistant;

/// <summary>
/// The photos and PDFs sent to Notes, in R2 beside the backings, through the real S3 client and the file store's resilience
/// pipeline, against the scripted bucket the backing tests use: where each is kept, that only pages are taken, that they read
/// back, that a page the store would not delete is handed back, and that a closed account's folder goes and nothing else.
/// </summary>
public class R2AssistantUploadsTests
{
    private static readonly byte[] Page = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4];

    [Fact]
    public async Task A_page_is_kept_privately_under_its_owners_folder_named_for_its_type_and_reads_back()
    {
        var bucket = new R2BackingStorageTests.FakeBucket();
        using var rig = new Rig(bucket);
        var owner = Guid.NewGuid();

        foreach (var (type, extension) in new[] { ("image/jpeg", "jpg"), ("image/png", "png"), ("image/webp", "webp"), ("application/pdf", "pdf") })
        {
            var saved = await rig.Uploads.SaveAsync(owner, Page, type, default);

            Assert.True(saved.IsSuccess);
            Assert.Matches($"^assistant/{owner:N}/[0-9a-f]{{32}}\\.{extension}$", saved.Value);
            Assert.Equal(type, bucket.ContentTypes[saved.Value]);
            Assert.True(bucket.CacheControls[saved.Value] is { Private: true, NoStore: true });
            Assert.Equal(Page, (await rig.Uploads.ReadAsync(saved.Value, default)).Value);
        }
        Assert.Equal(4, bucket.Objects.Count);
    }

    [Fact]
    public async Task Only_a_page_is_taken_a_missing_one_is_not_found_and_a_refusing_store_is_unavailable()
    {
        var bucket = new R2BackingStorageTests.FakeBucket();
        using var rig = new Rig(bucket);

        var gif = await rig.Uploads.SaveAsync(Guid.NewGuid(), Page, "image/gif", default);
        var missing = await rig.Uploads.ReadAsync($"assistant/{Guid.NewGuid():N}/gone.jpg", default);
        bucket.RefuseWrites = true;
        var refused = await rig.Uploads.SaveAsync(Guid.NewGuid(), Page, "image/jpeg", default);

        Assert.Equal(AssistantErrors.PageType, gif.Error);
        Assert.Empty(bucket.Objects);
        Assert.Equal(AssistantErrors.NotFound, missing.Error);
        Assert.Equal(ProviderErrors.Unavailable, refused.Error);
    }

    [Fact]
    public async Task Deleting_takes_the_named_pages_and_closing_an_account_takes_its_Notes_folder_only()
    {
        var bucket = new R2BackingStorageTests.FakeBucket();
        using var rig = new Rig(bucket);
        var (ada, bola) = (Guid.NewGuid(), Guid.NewGuid());
        var first = (await rig.Uploads.SaveAsync(ada, Page, "image/jpeg", default)).Value;
        var second = (await rig.Uploads.SaveAsync(ada, Page, "application/pdf", default)).Value;
        var bolas = (await rig.Uploads.SaveAsync(bola, Page, "image/png", default)).Value;
        // Ada's backings live in the same bucket under their own folder; closing Notes' folder leaves them to their store.
        var backing = $"backing/{ada:N}/{Guid.NewGuid():N}.mp3";
        bucket.Objects[backing] = Page;

        Assert.Empty(await rig.Uploads.DeleteAsync([first], default));
        Assert.Equal(new[] { second, bolas, backing }.Order(), bucket.Objects.Keys.Order());

        // A store refusing the delete hands the key back, and the page is still there.
        bucket.RefuseWrites = true;
        Assert.Equal([second], await rig.Uploads.DeleteAsync([second], default));
        Assert.Contains(second, bucket.Objects.Keys);
        bucket.RefuseWrites = false;

        await rig.Uploads.DeleteAllForUserAsync(ada, default);

        Assert.Equal(new[] { bolas, backing }.Order(), bucket.Objects.Keys.Order());
    }

    private sealed class Rig : IDisposable
    {
        private readonly ServiceProvider _services;

        public Rig(HttpMessageHandler socket)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddHttpClient(R2AssistantUploads.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => socket)
                .AddOutboundResilience(OutboundResilience.FileStore);
            _services = services.BuildServiceProvider();
            var settings = new R2Settings
            {
                UseR2 = true,
                AccountId = "account",
                AccessKeyId = "key-id",
                SecretAccessKey = "secret",
                BucketName = "media",
                PublicBaseUrl = "https://media.example",
            };
            Uploads = new R2AssistantUploads(settings, _services.GetRequiredService<IHttpClientFactory>(), NullLogger<R2AssistantUploads>.Instance);
        }

        public R2AssistantUploads Uploads { get; }

        public void Dispose() => _services.Dispose();
    }
}

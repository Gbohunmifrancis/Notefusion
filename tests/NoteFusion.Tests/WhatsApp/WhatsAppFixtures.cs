using System.Text;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Api.Common;
using NoteFusion.Application.Activity;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Hymns.Dtos;
using NoteFusion.Application.Preview.Commands;
using NoteFusion.Application.Preview.Queries;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.WhatsApp;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// The WhatsApp tests' world: a harness, a recording WhatsApp client, a worker that answers as the test says, and an
/// <see cref="ISender"/> that runs the real submit handlers with the real <see cref="CurrentUser"/> and
/// <see cref="RequestDeviceFingerprint"/> over the acting identity, with no request in flight, as the worker runs them.
/// </summary>
internal sealed class WhatsAppWorld : IDisposable
{
    public static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    public const string Bsuid = "US.10000000000000000001";
    public const string Phone = "15550001111";

    public WhatsAppWorld()
    {
        H = new TestHarness(Now);
        Settings = new WhatsAppSettings
        {
            Enabled = true,
            PhoneNumberId = "100000000000001",
            AccessToken = "test-access-token",
            AppSecret = "test-app-secret",
            VerifyToken = "test-verify-token",
        };
        Sender = new WorldSender(this);
    }

    public TestHarness H { get; }
    public WhatsAppSettings Settings { get; set; }
    public RecordingWhatsAppClient Client { get; } = new();
    public FakeWorker Worker { get; } = new();
    public ActingIdentity Acting { get; } = new();

    /// <summary>The <c>Pricing</c> section: pay per song off unless a test turns it on.</summary>
    public PricingSettings Pricing { get; set; } = new();

    /// <summary>Claude for the chat: not set up unless a test says otherwise.</summary>
    public IClaude Claude { get; set; } = new FakeClaude("{}", ready: false);

    /// <summary>Gemini for the chat: not set up unless a test says otherwise.</summary>
    public FakeWhatsAppGemini Gemini { get; } = new();

    public WhatsAppChatWriter Chat => new(Claude, Gemini, Settings, NullLogger<WhatsAppChatWriter>.Instance);
    public ISender Sender { get; }

    public ICurrentUser CurrentUser => new CurrentUser(new HttpContextAccessor(), Acting);
    public IDeviceFingerprint Device => new RequestDeviceFingerprint(new HttpContextAccessor(), Acting);

    public IngestWhatsAppWebhookCommandHandler Ingest()
        => new(H.Db, H.Clock, Settings, NullLogger<IngestWhatsAppWebhookCommandHandler>.Instance);

    public Task<int> IngestAsync(string body) => Ingest().Handle(new IngestWhatsAppWebhookCommand(body), default);

    public Task<WhatsAppInboxRun> ProcessAsync()
        => new ProcessWhatsAppInboxCommandHandler(H.Db, Client, Sender, Acting, H.Clock, H.Tokens, Settings, Worker, Chat,
                NullLogger<ProcessWhatsAppInboxCommandHandler>.Instance, Pricing)
            .Handle(new ProcessWhatsAppInboxCommand(), default);

    public Task<WhatsAppFollowRun> FollowAsync()
        => new FollowWhatsAppJobsCommandHandler(H.Db, Client, Sender, new SolfaSheetPdf(), H.Clock, Settings, Worker,
                NullLogger<FollowWhatsAppJobsCommandHandler>.Instance)
            .Handle(new FollowWhatsAppJobsCommand(), default);

    public Task<int> RemindAsync()
        => new SendWhatsAppRemindersCommandHandler(H.Db, Client, H.Clock, Settings,
                NullLogger<SendWhatsAppRemindersCommandHandler>.Instance)
            .Handle(new SendWhatsAppRemindersCommand(), default);

    public User Account(string email = "singer@example.com")
    {
        var user = User.Create("Ada Singer", email, "not-a-real-hash", Now.AddDays(-30));
        user.RecordCountry("NG");
        H.Db.Users.Add(user);
        H.Db.SaveChanges();
        return user;
    }

    /// <summary>A contact made the way the webhook makes one, last seen <paramref name="lastSeen"/> (now by default).</summary>
    public WhatsAppContact Contact(Guid? linkedTo = null, DateTime? lastSeen = null, string bsuid = Bsuid, string? phone = Phone)
    {
        var contact = WhatsAppContact.Create(bsuid, Now.AddDays(-1));
        contact.SeenAt(lastSeen ?? Now, "Ada", phone);
        if (linkedTo is { } user)
            contact.Link(user, Now.AddHours(-2));
        H.Db.WhatsAppContacts.Add(contact);
        H.Db.SaveChanges();
        return contact;
    }

    public static string Signed(string body, string secret) => "sha256=" + WhatsAppSignature.Sign(Encoding.UTF8.GetBytes(body), secret);

    public void Dispose() => H.Dispose();

    private sealed class WorldSender(WhatsAppWorld w) : ISender
    {
        private ActivityRecorder Activity => new(w.H.Db, w.H.Clock, w.Device, w.H.ClientApp, w.CurrentUser);

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
            => request switch
            {
                SubmitTranscriptionCommand submit => (Task<TResponse>)(object)new SubmitTranscriptionCommandHandler(
                        w.Worker, w.H.Db, w.CurrentUser, w.H.Clock, w.Device, w.H.DeviceRegister, Activity, w.H.QuotaGate, pricing: w.Pricing)
                    .Handle(submit, cancellationToken),
                SubmitLinkTranscriptionCommand link => (Task<TResponse>)(object)new SubmitLinkTranscriptionCommandHandler(
                        w.Worker, w.H.Db, w.CurrentUser, w.H.Clock, w.Device, Activity, w.H.QuotaGate, pricing: w.Pricing)
                    .Handle(link, cancellationToken),
                SubmitPreviewCommand preview => (Task<TResponse>)(object)new SubmitPreviewCommandHandler(
                        w.Worker, w.H.Db, w.H.Clock, w.Device, new StubClientIpAddress(), Activity, w.H.QuotaGate, w.Pricing)
                    .Handle(preview, cancellationToken),
                SubmitPreviewLinkCommand previewLink => (Task<TResponse>)(object)new SubmitPreviewLinkCommandHandler(
                        w.Worker, w.H.Db, w.H.Clock, w.Device, new StubClientIpAddress(), Activity, w.H.QuotaGate, w.Pricing)
                    .Handle(previewLink, cancellationToken),
                GetPreviewJobQuery read => (Task<TResponse>)(object)new GetPreviewJobQueryHandler(w.Worker, w.H.Db, w.H.Clock)
                    .Handle(read, cancellationToken),
                _ => throw new NotSupportedException($"{request.GetType().Name} is not wired into the WhatsApp test sender."),
            };

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
            => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}

/// <summary>An <see cref="IWhatsAppClient"/> that records what would have been sent and hands out the media a test sets.</summary>
internal sealed class RecordingWhatsAppClient : IWhatsAppClient
{
    private int _next;

    public List<(WhatsAppRecipient To, string Body)> Texts { get; } = [];
    public List<(WhatsAppRecipient To, string Body, IReadOnlyList<WhatsAppButton> Buttons)> Buttons { get; } = [];
    public List<(WhatsAppRecipient To, WhatsAppDocument Document, string FileName, string? Caption)> Documents { get; } = [];
    public List<(WhatsAppRecipient To, WhatsAppList List)> Lists { get; } = [];
    public List<(string Id, bool Typing)> Read { get; } = [];
    public List<(WhatsAppRecipient To, byte[] Bytes, string MimeType, bool Voice)> Audios { get; } = [];
    public List<(WhatsAppRecipient To, string Name, string Language, IReadOnlyList<string> Params, string? UrlSuffix)> Templates { get; } = [];
    public List<(string MediaId, long MaxBytes)> Downloads { get; } = [];

    /// <summary>What a download answers: an Ogg voice note by default.</summary>
    public Result<WhatsAppMedia> Media { get; set; } = new WhatsAppMedia("OggS\0\x02"u8.ToArray(), "audio/ogg; codecs=opus");

    /// <summary>When set, every send is refused with it.</summary>
    public Error? Refuse { get; set; }

    public Task<Result<string>> SendTextAsync(WhatsAppRecipient to, string body, CancellationToken ct = default)
    {
        if (Refuse is { } refused) return Task.FromResult<Result<string>>(refused);
        Texts.Add((to, body));
        return Task.FromResult<Result<string>>($"wamid.out.{++_next}");
    }

    public Task<Result<string>> SendButtonsAsync(WhatsAppRecipient to, string body, IReadOnlyList<WhatsAppButton> buttons, CancellationToken ct = default)
    {
        if (Refuse is { } refused) return Task.FromResult<Result<string>>(refused);
        Buttons.Add((to, body, buttons));
        return Task.FromResult<Result<string>>($"wamid.out.{++_next}");
    }

    public Task<Result<string>> SendListAsync(WhatsAppRecipient to, WhatsAppList list, CancellationToken ct = default)
    {
        if (Refuse is { } refused) return Task.FromResult<Result<string>>(refused);
        Lists.Add((to, list));
        return Task.FromResult<Result<string>>($"wamid.out.{++_next}");
    }

    public Task<Result<string>> SendDocumentAsync(WhatsAppRecipient to, WhatsAppDocument document, string fileName, string? caption, CancellationToken ct = default)
    {
        if (Refuse is { } refused) return Task.FromResult<Result<string>>(refused);
        Documents.Add((to, document, fileName, caption));
        return Task.FromResult<Result<string>>($"wamid.out.{++_next}");
    }

    public Task<Result<string>> SendAudioAsync(WhatsAppRecipient to, byte[] bytes, string mimeType, bool voice, CancellationToken ct = default)
    {
        if (Refuse is { } refused) return Task.FromResult<Result<string>>(refused);
        Audios.Add((to, bytes, mimeType, voice));
        return Task.FromResult<Result<string>>($"wamid.out.{++_next}");
    }

    public Task<Result<string>> SendTemplateAsync(WhatsAppRecipient to, string name, string language, IReadOnlyList<string> bodyParams, string? urlButtonSuffix, CancellationToken ct = default)
    {
        if (Refuse is { } refused) return Task.FromResult<Result<string>>(refused);
        Templates.Add((to, name, language, bodyParams, urlButtonSuffix));
        return Task.FromResult<Result<string>>($"wamid.out.{++_next}");
    }

    public Task<Result> MarkReadAsync(string waMessageId, bool typing, CancellationToken ct = default)
    {
        Read.Add((waMessageId, typing));
        return Task.FromResult(Result.Success());
    }

    public Task<Result<WhatsAppMedia>> DownloadMediaAsync(string mediaId, long maxBytes, CancellationToken ct = default)
    {
        Downloads.Add((mediaId, maxBytes));
        return Task.FromResult(Media);
    }
}

/// <summary>Stands in for the Python worker: job ids in order, what each submit asked for, and the answer a poll gets.</summary>
internal sealed class FakeWorker : ITranscriptionApi
{
    private int _next;

    public List<(string Kind, string? FileName, TranscribeOptions Options)> Submits { get; } = [];

    /// <summary>What <see cref="GetJobAsync"/> answers for a job id; pending when unset.</summary>
    public Dictionary<string, TranscriptionJobDto> Jobs { get; } = [];

    public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
    {
        Submits.Add(("audio", fileName, options));
        return Task.FromResult<Result<string>>($"job-{++_next}");
    }

    public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
    {
        Submits.Add(("score", fileName, options));
        return Task.FromResult<Result<string>>($"job-{++_next}");
    }

    public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
    {
        Submits.Add(("link", url, options));
        return Task.FromResult<Result<string>>($"job-{++_next}");
    }

    public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
        => Task.FromResult(Result<SourceDto>.Success(new SourceDto("youtube", url, "Way Maker", "Sinach", null, DurationSeconds: 240)));

    public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
        => Task.FromResult(Result<TranscriptionJobDto>.Success(
            Jobs.TryGetValue(jobId, out var job) ? job : new TranscriptionJobDto(jobId, TranscriptionStatus.Processing, 0.5, null)));

    public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<Result<HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
        => throw new NotSupportedException();

    public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));

    /// <summary>What each track render asked for.</summary>
    public List<PartRenderRequest> Renders { get; } = [];

    /// <summary>What a render answers: a short Ogg voice note by default.</summary>
    public Result<RenderedAudio> Rendered { get; set; } = new RenderedAudio([0x4F, 0x67, 0x67, 0x53, 0, 2], "audio/ogg");

    public Task<Result<RenderedAudio>> RenderPartAsync(PartRenderRequest request, CancellationToken ct = default)
    {
        Renders.Add(request);
        return Task.FromResult(Rendered);
    }
}

/// <summary>Gemini for the chat's tests: answers each model as the test says, and keeps which models were asked.</summary>
internal sealed class FakeWhatsAppGemini : IWhatsAppGemini
{
    public bool IsConfigured { get; set; }

    public List<string> Models { get; } = [];

    public List<GeminiRequest> Requests { get; } = [];

    /// <summary>The answer per model; a model not in it fails as busy (503).</summary>
    public Dictionary<string, GeminiResponse> Answers { get; } = [];

    public Task<GeminiResponse> GenerateAsync(GeminiRequest request, CancellationToken ct)
    {
        Models.Add(request.Model);
        Requests.Add(request);
        return Task.FromResult(Answers.TryGetValue(request.Model, out var answer)
            ? answer
            : GeminiResponse.Fail(Error.Network("GEMINI_SERVER_ERROR", "busy"), 503));
    }

    public static GeminiResponse Reply(string json)
        => GeminiResponse.Ok(new GeminiReply(json, new GeminiUsage(1, 1, 0, 0, 2), "test", GeminiTurn.User("x")));
}

using MediatR;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Broadcasts;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Inbox.Templates;

/// <summary>One library picture as the console's picker shows it.</summary>
public sealed record EmailImageDto(string Key, string Label, string Alt, string Url, int Width, int Height);

/// <summary>One template as the console's picker shows it: its words, its button and the pictures it allows (the default first).</summary>
public sealed record EmailTemplateDto(
    string Key,
    string Name,
    string Description,
    string Subject,
    string Heading,
    string Body,
    string ButtonLabel,
    string ButtonUrl,
    IReadOnlyList<EmailImageDto> Images,
    string? DefaultImage);

/// <param name="PostalAddressSet">Whether <c>Email__PostalAddress</c> is set; "Send to everyone" is refused until it is.</param>
public sealed record EmailTemplatesDto(IReadOnlyList<EmailTemplateDto> Templates, bool PostalAddressSet);

/// <summary><c>GET /api/admin/mail/templates</c>: the email library, for Mail's Write and Send to everyone.</summary>
public sealed record GetEmailTemplatesQuery : IRequest<Result<EmailTemplatesDto>>;

/// <summary>
/// <c>POST /api/admin/mail/templates/preview</c>: a template as it goes out, with the admin's words and picture, to a
/// person called Ada (the unsubscribe link goes nowhere). Words left blank are the template's.
/// </summary>
public sealed record PreviewEmailTemplateQuery(
    string TemplateKey, string? ImageKey, string? Subject, string? Heading, string? Body) : IRequest<Result<RenderedEmail>>;

public static class EmailTemplateErrors
{
    public static readonly Error UnknownTemplate = Error.Validation("EMAIL_TEMPLATE_UNKNOWN", "There's no email template by that name.");

    public static readonly Error ImageNotAllowed = Error.Validation(
        "EMAIL_IMAGE_NOT_ALLOWED", "That picture isn't one of this template's. Pick one from the list, or no picture.");

    /// <summary>The template and picture, checked: the picture must be one the template allows.</summary>
    public static Result<EmailTemplate> Check(string? templateKey, string? imageKey)
    {
        if (EmailTemplates.Find(templateKey) is not { } template)
            return UnknownTemplate;
        if (!template.Allows(imageKey))
            return ImageNotAllowed;
        return template;
    }
}

public sealed class GetEmailTemplatesQueryHandler : IRequestHandler<GetEmailTemplatesQuery, Result<EmailTemplatesDto>>
{
    private readonly ICurrentUser _caller;
    private readonly BroadcastSettings _settings;

    public GetEmailTemplatesQueryHandler(ICurrentUser caller, BroadcastSettings settings)
    {
        _caller = caller;
        _settings = settings;
    }

    public Task<Result<EmailTemplatesDto>> Handle(GetEmailTemplatesQuery request, CancellationToken ct)
    {
        if (_caller.UserId is null || _caller.Role != UserRole.Admin)
            return Task.FromResult<Result<EmailTemplatesDto>>(AdminErrors.NotAuthenticated);

        var templates = EmailTemplates.All.Select(t => new EmailTemplateDto(
                t.Key, t.Name, t.Description, t.Subject, t.Heading, t.Body, t.ButtonLabel,
                EmailTemplates.SiteLink(_settings.SiteUrl, t.ButtonPath),
                t.Images.Select(EmailTemplates.Image).OfType<EmailImage>()
                    .Select(i => new EmailImageDto(i.Key, i.Label, i.Alt, EmailTemplates.ImageUrl(_settings.AssetBaseUrl, i), i.Width, i.Height))
                    .ToList(),
                t.DefaultImage))
            .ToList();
        return Task.FromResult<Result<EmailTemplatesDto>>(new EmailTemplatesDto(templates, _settings.PostalAddressSet));
    }
}

public sealed class PreviewEmailTemplateQueryHandler : IRequestHandler<PreviewEmailTemplateQuery, Result<RenderedEmail>>
{
    private readonly ICurrentUser _caller;
    private readonly BroadcastSettings _settings;
    private readonly IAnnouncementEmailRenderer _renderer;

    public PreviewEmailTemplateQueryHandler(ICurrentUser caller, BroadcastSettings settings, IAnnouncementEmailRenderer renderer)
    {
        _caller = caller;
        _settings = settings;
        _renderer = renderer;
    }

    public Task<Result<RenderedEmail>> Handle(PreviewEmailTemplateQuery request, CancellationToken ct)
    {
        if (_caller.UserId is null || _caller.Role != UserRole.Admin)
            return Task.FromResult<Result<RenderedEmail>>(AdminErrors.NotAuthenticated);
        var checkedTemplate = EmailTemplateErrors.Check(request.TemplateKey, request.ImageKey);
        if (checkedTemplate.IsFailure)
            return Task.FromResult<Result<RenderedEmail>>(checkedTemplate.Error);

        var email = AnnouncementComposer.Build(
            checkedTemplate.Value, request.ImageKey, request.Subject, request.Heading, request.Body, _settings,
            AnnouncementComposer.PreviewUnsubscribeUrl(_settings));
        return Task.FromResult<Result<RenderedEmail>>(_renderer.Render(new EmailRecipient("ada@example.com", "Ada Obi"), email));
    }
}

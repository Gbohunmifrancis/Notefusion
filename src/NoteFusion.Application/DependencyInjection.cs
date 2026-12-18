using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using NoteFusion.Application.Admin.Services;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Behaviors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Services;

namespace NoteFusion.Application;

/// <summary>Registers Application-layer services: MediatR, validators, pipeline behaviors.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = Assembly.GetExecutingAssembly();

        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
            cfg.AddOpenBehavior(typeof(Music.GrooveHiddenWhileOffBehavior<,>));
        });

        services.AddValidatorsFromAssembly(assembly, includeInternalTypes: true);
        services.AddScoped<ITokenIssuer, TokenIssuer>();
        services.AddScoped<Auth.Services.WhatsAppSecurityCodes>();
        services.AddScoped<IAuditLogger, AuditLogger>();
        services.AddScoped<ITrialDeviceRecorder, TrialDeviceRecorder>();
        services.AddScoped<Activity.ActivityRecorder>();
        services.AddScoped<Outreach.OutreachService>();
        services.AddScoped<Offers.OfferEmailService>();
        services.AddScoped<Inbox.Broadcasts.BroadcastService>();
        services.AddScoped<Practice.PracticeRecorder>();
        services.AddScoped<Practice.Coach.PracticeCoaching>();
        services.AddScoped<Practice.Reminders.PracticeReminderService>();
        services.AddScoped<Blog.Drafting.BlogDraftWriter>();
        services.AddScoped<Blog.Drafting.BlogGenerationRunner>();
        services.AddSingleton<Transcriptions.Tuning.EngineTuningState>();
        services.AddSingleton<Analytics.Seo.SeoSearchCache>();
        services.AddSingleton<Admin.Security.BlockedAddresses>();
        services.AddSingleton<Admin.Security.EndedAdminSessions>();
        services.AddSingleton<Admin.Security.AdminPlaceCache>();
        services.AddSingleton<Admin.Security.AdminFailedSignIns>();
        services.AddScoped<Admin.Security.AdminFailedSignInRecorder>();
        services.AddScoped<Admin.Security.AdminAlertPlaces>();
        services.AddScoped<Admin.Security.AdminSecurityNotices>();
        services.AddScoped<Admin.Security.AdminLockdown>();
        services.AddScoped<Blog.Publishing.BlogSitePublisher>();
        services.AddScoped<Billing.GooglePlay.GooglePlaySync>();
        // Write a song and practice grooves: Claude's drafting and the worker's steps (Music/MusicSteps).
        services.AddScoped<Music.MusicWriter>();
        services.AddScoped<Music.MusicSteps>();

        return services;
    }
}

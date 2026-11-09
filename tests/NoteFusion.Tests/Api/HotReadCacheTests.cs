using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using NoteFusion.Api.Controllers;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Flags.Dtos;
using NoteFusion.Application.Flags.Queries;
using NoteFusion.Application.Support;
using NoteFusion.Shared.Results;
using NSubstitute;

namespace NoteFusion.Tests.Api;

/// <summary>
/// The two anonymous reads every public page makes, remembered in memory for a short while: the season
/// (<c>GET /api/app/season</c>, a database read per page view before) and the chat's typical reply time
/// (<c>GET /api/support/info</c>, 60 days of messages per call before). Only an answer that is the same for every
/// caller is kept: never one given to a token, which may be an admin's preview.
/// </summary>
public class HotReadCacheTests
{
    [Fact]
    public async Task The_anonymous_season_is_read_once_and_an_answer_to_a_token_is_never_kept()
    {
        var sender = Substitute.For<ISender>();
        // In order: an admin's preview, then the season as it is for everyone, then the admin's again.
        sender.Send(Arg.Any<GetSeasonQuery>(), Arg.Any<CancellationToken>()).Returns(
            Result.Success(new SeasonDto(true)), Result.Success(new SeasonDto(false)), Result.Success(new SeasonDto(true)));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = new AppController(new AppReleaseSettings(), sender, cache);

        Assert.Equal(new SeasonDto(true), await Season(controller, token: true));

        // The preview just answered is not what a visitor gets: theirs is asked for, then kept.
        Assert.Equal(new SeasonDto(false), await Season(controller, token: false));
        Assert.Equal(new SeasonDto(false), await Season(controller, token: false));
        Assert.Equal(new SeasonDto(false), await Season(controller, token: false));
        await sender.Received(2).Send(Arg.Any<GetSeasonQuery>(), Arg.Any<CancellationToken>());
        Assert.Equal("public, max-age=60", controller.Response.Headers.CacheControl.ToString());

        // A token is asked every time, whatever is kept for visitors.
        Assert.Equal(new SeasonDto(true), await Season(controller, token: true));
        await sender.Received(3).Send(Arg.Any<GetSeasonQuery>(), Arg.Any<CancellationToken>());
        Assert.Equal("private, max-age=60", controller.Response.Headers.CacheControl.ToString());

        Assert.InRange(AppController.SeasonLifetime, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task The_typical_reply_time_is_read_once_and_a_failure_is_not_kept()
    {
        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<GetSupportInfoQuery>(), Arg.Any<CancellationToken>()).Returns(
            Result.Failure<SupportInfoDto>(Error.Failure("SUPPORT_DOWN", "Try again shortly.")),
            Result.Success(new SupportInfoDto(42, 7)),
            Result.Success(new SupportInfoDto(5, 9)));
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = new SupportController(sender, cache)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        Assert.IsNotType<OkObjectResult>(await controller.Info(default));

        for (var i = 0; i < 3; i++)
            Assert.Equal(new SupportInfoDto(42, 7), Assert.IsType<OkObjectResult>(await controller.Info(default)).Value);
        await sender.Received(2).Send(Arg.Any<GetSupportInfoQuery>(), Arg.Any<CancellationToken>());

        Assert.Equal(TimeSpan.FromMinutes(10), SupportController.InfoLifetime);
    }

    private static async Task<SeasonDto> Season(AppController controller, bool token)
    {
        var http = new DefaultHttpContext();
        if (token)
            http.Request.Headers.Authorization = "Bearer token";
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return (SeasonDto)Assert.IsType<OkObjectResult>(await controller.Season(default)).Value!;
    }
}

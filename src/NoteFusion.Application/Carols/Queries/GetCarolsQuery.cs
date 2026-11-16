using MediatR;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Carols.Queries;

/// <summary>
/// The Christmas carol pack as the caller sees it: every carol (no parts: <see cref="GetCarolPartsQuery"/> hands those
/// out), which one is free, and the caller's access (<see cref="CarolAccess"/>). Anonymous too, so the website shows a
/// visitor what the pack holds before they sign up.
/// </summary>
public sealed record GetCarolsQuery : IRequest<Result<CarolsDto>>;

public sealed record CarolsDto(string Access, string FreeSlug, IReadOnlyList<CarolSummaryDto> Carols);

public sealed record CarolSummaryDto(
    string Slug, string Title, string FirstLine, string Key, string Time, int Tempo, string Credit, string Url, bool Free, bool Open);

public sealed class GetCarolsQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock)
    : IRequestHandler<GetCarolsQuery, Result<CarolsDto>>
{
    public async Task<Result<CarolsDto>> Handle(GetCarolsQuery request, CancellationToken ct)
    {
        var access = await CarolAccess.ForAsync(db, clock, currentUser.UserId, ct);
        var every = CarolAccess.HasEveryCarol(access);
        var carols = CarolCatalogue.Load().Carols
            .Select(c =>
            {
                var free = c.Slug == CarolCatalogue.FreeSlug;
                return new CarolSummaryDto(c.Slug, c.Title, c.FirstLine, c.Key, c.Time, c.Tempo, c.Credit, c.Url, free, free || every);
            })
            // The free carol first, so it is the first thing a visitor can open.
            .OrderByDescending(c => c.Free)
            .ToList();
        return new CarolsDto(CarolAccess.Wire(access), CarolCatalogue.FreeSlug, carols);
    }
}

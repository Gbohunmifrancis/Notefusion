using MediatR;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Carols.Queries;

/// <summary>
/// One carol of the Christmas carol pack with its four parts, for the caller to play and save as rehearsal tracks in
/// their choir's key: to an account with every carol (<see cref="CarolAccess"/>), and the free carol to anyone.
/// <see cref="CarolErrors.PackRequired"/> otherwise.
/// </summary>
public sealed record GetCarolPartsQuery(string Slug) : IRequest<Result<CarolPartsDto>>;

/// <param name="Parts">Each voice's notes as <c>[pitchMidi, startBeat, durBeats]</c> rows, in <paramref name="Key"/>.</param>
/// <param name="Words">The tune's words, one syllable a note ("Si-lent night,_ …"), for the printed sheet.</param>
/// <param name="Verses">Every verse's lines.</param>
public sealed record CarolPartsDto(
    string Slug, string Title, string Key, string Time, int Tempo, double Pickup, string Credit, string Url,
    IReadOnlyDictionary<string, double[][]> Parts, string Words, IReadOnlyList<string[]> Verses);

public sealed class GetCarolPartsQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock)
    : IRequestHandler<GetCarolPartsQuery, Result<CarolPartsDto>>
{
    public async Task<Result<CarolPartsDto>> Handle(GetCarolPartsQuery request, CancellationToken ct)
    {
        if (CarolCatalogue.Load().Find(request.Slug ?? "") is not { } carol)
            return CarolErrors.NotFound;

        if (carol.Slug != CarolCatalogue.FreeSlug
            && !CarolAccess.HasEveryCarol(await CarolAccess.ForAsync(db, clock, currentUser.UserId, ct)))
            return CarolErrors.PackRequired;

        return new CarolPartsDto(carol.Slug, carol.Title, carol.Key, carol.Time, carol.Tempo, carol.Pickup, carol.Credit, carol.Url,
            carol.Parts, carol.Words ?? "", carol.Verses ?? []);
    }
}

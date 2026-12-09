using MediatR;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

/// <summary>
/// While Music is switched off a sheet shows no groove (its <c>groove</c> is null), whichever Library request made the sheet's DTO:
/// the clients then offer nothing to play or ask for. The row and its file are kept for when it is switched on again.
/// </summary>
public sealed class GrooveHiddenWhileOffBehavior<TRequest, TResponse>(MusicSettings? settings = null)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var response = await next();
        if (settings?.Enabled == true)
            return response;
        switch (response)
        {
            case Result<SavedTranscriptionDto> { IsSuccess: true } one when one.Value.Groove is not null:
                return (TResponse)(object)Result.Success(one.Value with { Groove = null });
            case Result<IReadOnlyList<SavedTranscriptionDto>> { IsSuccess: true } many when many.Value.Any(d => d.Groove is not null):
                return (TResponse)(object)Result.Success<IReadOnlyList<SavedTranscriptionDto>>(
                    [.. many.Value.Select(d => d.Groove is null ? d : d with { Groove = null })]);
            default:
                return response;
        }
    }
}

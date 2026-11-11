using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// Whether the caller may use Notes at all: switched on, signed in, and in phase 1 (<see cref="AssistantSettings.AdminsOnly"/>)
/// an active account the database calls an Admin, the token's role never taken on its word. Anything else is
/// <see cref="AssistantErrors.Off"/>, the 404 every assistant route answers, so the feature does not show it exists.
/// </summary>
public static class AssistantAccess
{
    public static async Task<Result> CheckAsync(
        AssistantSettings settings, ICurrentUser user, IApplicationDbContext db, CancellationToken ct)
    {
        if (!settings.Enabled || !user.IsAuthenticated || user.UserId is not { } userId)
            return AssistantErrors.Off;

        if (settings.AdminsOnly
            && !await db.Users.AnyAsync(u => u.Id == userId && u.Role == UserRole.Admin && u.IsActive, ct))
            return AssistantErrors.Off;

        return Result.Success();
    }
}

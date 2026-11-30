using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NoteFusion.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// From 27 Nov a free preview made before signing up was counted as the trial, so a newcomer's first transcription as
    /// an account came out as the week's free one with playback locked. A preview is now that week's free one instead
    /// (TrialUsage.CountUsedAsync). For the accounts caught in between: an account's first job since then, a free week's
    /// one charged, with a preview that came out on its account or its device and no trial on either, becomes the trial,
    /// and its sheet plays. A preview's own sheet kept at sign-up plays too, as it now does when saved.
    /// </summary>
    public partial class PreviewIsNotTheTrial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                WITH moved AS (
                    UPDATE transcription_jobs j SET "IsTrial" = true
                    WHERE j."IsTrial" = false AND j."PaidByCredit" = false AND j."WasPro" = false
                      AND j."TrialConsumedAtUtc" IS NOT NULL
                      AND j."CreatedAtUtc" >= TIMESTAMP '2026-11-27 00:00:00'
                      AND j."CreatedAtUtc" = (SELECT min(f."CreatedAtUtc") FROM transcription_jobs f WHERE f."UserId" = j."UserId")
                      AND NOT EXISTS (
                          SELECT 1 FROM transcription_jobs t
                          WHERE t."IsTrial" AND (t."UserId" = j."UserId"
                                OR (j."DeviceFingerprint" IS NOT NULL AND t."DeviceFingerprint" = j."DeviceFingerprint")))
                      AND EXISTS (
                          SELECT 1 FROM preview_jobs p
                          WHERE p."Succeeded" AND (p."ClaimedByUserId" = j."UserId"
                                OR (j."DeviceFingerprint" IS NOT NULL AND p."DeviceFingerprint" = j."DeviceFingerprint")))
                    RETURNING j."JobId", j."UserId"
                )
                UPDATE transcriptions s SET "Unlocked" = true
                FROM moved WHERE s."SourceJobId" = moved."JobId" AND s."UserId" = moved."UserId";

                UPDATE transcriptions s SET "Unlocked" = true
                FROM preview_jobs p
                WHERE s."Unlocked" = false AND s."SourceJobId" = p."JobId" AND p."Succeeded" AND p."ClaimedByUserId" = s."UserId";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Nothing is taken back: a sheet that plays keeps playing.
        }
    }
}

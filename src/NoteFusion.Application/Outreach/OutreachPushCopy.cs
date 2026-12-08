using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Outreach;

/// <summary>
/// The one-line push that goes with each outreach email. A tap opens the app: the plans for an unfinished
/// checkout, the record tab for someone who has not transcribed yet, and wherever they were otherwise
/// (the <c>screen</c> names are the mobile <c>notificationLink</c> allow-list). While pay per song is on
/// (<c>payPerSong</c>) the note after the free take speaks of the month's take and Unlock this song.
/// </summary>
public static class OutreachPushCopy
{
    public static PushMessage For(OutreachSegment segment, bool payPerSong = false) => segment switch
    {
        OutreachSegment.TrialSpent when payPerSong => new PushMessage(
            "Your free take is done",
            $"The first {PayPerSong.FreeSeconds} seconds are yours. Unlock this song to read the rest.",
            new Dictionary<string, string> { ["screen"] = "Upgrade" }),
        OutreachSegment.CheckoutAbandoned => new PushMessage(
            "A quick question from NoteFusion",
            "What stopped you from getting Pro? Check your email 🙏",
            new Dictionary<string, string> { ["screen"] = "Upgrade" }),
        OutreachSegment.ActiveUser => new PushMessage(
            "Got 2 minutes?",
            "We'd love to hear how NoteFusion is going for you. Check your email."),
        OutreachSegment.TrialSpent => new PushMessage(
            "Your Pro transcription is done",
            "That sheet keeps playback for good. See what Pro adds.",
            new Dictionary<string, string> { ["screen"] = "Upgrade" }),
        OutreachSegment.TriedOnce => new PushMessage(
            "Did your sheet come out right?",
            "Tell us — it helps a lot. Check your email."),
        _ => new PushMessage(
            "Ready to try your first song?",
            "Sing or paste a link and NoteFusion writes it out.",
            new Dictionary<string, string> { ["screen"] = "Record" }),
    };
}

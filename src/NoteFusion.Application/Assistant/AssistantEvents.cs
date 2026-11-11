namespace NoteFusion.Application.Assistant;

/// <summary>
/// A conversation's live stream (<see cref="Common.Interfaces.IJobEvents"/>): one <see cref="Turn"/> event whenever one of its
/// turns starts, moves to a new stage or ends. The event carries nothing; the client reads the thread again.
/// </summary>
public static class AssistantEvents
{
    public const string Turn = "turn";

    public static string Key(Guid conversationId) => $"assistant:{conversationId}";
}

namespace ChatPersona.Core.Profile;

/// <summary>
/// One "turn": consecutive messages from the same person sent close together.
/// People often reply in bursts ("haha" / "wait" / "that's crazy"); a turn keeps the burst together.
/// </summary>
public sealed class Turn
{
    public required string Sender { get; init; }
    public required DateTime Start { get; init; }
    public DateTime End { get; set; }

    /// <summary>The separate messages in this burst, in order. Media appears as [photo], [voice note]...</summary>
    public List<string> Lines { get; } = new();

    /// <summary>Which conversation session this turn belongs to (a new one starts after a long silence).</summary>
    public int Session { get; init; }

    public string Text => string.Join("\n", Lines);
}

public static class TurnBuilder
{
    /// <summary>Messages from the same person this close together count as one burst.</summary>
    public static readonly TimeSpan BurstGap = TimeSpan.FromMinutes(10);

    /// <summary>Silence this long starts a new conversation session.</summary>
    public static readonly TimeSpan SessionGap = TimeSpan.FromHours(6);

    public static List<Turn> Build(IEnumerable<ChatMessage> messages)
    {
        var turns = new List<Turn>();
        var session = 0;
        DateTime? lastAt = null;

        foreach (var m in messages)
        {
            if (m.Kind is MessageKind.System or MessageKind.Deleted) continue;
            var line = Render(m);
            if (line.Length == 0) continue;

            if (lastAt is { } prev && m.Timestamp - prev > SessionGap) session++;
            lastAt = m.Timestamp;

            var current = turns.Count > 0 ? turns[^1] : null;
            if (current != null && current.Sender == m.Sender && current.Session == session
                && m.Timestamp - current.End <= BurstGap)
            {
                current.Lines.Add(line);
                current.End = m.Timestamp;
            }
            else
            {
                var t = new Turn { Sender = m.Sender, Start = m.Timestamp, End = m.Timestamp, Session = session };
                t.Lines.Add(line);
                turns.Add(t);
            }
        }
        return turns;
    }

    private static string Render(ChatMessage m) => m.Kind switch
    {
        MessageKind.Media when m.Text.Length > 0 => $"[{m.MediaType}] {m.Text}",
        MessageKind.Media => $"[{m.MediaType}]",
        _ => m.Text.Trim(),
    };
}

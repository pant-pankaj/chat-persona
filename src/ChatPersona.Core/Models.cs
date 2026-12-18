namespace ChatPersona.Core;

/// <summary>What a single line in the export turned out to be.</summary>
public enum MessageKind
{
    Text,
    Media,
    Deleted,
    System
}

public enum ExportFormat
{
    Unknown,
    Android,
    IPhone
}

/// <summary>How the dates in the export are written.</summary>
public enum DateOrder
{
    DayMonthYear,
    MonthDayYear,
    YearMonthDay
}

/// <summary>One message from the chat after parsing and cleaning.</summary>
public sealed class ChatMessage
{
    /// <summary>Position in the export, starting at 0.</summary>
    public int Index { get; init; }

    /// <summary>Time as written in the export (the phone's local time, no time zone).</summary>
    public DateTime Timestamp { get; init; }

    /// <summary>Display name or phone number. Empty for system lines.</summary>
    public string Sender { get; init; } = "";

    public string Text { get; set; } = "";

    public MessageKind Kind { get; init; }

    /// <summary>photo, video, voice note, sticker, document... Only set when Kind is Media.</summary>
    public string? MediaType { get; init; }

    /// <summary>True when WhatsApp marked the message as edited.</summary>
    public bool Edited { get; set; }

    /// <summary>Stable ID used to spot duplicates across imports. Set by the parser.</summary>
    public string Fingerprint { get; set; } = "";

    public override string ToString() => $"[{Timestamp:yyyy-MM-dd HH:mm}] {Sender}: {Text}";
}

public sealed class ParseStats
{
    public int TotalLines { get; set; }
    public int Messages { get; set; }
    public int TextMessages { get; set; }
    public int MediaMessages { get; set; }
    public int DeletedMessages { get; set; }
    public int SystemMessages { get; set; }
    public int ContinuationLines { get; set; }
    public int UnparsedLines { get; set; }
}

public sealed class ParseResult
{
    public List<ChatMessage> Messages { get; init; } = new();
    public ExportFormat Format { get; init; }
    public DateOrder DateOrder { get; init; }

    /// <summary>True when no date proved which order is used (every day and month was 12 or less).</summary>
    public bool DateOrderWasGuessed { get; init; }

    /// <summary>Everyone who sent at least one non-system message, most active first.</summary>
    public List<string> Participants { get; init; } = new();

    public ParseStats Stats { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    /// <summary>
    /// Wraps messages that are already stored (for example a persona's merged history)
    /// so the profiler and example builder can work on them like a fresh parse.
    /// </summary>
    public static ParseResult FromMessages(List<ChatMessage> messages)
    {
        var ordered = messages.OrderBy(m => m.Timestamp).ThenBy(m => m.Index).ToList();
        var participants = ordered
            .Where(m => m.Kind != MessageKind.System && m.Sender.Length > 0)
            .GroupBy(m => m.Sender)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .ToList();
        return new ParseResult { Messages = ordered, Participants = participants };
    }

    public DateTime? FirstMessageAt => Messages.Count == 0 ? null : Messages[0].Timestamp;
    public DateTime? LastMessageAt => Messages.Count == 0 ? null : Messages[^1].Timestamp;
    public bool IsGroupChat => Participants.Count > 2;
}

public sealed class ParseOptions
{
    /// <summary>Order to use when the export never proves it. Day first is the default in India.</summary>
    public DateOrder FallbackDateOrder { get; init; } = DateOrder.DayMonthYear;

    /// <summary>Force a date order and skip detection.</summary>
    public DateOrder? ForceDateOrder { get; init; }
}

/// <summary>Thrown when the file is not a WhatsApp chat export or cannot be read.</summary>
public sealed class ChatImportException : Exception
{
    public string Code { get; }

    public ChatImportException(string code, string message) : base(message)
    {
        Code = code;
    }
}

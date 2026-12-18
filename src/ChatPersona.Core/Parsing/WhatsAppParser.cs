using System.Globalization;
using System.Text.RegularExpressions;
using ChatPersona.Core.Import;

namespace ChatPersona.Core.Parsing;

/// <summary>
/// Turns the text of a WhatsApp "Export chat" file into clean messages.
/// Handles Android and iPhone formats, day/month order, 12 and 24 hour clocks,
/// multi-line messages, media placeholders, deleted messages and system notices.
/// </summary>
public sealed class WhatsAppParser
{
    // Android: 12/05/2024, 9:41 pm - Rahul: hey     |  12.05.24, 21:41 - Rahul: hey
    private static readonly Regex AndroidHeader = new(
        @"^(?<date>\d{1,4}[./-]\d{1,2}[./-]\d{1,4}),?\s+(?<time>\d{1,2}[:.]\d{2}(?:[:.]\d{2})?)\s*(?<ampm>[AaPp]\.?\s?[Mm]\.?|पूर्वाह्न|अपराह्न)?\s*[-–]\s(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // iPhone: [12/05/24, 9:41:23 PM] Rahul: hey
    private static readonly Regex IPhoneHeader = new(
        @"^\[(?<date>\d{1,4}[./-]\d{1,2}[./-]\d{1,4}),?\s+(?<time>\d{1,2}[:.]\d{2}(?:[:.]\d{2})?)\s*(?<ampm>[AaPp]\.?\s?[Mm]\.?|पूर्वाह्न|अपराह्न)?\]\s*(?<rest>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex DateParts = new(@"[./-]", RegexOptions.Compiled);

    private static readonly Regex AttachedFile = new(
        @"^<attached:\s*(?<file>[^>]+)>$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex AndroidFileAttached = new(
        @"^(?<file>\S+\.\w{2,5})\s\(file attached\)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex IPhoneGroupEvent = new(
        @"^(\S.*\s)?(added|removed|left|changed|created|joined)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private const string EditedMarker = "<This message was edited>";

    private static readonly string[] SystemPhrases =
    {
        "end-to-end encrypted",
        "changed this group's icon",
        "changed the group description",
        "changed the subject from",
        "changed the subject to",
        "joined using this group's invite link",
        "security code with",
        "security code changed",
        "turned on disappearing messages",
        "turned off disappearing messages",
        "this chat is with a business account",
        "created group \"",
        "you created group",
        "changed their phone number",
        "pinned a message",
    };

    private static readonly Regex CallNotice = new(
        @"^(missed )?(group )?(voice|video) call(\s*[,•·]\s*.*|\s+\d.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, string> OmittedMedia = new(StringComparer.OrdinalIgnoreCase)
    {
        ["<media omitted>"] = "media",
        ["image omitted"] = "photo",
        ["video omitted"] = "video",
        ["audio omitted"] = "voice note",
        ["sticker omitted"] = "sticker",
        ["gif omitted"] = "gif",
        ["document omitted"] = "document",
        ["contact card omitted"] = "contact",
        ["null"] = "view once",
        ["<view once message>"] = "view once",
    };

    private static readonly HashSet<string> DeletedTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        "this message was deleted",
        "you deleted this message",
        "this message was deleted.",
        "you deleted this message.",
    };

    private readonly ParseOptions _options;

    public WhatsAppParser(ParseOptions? options = null)
    {
        _options = options ?? new ParseOptions();
    }

    private sealed class RawRecord
    {
        public required string Date;
        public required string Time;
        public string? AmPm;
        public required string Rest;
        public readonly List<string> Continuation = new();
    }

    public ParseResult Parse(string exportText)
    {
        if (string.IsNullOrWhiteSpace(exportText))
            throw new ChatImportException("empty_file", "The file is empty.");

        var lines = exportText.Split('\n');
        var stats = new ParseStats { TotalLines = lines.Length };
        var warnings = new List<string>();

        var format = DetectFormat(lines);
        if (format == ExportFormat.Unknown)
            throw new ChatImportException("not_whatsapp",
                "This doesn't look like a WhatsApp chat export. Open the chat in WhatsApp, tap Export chat, and share the file here.");

        var header = format == ExportFormat.IPhone ? IPhoneHeader : AndroidHeader;

        // Pass 1: split into records. Lines without a header belong to the message above.
        var records = new List<RawRecord>();
        foreach (var rawLine in lines)
        {
            var line = TextCleaner.CleanLine(rawLine);
            var m = header.Match(line);
            if (m.Success)
            {
                records.Add(new RawRecord
                {
                    Date = m.Groups["date"].Value,
                    Time = m.Groups["time"].Value,
                    AmPm = m.Groups["ampm"].Success ? m.Groups["ampm"].Value : null,
                    Rest = m.Groups["rest"].Value,
                });
            }
            else if (records.Count > 0)
            {
                records[^1].Continuation.Add(line);
                if (line.Length > 0) stats.ContinuationLines++;
            }
            else if (line.Trim().Length > 0)
            {
                stats.UnparsedLines++;
            }
        }

        // Pass 2: work out the date order from every date in the file.
        var (order, guessed) = _options.ForceDateOrder is { } forced
            ? (forced, false)
            : DetectDateOrder(records.Select(r => r.Date));
        if (guessed)
            warnings.Add($"No date in the chat proved whether the day or the month comes first. Assumed {Describe(order)}.");

        // Pass 3: build messages.
        var messages = new List<ChatMessage>(records.Count);
        var badDates = 0;
        foreach (var rec in records)
        {
            if (!TryBuildTimestamp(rec, order, out var ts))
            {
                badDates++;
                stats.UnparsedLines++;
                continue;
            }
            messages.Add(BuildMessage(rec, ts, format, messages.Count));
        }

        if (badDates > 0)
            warnings.Add($"{badDates} line(s) had a date or time that could not be read and were skipped.");
        if (stats.UnparsedLines > badDates)
            warnings.Add($"{stats.UnparsedLines - badDates} line(s) before the first message were ignored.");

        if (format == ExportFormat.IPhone) MarkIPhoneGroupEvents(messages);

        // Messages are normally in order already; a stable sort guards against odd exports.
        messages = messages.OrderBy(m => m.Timestamp).ThenBy(m => m.Index).ToList();

        Fingerprinter.Assign(messages);

        foreach (var msg in messages)
        {
            stats.Messages++;
            switch (msg.Kind)
            {
                case MessageKind.Text: stats.TextMessages++; break;
                case MessageKind.Media: stats.MediaMessages++; break;
                case MessageKind.Deleted: stats.DeletedMessages++; break;
                case MessageKind.System: stats.SystemMessages++; break;
            }
        }

        var participants = messages
            .Where(m => m.Kind != MessageKind.System && m.Sender.Length > 0)
            .GroupBy(m => m.Sender)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .ToList();

        if (participants.Count == 0)
            throw new ChatImportException("no_messages", "The file was read, but it has no messages from people.");
        if (participants.Count > 2)
            warnings.Add($"This is a group chat with {participants.Count} people. Choose one person for the bot to imitate.");

        return new ParseResult
        {
            Messages = messages,
            Format = format,
            DateOrder = order,
            DateOrderWasGuessed = guessed,
            Participants = participants,
            Stats = stats,
            Warnings = warnings,
        };
    }

    /// <summary>Looks at the first 200 non-empty lines and picks the format that matches more of them.</summary>
    public static ExportFormat DetectFormat(IEnumerable<string> lines)
    {
        int android = 0, iphone = 0, seen = 0;
        foreach (var raw in lines)
        {
            var line = TextCleaner.CleanLine(raw);
            if (line.Trim().Length == 0) continue;
            if (IPhoneHeader.IsMatch(line)) iphone++;
            else if (AndroidHeader.IsMatch(line)) android++;
            if (++seen >= 200) break;
        }
        if (android == 0 && iphone == 0) return ExportFormat.Unknown;
        return iphone > android ? ExportFormat.IPhone : ExportFormat.Android;
    }

    /// <summary>
    /// A 4-digit first part means year first. Otherwise any first part over 12 proves day first,
    /// and any second part over 12 proves month first. If nothing proves it, use the fallback.
    /// </summary>
    public (DateOrder order, bool guessed) DetectDateOrder(IEnumerable<string> dates)
    {
        bool firstOver12 = false, secondOver12 = false, yearFirst = false;
        foreach (var d in dates)
        {
            var parts = DateParts.Split(d);
            if (parts.Length != 3) continue;
            if (parts[0].Length == 4) { yearFirst = true; break; }
            if (int.TryParse(parts[0], out var a) && a > 12) firstOver12 = true;
            if (int.TryParse(parts[1], out var b) && b > 12) secondOver12 = true;
            if (firstOver12 && !secondOver12) { /* keep scanning in case of mixed data */ }
        }

        if (yearFirst) return (DateOrder.YearMonthDay, false);
        if (firstOver12 && !secondOver12) return (DateOrder.DayMonthYear, false);
        if (secondOver12 && !firstOver12) return (DateOrder.MonthDayYear, false);
        return (_options.FallbackDateOrder, true);
    }

    private static bool TryBuildTimestamp(RawRecord rec, DateOrder order, out DateTime ts)
    {
        ts = default;
        var parts = DateParts.Split(rec.Date);
        if (parts.Length != 3) return false;
        if (!int.TryParse(parts[0], out var p0) || !int.TryParse(parts[1], out var p1) || !int.TryParse(parts[2], out var p2))
            return false;

        int year, month, day;
        switch (order)
        {
            case DateOrder.YearMonthDay: year = p0; month = p1; day = p2; break;
            case DateOrder.MonthDayYear: month = p0; day = p1; year = p2; break;
            default: day = p0; month = p1; year = p2; break;
        }
        if (year < 100) year += 2000;

        var timeParts = rec.Time.Split(':', '.');
        if (!int.TryParse(timeParts[0], out var hour) || !int.TryParse(timeParts[1], out var minute)) return false;
        var second = timeParts.Length > 2 && int.TryParse(timeParts[2], out var s) ? s : 0;

        if (rec.AmPm is { } ampm)
        {
            var isPm = IsPm(ampm);
            if (hour < 1 || hour > 12) return false;
            if (hour == 12) hour = 0;
            if (isPm) hour += 12;
        }

        if (month < 1 || month > 12 || day < 1 || day > DateTime.DaysInMonth(Math.Clamp(year, 1, 9999), month)) return false;
        if (hour > 23 || minute > 59 || second > 59) return false;

        ts = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified);
        return true;
    }

    private static bool IsPm(string token)
    {
        if (token.Contains("अपराह्न")) return true;
        if (token.Contains("पूर्वाह्न")) return false;
        var t = token.Replace(".", "").Replace(" ", "").ToLowerInvariant();
        return t.StartsWith('p');
    }

    private static ChatMessage BuildMessage(RawRecord rec, DateTime ts, ExportFormat format, int index)
    {
        string sender, text;
        var colon = rec.Rest.IndexOf(": ", StringComparison.Ordinal);
        if (colon > 0)
        {
            sender = rec.Rest[..colon].Trim();
            text = rec.Rest[(colon + 2)..];
        }
        else if (rec.Rest.EndsWith(':'))
        {
            sender = rec.Rest[..^1].Trim();
            text = "";
        }
        else
        {
            // Android system notices have no "Name: " part.
            sender = "";
            text = rec.Rest;
        }

        // Continuation lines are part of this message; trailing empty lines are dropped.
        if (rec.Continuation.Count > 0)
        {
            var extra = rec.Continuation.ToList();
            while (extra.Count > 0 && extra[^1].Trim().Length == 0) extra.RemoveAt(extra.Count - 1);
            if (extra.Count > 0) text = text + "\n" + string.Join("\n", extra);
        }

        var edited = false;
        if (text.Contains(EditedMarker, StringComparison.OrdinalIgnoreCase))
        {
            edited = true;
            text = text.Replace(EditedMarker, "", StringComparison.OrdinalIgnoreCase);
        }
        text = text.Trim();

        var (kind, mediaType, caption) = Classify(sender, text);

        return new ChatMessage
        {
            Index = index,
            Timestamp = ts,
            Sender = kind == MessageKind.System && format == ExportFormat.Android ? "" : sender,
            Text = caption,
            Kind = kind,
            MediaType = mediaType,
            Edited = edited,
        };
    }

    private static (MessageKind kind, string? mediaType, string text) Classify(string sender, string text)
    {
        var firstLine = text.Split('\n')[0].Trim();
        var rest = text.Contains('\n') ? text[(text.IndexOf('\n') + 1)..].Trim() : "";
        var lower = text.ToLowerInvariant();

        if (sender.Length == 0)
            return (MessageKind.System, null, text);

        if (DeletedTexts.Contains(text))
            return (MessageKind.Deleted, null, "");

        if (OmittedMedia.TryGetValue(firstLine, out var omitted))
            return (MessageKind.Media, omitted, rest);

        var attached = AttachedFile.Match(firstLine);
        if (attached.Success)
            return (MessageKind.Media, MediaFromFileName(attached.Groups["file"].Value), rest);

        var androidFile = AndroidFileAttached.Match(firstLine);
        if (androidFile.Success)
            return (MessageKind.Media, MediaFromFileName(androidFile.Groups["file"].Value), rest);

        if (lower.StartsWith("location: ") || lower.StartsWith("live location shared"))
            return (MessageKind.Media, "location", "");

        // "Missed voice call", "Missed voice call, Tap to call back", "Voice call • 2 min".
        // A real message such as "voice call kar le" is not caught.
        if (CallNotice.IsMatch(lower))
            return (MessageKind.System, null, text);

        foreach (var phrase in SystemPhrases)
            if (lower.Contains(phrase))
                return (MessageKind.System, null, text);

        return (MessageKind.Text, null, text);
    }

    private static string MediaFromFileName(string file)
    {
        var upper = file.ToUpperInvariant();
        if (upper.Contains("PHOTO")) return "photo";
        if (upper.Contains("VIDEO")) return "video";
        if (upper.Contains("AUDIO") || upper.Contains("PTT")) return "voice note";
        if (upper.Contains("STICKER")) return "sticker";
        if (upper.Contains("GIF")) return "gif";

        var ext = Path.GetExtension(file).TrimStart('.').ToLowerInvariant();
        return ext switch
        {
            "jpg" or "jpeg" or "png" or "heic" => "photo",
            "webp" => "sticker",
            "mp4" or "3gp" or "mov" => "video",
            "opus" or "ogg" or "m4a" or "aac" or "mp3" or "amr" => "voice note",
            "vcf" => "contact",
            _ => "document",
        };
    }

    /// <summary>
    /// iPhone group exports write events like "Rahul added Priya" under the group's name as sender.
    /// A sender whose every message looks like such an event is the group itself, not a person.
    /// </summary>
    private static void MarkIPhoneGroupEvents(List<ChatMessage> messages)
    {
        var bySender = messages.Where(m => m.Kind == MessageKind.Text).GroupBy(m => m.Sender);
        var groupNames = bySender
            .Where(g => g.All(m => IPhoneGroupEvent.IsMatch(m.Text) && m.Text.Length < 120)
                        && messages.Any(m => m.Sender == g.Key && m.Kind == MessageKind.System))
            .Select(g => g.Key)
            .ToHashSet();
        if (groupNames.Count == 0) return;

        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (groupNames.Contains(m.Sender) && m.Kind == MessageKind.Text)
            {
                messages[i] = new ChatMessage
                {
                    Index = m.Index, Timestamp = m.Timestamp, Sender = m.Sender,
                    Text = m.Text, Kind = MessageKind.System, Edited = m.Edited,
                };
            }
        }
    }

    private static string Describe(DateOrder order) => order switch
    {
        DateOrder.DayMonthYear => "day first (DD/MM/YYYY)",
        DateOrder.MonthDayYear => "month first (MM/DD/YYYY)",
        _ => "year first (YYYY/MM/DD)",
    };
}

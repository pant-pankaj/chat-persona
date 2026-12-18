using System.Text;

namespace ChatPersona.Core.Profile;

public sealed class CountItem
{
    public required string Value { get; init; }
    public required int Count { get; init; }
}

/// <summary>How one person texts, measured from their real messages.</summary>
public sealed class StyleProfile
{
    public required string Persona { get; init; }
    public int TextMessages { get; init; }
    public int Turns { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }

    public double AvgWordsPerMessage { get; init; }
    public int MedianCharsPerMessage { get; init; }
    public double AvgMessagesPerTurn { get; init; }
    public double ShortMessageShare { get; init; }

    public double EmojiPerMessage { get; init; }
    public List<CountItem> TopEmojis { get; init; } = new();

    public double DevanagariShare { get; init; }
    public double HinglishShare { get; init; }
    public double LowercaseShare { get; init; }

    public double QuestionShare { get; init; }
    public double ExclamationShare { get; init; }
    public double EllipsisShare { get; init; }
    public double EndsWithPeriodShare { get; init; }

    public List<CountItem> LaughStyles { get; init; } = new();
    public List<CountItem> TopWords { get; init; } = new();
    public List<CountItem> TopPhrases { get; init; } = new();
    public List<CountItem> MediaTypes { get; init; } = new();

    public double? MedianReplyMinutes { get; init; }
    public int[] MessagesByHour { get; init; } = new int[24];

    public List<string> Warnings { get; init; } = new();

    /// <summary>
    /// The profile as plain instructions for the chat model's system prompt.
    /// Only states patterns that are actually strong in the data.
    /// </summary>
    public string ToPromptText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"You are {Persona}. Reply exactly the way {Persona} texts. Never say you are an AI.");
        sb.AppendLine();
        sb.AppendLine("How you text:");

        sb.AppendLine(AvgWordsPerMessage switch
        {
            < 4 => $"- Very short messages, about {AvgWordsPerMessage:0} words each.",
            < 9 => $"- Short messages, about {AvgWordsPerMessage:0} words each.",
            < 18 => $"- Medium-length messages, about {AvgWordsPerMessage:0} words each.",
            _ => $"- Long messages, about {AvgWordsPerMessage:0} words each.",
        });

        if (AvgMessagesPerTurn >= 1.6)
            sb.AppendLine($"- You often send several messages in a row (about {AvgMessagesPerTurn:0.#} per reply). Put each one on its own line.");

        if (HinglishShare >= 0.25)
            sb.AppendLine($"- You mix Hindi and English in Latin letters (Hinglish) in about {Pct(HinglishShare)} of messages.");
        if (DevanagariShare >= 0.15)
            sb.AppendLine($"- You write in Hindi script (Devanagari) in about {Pct(DevanagariShare)} of messages.");

        if (LowercaseShare >= 0.7) sb.AppendLine("- You almost always type in lowercase.");
        if (EndsWithPeriodShare < 0.1) sb.AppendLine("- You rarely end messages with a full stop.");
        else if (EndsWithPeriodShare > 0.5) sb.AppendLine("- You usually end messages with a full stop.");
        if (ExclamationShare >= 0.2) sb.AppendLine("- You use exclamation marks a lot.");
        if (EllipsisShare >= 0.1) sb.AppendLine("- You often use \"...\".");

        if (EmojiPerMessage >= 0.3 && TopEmojis.Count > 0)
            sb.AppendLine($"- You use emoji often. Favourites: {string.Join(" ", TopEmojis.Take(5).Select(e => e.Value))}");
        else if (EmojiPerMessage < 0.05)
            sb.AppendLine("- You almost never use emoji.");

        if (LaughStyles.Count > 0)
            sb.AppendLine($"- When something is funny you write \"{LaughStyles[0].Value}\".");

        if (TopPhrases.Count > 0)
            sb.AppendLine($"- Phrases you use a lot: {string.Join(", ", TopPhrases.Take(8).Select(p => $"\"{p.Value}\""))}.");

        sb.AppendLine();
        sb.AppendLine("If you are asked about something you never talked about, stay vague and in character instead of inventing details.");
        return sb.ToString().TrimEnd();
    }

    private static string Pct(double share) => $"{share * 100:0}%";
}

public static class StyleProfiler
{
    /// <summary>Below this many text messages the profile (and the bot) will be weak.</summary>
    public const int MinGoodMessages = 200;

    public static StyleProfile Build(ParseResult chat, string persona)
    {
        if (!chat.Participants.Contains(persona))
            throw new ChatImportException("unknown_persona",
                $"\"{persona}\" is not in this chat. People found: {string.Join(", ", chat.Participants)}.");

        var all = chat.Messages;
        var mine = all.Where(m => m.Sender == persona).ToList();
        var texts = mine.Where(m => m.Kind == MessageKind.Text && m.Text.Length > 0).Select(m => m.Text).ToList();
        var turns = TurnBuilder.Build(all);
        var myTurns = turns.Where(t => t.Sender == persona).ToList();

        var warnings = new List<string>();
        if (texts.Count < MinGoodMessages)
            warnings.Add($"Only {texts.Count} text messages from {persona}. Replies will be less accurate; import a longer chat if you can.");

        int n = Math.Max(texts.Count, 1);
        var wordCounts = texts.Select(t => TextFeatures.Words(t).Count).ToList();
        var charCounts = texts.Select(t => t.Length).OrderBy(x => x).ToList();

        var emojiCounts = new Dictionary<string, int>();
        var laughCounts = new Dictionary<string, int>();
        var wordFreq = new Dictionary<string, int>();
        var phraseFreq = new Dictionary<string, int>();
        int emojiTotal = 0, devanagari = 0, hinglish = 0, lower = 0, question = 0, exclaim = 0, ellipsis = 0, period = 0;

        foreach (var t in texts)
        {
            foreach (var e in TextFeatures.Emojis(t)) { emojiTotal++; Inc(emojiCounts, e); }
            if (TextFeatures.LaughStyle(t) is { } laugh) Inc(laughCounts, laugh);
            if (TextFeatures.HasDevanagari(t)) devanagari++;

            var words = TextFeatures.Words(t);
            if (TextFeatures.HasLatinLetters(t) && words.Any(TextFeatures.HinglishMarkers.Contains)) hinglish++;
            if (TextFeatures.IsAllLowercase(t)) lower++;
            if (t.Contains('?')) question++;
            if (t.Contains('!')) exclaim++;
            if (t.Contains("..") || t.Contains('…')) ellipsis++;
            if (t.TrimEnd().EndsWith('.') && !t.TrimEnd().EndsWith("..")) period++;

            foreach (var w in words)
                if (!TextFeatures.StopWords.Contains(w) && w.Length > 1 && !w.All(char.IsDigit)) Inc(wordFreq, w);

            for (var i = 0; i + 1 < words.Count; i++)
            {
                Inc(phraseFreq, $"{words[i]} {words[i + 1]}");
                if (i + 2 < words.Count) Inc(phraseFreq, $"{words[i]} {words[i + 1]} {words[i + 2]}");
            }
        }

        var media = mine.Where(m => m.Kind == MessageKind.Media)
            .GroupBy(m => m.MediaType ?? "media")
            .Select(g => new CountItem { Value = g.Key, Count = g.Count() })
            .OrderByDescending(c => c.Count).ToList();

        var hours = new int[24];
        foreach (var m in mine) hours[m.Timestamp.Hour]++;

        return new StyleProfile
        {
            Persona = persona,
            TextMessages = texts.Count,
            Turns = myTurns.Count,
            From = mine.Count > 0 ? mine[0].Timestamp : null,
            To = mine.Count > 0 ? mine[^1].Timestamp : null,
            AvgWordsPerMessage = Math.Round(wordCounts.DefaultIfEmpty(0).Average(), 1),
            MedianCharsPerMessage = charCounts.Count == 0 ? 0 : charCounts[charCounts.Count / 2],
            AvgMessagesPerTurn = myTurns.Count == 0 ? 0 : Math.Round(myTurns.Average(t => t.Lines.Count), 2),
            ShortMessageShare = Share(wordCounts.Count(c => c <= 3), n),
            EmojiPerMessage = Math.Round((double)emojiTotal / n, 2),
            TopEmojis = Top(emojiCounts, 10, 1),
            DevanagariShare = Share(devanagari, n),
            HinglishShare = Share(hinglish, n),
            LowercaseShare = Share(lower, n),
            QuestionShare = Share(question, n),
            ExclamationShare = Share(exclaim, n),
            EllipsisShare = Share(ellipsis, n),
            EndsWithPeriodShare = Share(period, n),
            LaughStyles = Top(laughCounts, 5, 1),
            TopWords = Top(wordFreq, 25, 2),
            TopPhrases = TopPhrases(phraseFreq, 20),
            MediaTypes = media,
            MedianReplyMinutes = MedianReplyMinutes(turns, persona),
            MessagesByHour = hours,
            Warnings = warnings,
        };
    }

    /// <summary>How long the persona usually takes to answer, within the same conversation session.</summary>
    private static double? MedianReplyMinutes(List<Turn> turns, string persona)
    {
        var delays = new List<double>();
        for (var i = 1; i < turns.Count; i++)
        {
            var prev = turns[i - 1];
            var cur = turns[i];
            if (cur.Sender != persona || prev.Sender == persona || cur.Session != prev.Session) continue;
            delays.Add((cur.Start - prev.End).TotalMinutes);
        }
        if (delays.Count == 0) return null;
        delays.Sort();
        return Math.Round(delays[delays.Count / 2], 1);
    }

    /// <summary>Phrases used at least 3 times, skipping ones made only of stop words.</summary>
    private static List<CountItem> TopPhrases(Dictionary<string, int> freq, int take) =>
        freq.Where(kv => kv.Value >= 3 && !kv.Key.Split(' ').All(TextFeatures.StopWords.Contains))
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(take)
            .Select(kv => new CountItem { Value = kv.Key, Count = kv.Value })
            .ToList();

    private static List<CountItem> Top(Dictionary<string, int> freq, int take, int minCount) =>
        freq.Where(kv => kv.Value >= minCount)
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Take(take)
            .Select(kv => new CountItem { Value = kv.Key, Count = kv.Value })
            .ToList();

    private static void Inc(Dictionary<string, int> d, string key) =>
        d[key] = d.TryGetValue(key, out var c) ? c + 1 : 1;

    private static double Share(int count, int total) => Math.Round((double)count / Math.Max(total, 1), 3);
}

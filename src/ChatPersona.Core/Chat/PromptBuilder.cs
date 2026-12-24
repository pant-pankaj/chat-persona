using System.Text;
using System.Text.RegularExpressions;

namespace ChatPersona.Core.Chat;

/// <summary>One message in the format chat models expect ("system", "user" or "assistant").</summary>
public sealed record PromptMessage(string Role, string Content);

/// <summary>A message in the app conversation between the user and the persona.</summary>
public sealed record ConversationLine(bool FromPersona, string Text);

public sealed class PromptOptions
{
    /// <summary>Real examples placed in the prompt. Small models do best with 8 to 15.</summary>
    public int MaxExamples { get; init; } = 12;

    /// <summary>Recent app messages sent along for context.</summary>
    public int MaxHistory { get; init; } = 16;

    /// <summary>Most separate messages the persona may send in one reply.</summary>
    public int MaxReplyLines { get; init; } = 4;

    /// <summary>Rough cap on the system prompt, in characters (about 4 characters per token).</summary>
    public int MaxSystemChars { get; init; } = 7000;
}

/// <summary>Builds the full prompt: who to be, how they text, real examples, memories, and the conversation.</summary>
public static class PromptBuilder
{
    public static List<PromptMessage> Build(
        string personaName,
        string? userName,
        string stylePrompt,
        IReadOnlyList<Training.ReplyExample> examples,
        IReadOnlyList<string> memories,
        IReadOnlyList<ConversationLine> history,
        string newMessage,
        PromptOptions? options = null)
    {
        var o = options ?? new PromptOptions();
        var them = string.IsNullOrWhiteSpace(userName) ? "Them" : userName;

        var sb = new StringBuilder();
        sb.AppendLine(stylePrompt.Trim());
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(userName))
            sb.AppendLine($"You are texting with {userName} on WhatsApp, the same way you always have.");
        sb.AppendLine($"Reply with 1 to {o.MaxReplyLines} short messages, each on its own line. " +
                      $"Write only the messages: no \"{personaName}:\" prefix, no quotes, no explanations.");

        if (memories.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Things you remember from recent chats:");
            foreach (var m in memories.Take(10)) sb.AppendLine($"- {Clip(m, 200)}");
        }

        if (examples.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Real examples of how you replied before. Copy the tone, length, language and emoji, not the exact words:");
            foreach (var ex in examples.Take(o.MaxExamples))
            {
                var block = new StringBuilder();
                block.AppendLine($"{them}: {Clip(OneLine(ex.Message), 200)}");
                block.AppendLine($"{personaName}: {Clip(string.Join(" / ", ex.Reply), 240)}");
                if (sb.Length + block.Length > o.MaxSystemChars) break;
                sb.AppendLine();
                sb.Append(block);
            }
        }

        var messages = new List<PromptMessage> { new("system", sb.ToString().TrimEnd()) };
        foreach (var line in history.TakeLast(o.MaxHistory))
            messages.Add(new PromptMessage(line.FromPersona ? "assistant" : "user", line.Text));
        messages.Add(new PromptMessage("user", newMessage));
        return MergeSameRole(messages);
    }

    /// <summary>Some chat templates reject two messages in a row from the same role; join them instead.</summary>
    private static List<PromptMessage> MergeSameRole(List<PromptMessage> messages)
    {
        var merged = new List<PromptMessage>();
        foreach (var m in messages)
        {
            if (merged.Count > 0 && merged[^1].Role == m.Role && m.Role != "system")
                merged[^1] = merged[^1] with { Content = merged[^1].Content + "\n" + m.Content };
            else
                merged.Add(m);
        }
        return merged;
    }

    private static string OneLine(string s) => s.Replace("\n", " / ");
    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}

/// <summary>Turns the model's raw output into clean chat messages.</summary>
public static class ReplyFormatter
{
    private static readonly Regex ThinkBlock = new(@"<think>.*?(</think>|$)", RegexOptions.Singleline | RegexOptions.IgnoreCase);

    public static List<string> Split(string raw, string personaName, int maxLines = 4)
    {
        var text = ThinkBlock.Replace(raw ?? "", "").Trim();
        var lines = new List<string>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith(personaName + ":", StringComparison.OrdinalIgnoreCase))
                line = line[(personaName.Length + 1)..].Trim();
            line = line.TrimStart('-', '*', '•').Trim();
            if (line.Length >= 2 && line[0] == '"' && line[^1] == '"') line = line[1..^1].Trim();
            if (line.Length > 0) lines.Add(line);
        }

        // Some models answer with " / " like the examples; treat it as separate messages.
        if (lines.Count == 1 && lines[0].Contains(" / "))
            lines = lines[0].Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

        if (lines.Count > maxLines)
        {
            var kept = lines.Take(maxLines - 1).ToList();
            kept.Add(string.Join(" ", lines.Skip(maxLines - 1)));
            lines = kept;
        }
        return lines;
    }
}

/// <summary>Spots replies where the model stepped out of character.</summary>
public static class CharacterGuard
{
    private static readonly Regex Broken = new(
        @"\b(as an ai|i am an ai|i'm an ai|as a (large )?language model|i am a (large )?language model|i'm just an ai|" +
        @"i cannot (help|assist) with|i can't (help|assist) with that|openai|anthropic|chatgpt|i don't have (personal )?(feelings|experiences))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsBroken(string reply) => Broken.IsMatch(reply);

    /// <summary>Extra instruction added to the prompt when the first reply broke character.</summary>
    public const string StricterNote =
        "Stay fully in character as the real person. Never mention being an AI, a model or an assistant. " +
        "If unsure, answer briefly and casually the way they would.";
}

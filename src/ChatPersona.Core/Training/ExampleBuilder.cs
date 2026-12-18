using System.Text;
using System.Text.Json;
using ChatPersona.Core.Profile;

namespace ChatPersona.Core.Training;

/// <summary>
/// One real moment from the chat: what the other person said, and how the persona replied.
/// These are stored in the vector database and pulled into the prompt when a similar
/// message comes in. Later they also become fine-tuning data.
/// </summary>
public sealed class ReplyExample
{
    public required DateTime At { get; init; }
    public required int Session { get; init; }

    /// <summary>A few turns before the exchange, as "Name: text" lines, oldest first.</summary>
    public List<string> Context { get; init; } = new();

    /// <summary>What the other person said right before the reply.</summary>
    public required string Message { get; init; }

    /// <summary>The persona's reply, one entry per message in the burst.</summary>
    public required List<string> Reply { get; init; }

    /// <summary>Text to embed for similarity search: the incoming message, with a little context.</summary>
    public string SearchText => Context.Count == 0 ? Message : $"{Context[^1]}\n{Message}";
}

public static class ExampleBuilder
{
    public const int ContextTurns = 4;

    /// <summary>Builds every (message → persona reply) pair from the chat.</summary>
    public static List<ReplyExample> Build(ParseResult chat, string persona)
    {
        var turns = TurnBuilder.Build(chat.Messages);
        var examples = new List<ReplyExample>();

        for (var i = 1; i < turns.Count; i++)
        {
            var reply = turns[i];
            var prev = turns[i - 1];
            if (reply.Sender != persona || prev.Sender == persona || reply.Session != prev.Session) continue;
            if (reply.Lines.All(IsOnlyMedia)) continue; // nothing to learn from a reply that is just a sticker

            var context = new List<string>();
            for (var j = Math.Max(0, i - 1 - ContextTurns); j < i - 1; j++)
                if (turns[j].Session == reply.Session)
                    context.Add($"{turns[j].Sender}: {turns[j].Text}");

            examples.Add(new ReplyExample
            {
                At = reply.Start,
                Session = reply.Session,
                Context = context,
                Message = prev.Text,
                Reply = reply.Lines.ToList(),
            });
        }
        return examples;
    }

    /// <summary>
    /// Writes examples as chat-format JSONL, the format most LoRA tools (Unsloth included) accept:
    /// {"messages":[{"role":"system",...},{"role":"user",...},{"role":"assistant",...}]}
    /// </summary>
    public static void WriteFineTuneJsonl(IEnumerable<ReplyExample> examples, string systemPrompt, TextWriter writer)
    {
        foreach (var ex in examples)
        {
            var user = new StringBuilder();
            if (ex.Context.Count > 0)
            {
                user.AppendLine("Earlier in the chat:");
                foreach (var c in ex.Context) user.AppendLine(c);
                user.AppendLine();
            }
            user.Append(ex.Message);

            var record = new
            {
                messages = new object[]
                {
                    new { role = "system", content = systemPrompt },
                    new { role = "user", content = user.ToString() },
                    new { role = "assistant", content = string.Join("\n", ex.Reply) },
                },
            };
            writer.WriteLine(JsonSerializer.Serialize(record, Json.Compact));
        }
    }

    private static bool IsOnlyMedia(string line) => 
        line.StartsWith('[') && line.IndexOf(']') == line.Length - 1;
}

internal static class Json
{
    public static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

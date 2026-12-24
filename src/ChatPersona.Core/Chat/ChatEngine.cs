using ChatPersona.Core.Training;

namespace ChatPersona.Core.Chat;

/// <summary>Everything needed to answer one message.</summary>
public sealed class ChatRequest
{
    public required string PersonaName { get; init; }
    public string? UserName { get; init; }
    public required string StylePrompt { get; init; }
    public required IReadOnlyList<ReplyExample> ImportedExamples { get; init; }
    public IReadOnlyList<ReplyExample> LearnedExamples { get; init; } = Array.Empty<ReplyExample>();
    public IReadOnlyList<string> Memories { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ConversationLine> History { get; init; } = Array.Empty<ConversationLine>();
    public required string Message { get; init; }
}

/// <summary>The prompt to send, plus a real reply to fall back on if the model is missing or fails.</summary>
public sealed class ChatPlan
{
    public required List<PromptMessage> Prompt { get; init; }
    public required List<RetrievedExample> Retrieved { get; init; }
    public required List<string> FallbackReply { get; init; }
    public required string PersonaName { get; init; }
}

public sealed class ChatReply
{
    public required List<string> Lines { get; init; }

    /// <summary>"model" (generated), "retrieval" (no model configured) or "fallback" (model failed).</summary>
    public required string Source { get; init; }

    public string? ModelName { get; init; }
    public int RetrievedCount { get; init; }

    /// <summary>True when the first answer broke character and was generated again.</summary>
    public bool Regenerated { get; init; }

    public string? Error { get; init; }
}

public static class ChatEngine
{
    public static ChatPlan Plan(ChatRequest req, PromptOptions? options = null)
    {
        var o = options ?? new PromptOptions();
        var index = new LexicalIndex(req.ImportedExamples, req.LearnedExamples);

        var lastPersonaLine = req.History.LastOrDefault(h => h.FromPersona)?.Text;
        // Most of the examples are the closest matches; at least 3 are general style samples,
        // so short or new-topic messages still sound right.
        const int styleSlots = 3;
        var retrieved = index.Search(req.Message, Math.Max(o.MaxExamples - styleSlots, 1), lastPersonaLine);
        var chosen = retrieved.Select(r => r.Example).ToList();
        chosen.AddRange(index.StyleSamples(o.MaxExamples - chosen.Count, chosen));

        var prompt = PromptBuilder.Build(req.PersonaName, req.UserName, req.StylePrompt,
            chosen, req.Memories, req.History, req.Message, o);

        var fallback = retrieved.FirstOrDefault()?.Example.Reply
                       ?? index.StyleSamples(1).FirstOrDefault()?.Reply
                       ?? new List<string> { "hmm" };

        return new ChatPlan
        {
            Prompt = prompt,
            Retrieved = retrieved,
            FallbackReply = fallback.ToList(),
            PersonaName = req.PersonaName,
        };
    }

    /// <summary>
    /// Asks the model; regenerates once if the reply breaks character; falls back to the closest
    /// real reply if there is no model or it fails, so the user always gets an answer.
    /// </summary>
    public static async Task<ChatReply> ReplyAsync(ChatPlan plan, IChatModel? model, int maxLines = 4, CancellationToken ct = default)
    {
        if (model is null)
            return new ChatReply { Lines = plan.FallbackReply, Source = "retrieval", RetrievedCount = plan.Retrieved.Count };

        try
        {
            var raw = await model.CompleteAsync(plan.Prompt, ct);
            var regenerated = false;
            if (CharacterGuard.IsBroken(raw) || ReplyFormatter.Split(raw, plan.PersonaName, maxLines).Count == 0)
            {
                regenerated = true;
                raw = await model.CompleteAsync(WithStricterNote(plan.Prompt), ct);
                if (CharacterGuard.IsBroken(raw))
                    return new ChatReply
                    {
                        Lines = plan.FallbackReply, Source = "fallback", ModelName = model.Name,
                        RetrievedCount = plan.Retrieved.Count, Regenerated = true, Error = "out_of_character",
                    };
            }

            var lines = ReplyFormatter.Split(raw, plan.PersonaName, maxLines);
            if (lines.Count == 0) lines = plan.FallbackReply;
            return new ChatReply
            {
                Lines = lines, Source = "model", ModelName = model.Name,
                RetrievedCount = plan.Retrieved.Count, Regenerated = regenerated,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ModelUnavailableException
                                       or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            return new ChatReply
            {
                Lines = plan.FallbackReply, Source = "fallback", ModelName = model.Name,
                RetrievedCount = plan.Retrieved.Count, Error = ex.GetBaseException().Message,
            };
        }
    }

    public static List<PromptMessage> WithStricterNote(List<PromptMessage> prompt)
    {
        var copy = prompt.ToList();
        copy[0] = copy[0] with { Content = copy[0].Content + "\n\n" + CharacterGuard.StricterNote };
        return copy;
    }
}

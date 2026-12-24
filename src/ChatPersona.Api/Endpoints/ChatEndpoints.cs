using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatPersona.Api.Services;
using ChatPersona.Api.Storage;
using ChatPersona.Core.Chat;

namespace ChatPersona.Api.Endpoints;

public sealed record ChatMessageRequest(string Message);
public sealed record FeedbackRequest(string? Rating, string? EditedText);

public static class ChatEndpoints
{
    private const int MaxReplyLines = 4;

    private static readonly JsonSerializerOptions SseJson = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        var chat = app.MapGroup("/personas/{id}/chat").RequireAuthorization().WithTags("Chat");

        // Whole reply at once.
        chat.MapPost("/", async (string id, ChatMessageRequest body, ClaimsPrincipal user,
            IChatStore store, ChatService chats, ILogger<ChatService> logger, CancellationToken ct) =>
        {
            var (persona, error) = await Load(id, user, store, body.Message);
            if (error != null) return error;

            var prepared = await chats.PrepareAsync(persona!, body.Message.Trim());
            var reply = await ChatEngine.ReplyAsync(prepared.Plan, chats.Model, MaxReplyLines, ct);
            LogFallback(logger, reply);
            var turn = await chats.SaveReplyAsync(persona!, prepared.UserTurn, reply);

            return Results.Ok(new { userMessage = Turn(prepared.UserTurn), reply = Turn(turn), meta = Meta(reply) });
        });

        // The reply word by word as Server-Sent Events:
        //   event: start  data: {"userMessage": {...}}
        //   event: token  data: {"text": "kuch "}        (repeated)
        //   event: done   data: {"reply": {...}, "meta": {...}}
        // The "done" reply is final: if the streamed text broke character it is replaced there.
        chat.MapPost("/stream", async (string id, ChatMessageRequest body, ClaimsPrincipal user, HttpContext http,
            IChatStore store, ChatService chats, ILogger<ChatService> logger) =>
        {
            var (persona, error) = await Load(id, user, store, body.Message);
            if (error != null) { await error.ExecuteAsync(http); return; }

            var ct = http.RequestAborted;
            var prepared = await chats.PrepareAsync(persona!, body.Message.Trim());

            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no"; // stop proxies such as Caddy/nginx buffering the stream
            await Send(http, "start", new { userMessage = Turn(prepared.UserTurn) });

            var reply = await StreamReply(http, prepared.Plan, chats.Model, ct);
            LogFallback(logger, reply);
            var turn = await chats.SaveReplyAsync(persona!, prepared.UserTurn, reply);
            await Send(http, "done", new { reply = Turn(turn), meta = Meta(reply) });
        });

        chat.MapGet("/", async (string id, string? before, int? take, ClaimsPrincipal user, IChatStore store) =>
        {
            var (persona, error) = await Load(id, user, store);
            if (error != null) return error;

            var all = await store.GetConversationAsync(persona!.UserId, persona.Id);
            var end = before is null ? all.Count : all.FindIndex(t => t.Id == before);
            if (end < 0) end = all.Count;
            var n = Math.Clamp(take ?? 50, 1, 200);
            var start = Math.Max(0, end - n);
            return Results.Ok(new
            {
                total = all.Count,
                hasMore = start > 0,
                messages = all.Skip(start).Take(end - start).Select(Turn),
            });
        });

        chat.MapPost("/{messageId}/feedback", async (string id, string messageId, FeedbackRequest body,
            ClaimsPrincipal user, IChatStore store, ChatService chats) =>
        {
            var (persona, error) = await Load(id, user, store);
            if (error != null) return error;
            if (!Http.IsValidId(messageId)) return Http.Problem(404, "not_found", "Message not found.");

            var rating = body.Rating?.Trim().ToLowerInvariant();
            if (rating is not (null or "up" or "down"))
                return Http.Problem(400, "invalid_rating", "Rating must be \"up\", \"down\" or left out.");
            var edited = body.EditedText?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (rating is null && (edited is null || edited.Count == 0))
                return Http.Problem(400, "empty_feedback", "Send a rating, an edited reply, or both.");

            var turn = await chats.FeedbackAsync(persona!, messageId, rating ?? "edited", edited);
            return turn is null ? Http.Problem(404, "not_found", "Message not found.") : Results.Ok(Turn(turn));
        });

        chat.MapDelete("/", async (string id, ClaimsPrincipal user, IChatStore store, ChatService chats) =>
        {
            var (persona, error) = await Load(id, user, store);
            if (error != null) return error;
            await chats.ClearAsync(persona!);
            return Results.NoContent();
        });
    }

    private static async Task<ChatReply> StreamReply(HttpContext http, ChatPlan plan, IChatModel? model, CancellationToken ct)
    {
        if (model is null)
        {
            var r = await ChatEngine.ReplyAsync(plan, null, MaxReplyLines, ct);
            foreach (var line in r.Lines) await Send(http, "token", new { text = line + "\n" });
            return r;
        }

        var raw = new System.Text.StringBuilder();
        try
        {
            await foreach (var piece in model.StreamAsync(plan.Prompt, ct))
            {
                raw.Append(piece);
                await Send(http, "token", new { text = piece });
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or ModelUnavailableException or JsonException
                                       || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            if (raw.Length == 0)
                foreach (var line in plan.FallbackReply) await Send(http, "token", new { text = line + "\n" });
            return new ChatReply
            {
                Lines = plan.FallbackReply, Source = "fallback", ModelName = model.Name,
                RetrievedCount = plan.Retrieved.Count, Error = ex.GetBaseException().Message,
            };
        }

        var lines = ReplyFormatter.Split(raw.ToString(), plan.PersonaName, MaxReplyLines);
        if (CharacterGuard.IsBroken(raw.ToString()) || lines.Count == 0)
        {
            // Out of character: ask once more with a stricter note (not streamed); "done" carries the result.
            var stricter = new ChatPlan
            {
                Prompt = ChatEngine.WithStricterNote(plan.Prompt), Retrieved = plan.Retrieved,
                FallbackReply = plan.FallbackReply, PersonaName = plan.PersonaName,
            };
            var again = await ChatEngine.ReplyAsync(stricter, model, MaxReplyLines, ct);
            return new ChatReply
            {
                Lines = again.Lines, Source = again.Source, ModelName = model.Name,
                RetrievedCount = plan.Retrieved.Count, Regenerated = true, Error = again.Error,
            };
        }

        return new ChatReply { Lines = lines, Source = "model", ModelName = model.Name, RetrievedCount = plan.Retrieved.Count };
    }

    private static void LogFallback(ILogger logger, ChatReply reply)
    {
        if (reply.Error != null)
            logger.LogWarning("Reply fell back to a real past reply ({Source}, model {Model}): {Error}", reply.Source, reply.ModelName, reply.Error);
    }

    private static async Task<(PersonaRecord? Persona, IResult? Error)> Load(string id, ClaimsPrincipal user, IChatStore store, string? message = null)
    {
        var persona = Http.IsValidId(id) ? await store.GetPersonaAsync(user.UserId(), id) : null;
        if (persona is null) return (null, Http.Problem(404, "not_found", "Persona not found."));
        if (message != null)
        {
            if (string.IsNullOrWhiteSpace(message))
                return (null, Http.Problem(400, "empty_message", "Type a message first."));
            if (message.Length > ChatService.MaxMessageLength)
                return (null, Http.Problem(400, "message_too_long", $"Keep messages under {ChatService.MaxMessageLength} characters."));
        }
        return (persona, null);
    }

    private static object Turn(ChatTurn t) => new
    {
        id = t.Id,
        fromPersona = t.FromPersona,
        lines = t.EditedLines ?? t.Lines,
        originalLines = t.EditedLines != null ? t.Lines : null,
        at = t.At,
        source = t.Source,
        inReplyTo = t.InReplyTo,
        feedback = t.Feedback,
    };

    private static object Meta(ChatReply r) => new
    {
        source = r.Source,
        model = r.ModelName,
        examplesUsed = r.RetrievedCount,
        regenerated = r.Regenerated,
        error = r.Error is null ? null : "The model could not answer, so a real past reply was used.",
    };

    private static async Task Send(HttpContext http, string evt, object data)
    {
        await http.Response.WriteAsync($"event: {evt}\ndata: {JsonSerializer.Serialize(data, SseJson)}\n\n");
        await http.Response.Body.FlushAsync();
    }
}

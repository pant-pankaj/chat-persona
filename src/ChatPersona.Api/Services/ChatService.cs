using System.Collections.Concurrent;
using ChatPersona.Api.Storage;
using ChatPersona.Core.Chat;
using ChatPersona.Core.Training;

namespace ChatPersona.Api.Services;

/// <summary>Holds the configured model, or null when running without one (retrieval-only mode).</summary>
public sealed class ChatModelProvider
{
    public IChatModel? Model { get; }
    public ModelOptions Options { get; }

    public ChatModelProvider(ModelOptions options, IHttpClientFactory httpFactory)
    {
        Options = options;
        Model = options.Provider.Trim().ToLowerInvariant() switch
        {
            "openai" or "llamacpp" or "ollama" => new OpenAiCompatibleModel(httpFactory.CreateClient("model"), options),
            _ => null,
        };
    }
}

/// <summary>Answers chat messages for a persona and records the conversation and feedback.</summary>
public sealed class ChatService
{
    /// <summary>Longest message a user may send.</summary>
    public const int MaxMessageLength = 2000;

    /// <summary>Oldest messages beyond this are dropped from the stored conversation.</summary>
    public const int MaxStoredTurns = 2000;

    private readonly IChatStore _store;
    private readonly ChatModelProvider _models;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _personaLocks = new();

    public ChatService(IChatStore store, ChatModelProvider models)
    {
        _store = store;
        _models = models;
    }

    public IChatModel? Model => _models.Model;

    public sealed record Prepared(ChatTurn UserTurn, ChatPlan Plan, List<ChatTurn> Conversation);

    /// <summary>Saves the user's message and builds the prompt for the reply.</summary>
    public async Task<Prepared> PrepareAsync(PersonaRecord persona, string message)
    {
        var userId = persona.UserId;
        var examples = await _store.GetExamplesAsync(userId, persona.Id);
        var learned = await _store.GetLearnedAsync(userId, persona.Id);

        return await WithPersonaLock(persona.Id, async () =>
        {
            var conversation = await _store.GetConversationAsync(userId, persona.Id);
            var history = conversation.Select(t => new ConversationLine(t.FromPersona, t.Text)).ToList();

            var plan = ChatEngine.Plan(new ChatRequest
            {
                PersonaName = persona.Name,
                UserName = persona.UserName,
                StylePrompt = persona.Prompt,
                ImportedExamples = examples,
                LearnedExamples = learned.Select(l => l.Example).ToList(),
                History = history,
                Message = message,
            });

            var userTurn = new ChatTurn { Id = NewId(), FromPersona = false, Lines = new() { message } };
            conversation.Add(userTurn);
            await _store.SaveConversationAsync(userId, persona.Id, Trim(conversation));
            return new Prepared(userTurn, plan, conversation);
        });
    }

    /// <summary>Stores the persona's reply in the conversation.</summary>
    public Task<ChatTurn> SaveReplyAsync(PersonaRecord persona, ChatTurn userTurn, ChatReply reply) =>
        WithPersonaLock(persona.Id, async () =>
        {
            var conversation = await _store.GetConversationAsync(persona.UserId, persona.Id);
            var turn = new ChatTurn
            {
                Id = NewId(), FromPersona = true, Lines = reply.Lines, Source = reply.Source, InReplyTo = userTurn.Id,
            };
            conversation.Add(turn);
            await _store.SaveConversationAsync(persona.UserId, persona.Id, Trim(conversation));
            return turn;
        });

    /// <summary>
    /// Thumbs up keeps the reply as a good example; an edit keeps the corrected version;
    /// thumbs down removes any example made from it. Examples are used for the very next message.
    /// </summary>
    public Task<ChatTurn?> FeedbackAsync(PersonaRecord persona, string messageId, string rating, List<string>? editedLines) =>
        WithPersonaLock(persona.Id, async () =>
        {
            var conversation = await _store.GetConversationAsync(persona.UserId, persona.Id);
            var turn = conversation.FirstOrDefault(t => t.Id == messageId && t.FromPersona);
            if (turn is null) return null;

            turn.Feedback = rating;
            if (editedLines is { Count: > 0 }) turn.EditedLines = editedLines;

            var learned = await _store.GetLearnedAsync(persona.UserId, persona.Id);
            learned.RemoveAll(l => l.MessageId == messageId);

            var question = conversation.FirstOrDefault(t => t.Id == turn.InReplyTo);
            var keep = rating == "up" || turn.EditedLines != null;
            if (keep && rating != "down" && question != null)
            {
                learned.Add(new LearnedExample
                {
                    MessageId = messageId,
                    Example = new ReplyExample
                    {
                        At = turn.At, Session = -1, Message = question.Text,
                        Reply = (turn.EditedLines ?? turn.Lines).ToList(),
                    },
                });
            }

            await _store.SaveLearnedAsync(persona.UserId, persona.Id, learned);
            await _store.SaveConversationAsync(persona.UserId, persona.Id, conversation);
            return turn;
        });

    public Task ClearAsync(PersonaRecord persona) =>
        WithPersonaLock(persona.Id, () => _store.SaveConversationAsync(persona.UserId, persona.Id, new List<ChatTurn>()));

    private static List<ChatTurn> Trim(List<ChatTurn> turns) =>
        turns.Count > MaxStoredTurns ? turns.Skip(turns.Count - MaxStoredTurns).ToList() : turns;

    private async Task<T> WithPersonaLock<T>(string personaId, Func<Task<T>> action)
    {
        var sem = _personaLocks.GetOrAdd(personaId, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync();
        try { return await action(); }
        finally { sem.Release(); }
    }

    private async Task WithPersonaLock(string personaId, Func<Task> action) =>
        await WithPersonaLock(personaId, async () => { await action(); return true; });

    private static string NewId() => Guid.NewGuid().ToString("N");
}

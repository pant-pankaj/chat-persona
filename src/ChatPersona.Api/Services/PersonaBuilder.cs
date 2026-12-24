using ChatPersona.Api.Storage;
using ChatPersona.Core;
using ChatPersona.Core.Profile;
using ChatPersona.Core.Training;

namespace ChatPersona.Api.Services;

/// <summary>Rebuilds a persona's style profile, prompt and reply examples from its full message history.</summary>
public sealed class PersonaBuilder
{
    private readonly IChatStore _store;

    public PersonaBuilder(IChatStore store) => _store = store;

    public async Task RebuildAsync(PersonaRecord persona, List<ChatMessage> messages)
    {
        var chat = ParseResult.FromMessages(messages);
        var profile = StyleProfiler.Build(chat, persona.Name);
        var examples = ExampleBuilder.Build(chat, persona.Name);

        persona.UserName = chat.Participants.FirstOrDefault(p => p != persona.Name);
        persona.Profile = profile;
        persona.Prompt = profile.ToPromptText();
        persona.MessageCount = chat.Messages.Count;
        persona.ExampleCount = examples.Count;
        persona.FirstMessageAt = chat.FirstMessageAt;
        persona.LastMessageAt = chat.LastMessageAt;
        persona.UpdatedAt = DateTime.UtcNow;

        await _store.SavePersonaMessagesAsync(persona.UserId, persona.Id, chat.Messages);
        await _store.SaveExamplesAsync(persona.UserId, persona.Id, examples);
        await _store.SavePersonaAsync(persona);
    }
}

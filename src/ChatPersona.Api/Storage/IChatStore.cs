using ChatPersona.Core;
using ChatPersona.Core.Training;

namespace ChatPersona.Api.Storage;

/// <summary>
/// Everything the API stores. The current implementation is encrypted files on disk
/// (<see cref="EncryptedFileStore"/>); a database implementation can replace it later
/// without touching the endpoints.
/// </summary>
public interface IChatStore
{
    Task<UserRecord?> FindUserByEmailAsync(string email);
    Task<UserRecord?> GetUserAsync(string userId);

    /// <summary>Returns false if the email is already registered.</summary>
    Task<bool> TryCreateUserAsync(UserRecord user);

    /// <summary>Deletes the user and every import, persona and message they own.</summary>
    Task DeleteUserAsync(string userId);

    Task SaveImportAsync(ImportRecord import, List<ChatMessage>? messages = null);
    Task<ImportRecord?> GetImportAsync(string userId, string importId);
    Task<List<ChatMessage>> GetImportMessagesAsync(string userId, string importId);
    Task<List<ImportRecord>> ListImportsAsync(string userId);
    Task DeleteImportAsync(string userId, string importId);

    Task SavePersonaAsync(PersonaRecord persona);
    Task<PersonaRecord?> GetPersonaAsync(string userId, string personaId);
    Task<List<PersonaRecord>> ListPersonasAsync(string userId);
    Task DeletePersonaAsync(string userId, string personaId);

    Task SavePersonaMessagesAsync(string userId, string personaId, List<ChatMessage> messages);
    Task<List<ChatMessage>> GetPersonaMessagesAsync(string userId, string personaId);
    Task SaveExamplesAsync(string userId, string personaId, List<ReplyExample> examples);
    Task<List<ReplyExample>> GetExamplesAsync(string userId, string personaId);

    Task SaveConversationAsync(string userId, string personaId, List<ChatTurn> turns);
    Task<List<ChatTurn>> GetConversationAsync(string userId, string personaId);
    Task SaveLearnedAsync(string userId, string personaId, List<LearnedExample> learned);
    Task<List<LearnedExample>> GetLearnedAsync(string userId, string personaId);
}

using ChatPersona.Api.Storage;

namespace ChatPersona.Api.Endpoints;

/// <summary>What the API sends back. Kept separate from the stored records.</summary>
internal static class Views
{
    public static object Import(ImportRecord r) => new
    {
        id = r.Id,
        status = r.Status,
        personaId = r.PersonaId,
        fileName = r.FileName,
        format = r.Format.ToString(),
        dateOrder = r.DateOrder.ToString(),
        dateOrderWasGuessed = r.DateOrderWasGuessed,
        firstMessageAt = r.FirstMessageAt,
        lastMessageAt = r.LastMessageAt,
        participants = r.Participants,
        stats = r.Stats,
        newMessages = r.NewMessages,
        duplicatesSkipped = r.DuplicatesSkipped,
        warnings = r.Warnings,
        consentVersion = r.ConsentVersion,
        createdAt = r.CreatedAt,
    };

    public static object PersonaSummary(PersonaRecord p) => new
    {
        id = p.Id,
        name = p.Name,
        messageCount = p.MessageCount,
        exampleCount = p.ExampleCount,
        firstMessageAt = p.FirstMessageAt,
        lastMessageAt = p.LastMessageAt,
        importCount = p.ImportIds.Count,
        warnings = p.Profile?.Warnings ?? new List<string>(),
        updatedAt = p.UpdatedAt,
    };

    public static object PersonaDetail(PersonaRecord p) => new
    {
        id = p.Id,
        name = p.Name,
        messageCount = p.MessageCount,
        exampleCount = p.ExampleCount,
        firstMessageAt = p.FirstMessageAt,
        lastMessageAt = p.LastMessageAt,
        importIds = p.ImportIds,
        profile = p.Profile,
        prompt = p.Prompt,
        createdAt = p.CreatedAt,
        updatedAt = p.UpdatedAt,
    };
}

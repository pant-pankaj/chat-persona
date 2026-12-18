using System.Security.Claims;
using ChatPersona.Api.Services;
using ChatPersona.Api.Storage;
using ChatPersona.Core;

namespace ChatPersona.Api.Endpoints;

public sealed record ChoosePersonaRequest(string Name);

public static class ImportEndpoints
{
    public static void MapImportEndpoints(this IEndpointRouteBuilder app)
    {
        var imports = app.MapGroup("/imports").RequireAuthorization().WithTags("Imports");

        // Step 1: upload a new chat. Returns who is in it so the user can choose who to imitate.
        imports.MapPost("/", async (HttpRequest request, ClaimsPrincipal user, IChatStore store) =>
        {
            var (upload, error) = await Uploads.ReadAsync(request);
            if (error != null) return error;
            var chat = upload!.Chat;

            var record = NewImportRecord(user.UserId(), upload, ImportStatus.AwaitingPersona);
            await store.SaveImportAsync(record, chat.Messages);
            return Results.Created($"/imports/{record.Id}", Views.Import(record));
        }).DisableAntiforgery();

        imports.MapGet("/", async (ClaimsPrincipal user, IChatStore store) =>
            Results.Ok((await store.ListImportsAsync(user.UserId())).Select(Views.Import)));

        imports.MapGet("/{id}", async (string id, ClaimsPrincipal user, IChatStore store) =>
        {
            var record = Http.IsValidId(id) ? await store.GetImportAsync(user.UserId(), id) : null;
            return record is null ? NotFound() : Results.Ok(Views.Import(record));
        });

        // Step 2: choose who the bot imitates. Creates the persona and its style profile.
        imports.MapPost("/{id}/persona", async (string id, ChoosePersonaRequest body, ClaimsPrincipal user,
            IChatStore store, PersonaBuilder builder) =>
        {
            var userId = user.UserId();
            var record = Http.IsValidId(id) ? await store.GetImportAsync(userId, id) : null;
            if (record is null) return NotFound();
            if (record.Status != ImportStatus.AwaitingPersona)
                return Http.Problem(409, "import_used", "This import has already been used.", new { personaId = record.PersonaId });
            if (record.Participants.All(p => p.Name != body.Name))
                return Http.Problem(400, "unknown_persona", $"\"{body.Name}\" is not in this chat.",
                    new { participants = record.Participants.Select(p => p.Name) });

            var messages = await store.GetImportMessagesAsync(userId, id);
            var persona = new PersonaRecord { Id = Http.NewId(), UserId = userId, Name = body.Name, ImportIds = { id } };
            await builder.RebuildAsync(persona, messages);

            // The messages now live with the persona; drop the copy kept on the import.
            record.Status = ImportStatus.PersonaCreated;
            record.PersonaId = persona.Id;
            await store.SaveImportAsync(record, new List<ChatMessage>());

            return Results.Created($"/personas/{persona.Id}", Views.PersonaDetail(persona));
        });

        // Discard an import the user does not want (only before it becomes a persona).
        imports.MapDelete("/{id}", async (string id, ClaimsPrincipal user, IChatStore store) =>
        {
            var userId = user.UserId();
            var record = Http.IsValidId(id) ? await store.GetImportAsync(userId, id) : null;
            if (record is null) return NotFound();
            if (record.Status != ImportStatus.AwaitingPersona)
                return Http.Problem(409, "import_used",
                    "This chat is part of a persona. Delete the persona to remove its messages.", new { personaId = record.PersonaId });
            await store.DeleteImportAsync(userId, id);
            return Results.NoContent();
        });
    }

    internal static ImportRecord NewImportRecord(string userId, UploadedChat upload, string status)
    {
        var chat = upload.Chat;
        return new ImportRecord
        {
            Id = Http.NewId(),
            UserId = userId,
            FileName = upload.FileName,
            Status = status,
            ConsentVersion = Terms.Version,
            ConsentAcceptedAt = upload.ConsentAcceptedAt,
            Format = chat.Format,
            DateOrder = chat.DateOrder,
            DateOrderWasGuessed = chat.DateOrderWasGuessed,
            FirstMessageAt = chat.FirstMessageAt,
            LastMessageAt = chat.LastMessageAt,
            Participants = chat.Participants
                .Select(p => new ParticipantCount { Name = p, Messages = chat.Messages.Count(m => m.Sender == p) })
                .ToList(),
            Stats = chat.Stats,
            Warnings = chat.Warnings,
        };
    }

    private static IResult NotFound() => Http.Problem(404, "not_found", "Import not found.");
}

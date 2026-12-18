using System.Security.Claims;
using ChatPersona.Api.Services;
using ChatPersona.Api.Storage;
using ChatPersona.Core;
using ChatPersona.Core.Import;

namespace ChatPersona.Api.Endpoints;

public static class PersonaEndpoints
{
    public static void MapPersonaEndpoints(this IEndpointRouteBuilder app)
    {
        var personas = app.MapGroup("/personas").RequireAuthorization().WithTags("Personas");

        personas.MapGet("/", async (ClaimsPrincipal user, IChatStore store) =>
            Results.Ok((await store.ListPersonasAsync(user.UserId())).Select(Views.PersonaSummary)));

        personas.MapGet("/{id}", async (string id, ClaimsPrincipal user, IChatStore store) =>
        {
            var p = Http.IsValidId(id) ? await store.GetPersonaAsync(user.UserId(), id) : null;
            return p is null ? NotFound() : Results.Ok(Views.PersonaDetail(p));
        });

        // Real "message -> reply" pairs, paged. Used for checking the data now, retrieval later.
        personas.MapGet("/{id}/examples", async (string id, int? skip, int? take, ClaimsPrincipal user, IChatStore store) =>
        {
            var userId = user.UserId();
            var p = Http.IsValidId(id) ? await store.GetPersonaAsync(userId, id) : null;
            if (p is null) return NotFound();
            var all = await store.GetExamplesAsync(userId, id);
            var s = Math.Max(skip ?? 0, 0);
            var t = Math.Clamp(take ?? 20, 1, 100);
            return Results.Ok(new { total = all.Count, skip = s, take = t, items = all.Skip(s).Take(t) });
        });

        // Re-import: add a newer export of the same chat. Only new messages are added.
        // Optional form fields: confirmRename=true, confirmNoOverlap=true, dateOrder=dmy|mdy|ymd.
        personas.MapPost("/{id}/imports", async (string id, HttpRequest request, ClaimsPrincipal user,
            IChatStore store, PersonaBuilder builder) =>
        {
            var userId = user.UserId();
            var persona = Http.IsValidId(id) ? await store.GetPersonaAsync(userId, id) : null;
            if (persona is null) return NotFound();

            var (upload, error) = await Uploads.ReadAsync(request);
            if (error != null) return error;
            var incoming = upload!.Chat;

            var stored = await store.GetPersonaMessagesAsync(userId, id);
            var merge = ImportMerger.Merge(stored, incoming);

            if (merge.SuggestedRename is { } rename)
            {
                if (!upload.Form.Flag("confirmRename"))
                    return Http.Problem(409, "rename_suggested",
                        $"\"{rename.OldName}\" seems to be saved as \"{rename.NewName}\" in this export. Confirm to treat them as the same person.",
                        new { oldName = rename.OldName, newName = rename.NewName });

                ImportMerger.ApplyRename(incoming.Messages, rename.NewName, rename.OldName);
                incoming = ParseResult.FromMessages(incoming.Messages);
                merge = ImportMerger.Merge(stored, incoming);
            }

            if (!incoming.Participants.Contains(persona.Name))
                return Http.Problem(400, "persona_not_in_chat",
                    $"\"{persona.Name}\" is not in this export. Is it the right chat?",
                    new { participants = incoming.Participants });

            if (stored.Count > 0 && !merge.OverlapFound && !merge.GapDetected && !upload.Form.Flag("confirmNoOverlap"))
                return Http.Problem(409, "no_overlap",
                    "This export shares no messages with the chat already imported. Confirm only if it is the same conversation.");

            var record = ImportEndpoints.NewImportRecord(userId, upload, ImportStatus.Merged);
            record.PersonaId = persona.Id;
            record.NewMessages = merge.NewMessages.Count;
            record.DuplicatesSkipped = merge.DuplicatesSkipped;
            record.Warnings.AddRange(merge.Warnings);

            if (merge.NewMessages.Count > 0)
            {
                persona.ImportIds.Add(record.Id);
                await builder.RebuildAsync(persona, stored.Concat(merge.NewMessages).ToList());
            }
            else
            {
                persona.ImportIds.Add(record.Id);
                await store.SavePersonaAsync(persona);
            }
            await store.SaveImportAsync(record);

            return Results.Ok(new
            {
                summary = merge.Summary,
                newMessages = merge.NewMessages.Count,
                duplicatesSkipped = merge.DuplicatesSkipped,
                gapDetected = merge.GapDetected,
                warnings = merge.Warnings,
                import = Views.Import(record),
                persona = Views.PersonaSummary(persona),
            });
        }).DisableAntiforgery();

        personas.MapDelete("/{id}", async (string id, ClaimsPrincipal user, IChatStore store) =>
        {
            var userId = user.UserId();
            var p = Http.IsValidId(id) ? await store.GetPersonaAsync(userId, id) : null;
            if (p is null) return NotFound();

            await store.DeletePersonaAsync(userId, id);
            foreach (var importId in p.ImportIds)
                await store.DeleteImportAsync(userId, importId);
            return Results.NoContent();
        });
    }

    private static IResult NotFound() => Http.Problem(404, "not_found", "Persona not found.");
}

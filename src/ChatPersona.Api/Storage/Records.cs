using ChatPersona.Core;
using ChatPersona.Core.Profile;

namespace ChatPersona.Api.Storage;

public sealed class UserRecord
{
    public required string Id { get; init; }
    public required string Email { get; init; }
    public required string PasswordHash { get; set; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

public sealed class ParticipantCount
{
    public required string Name { get; init; }
    public required int Messages { get; init; }
}

public static class ImportStatus
{
    /// <summary>Parsed and stored; the user still has to choose who to imitate.</summary>
    public const string AwaitingPersona = "awaiting_persona";

    /// <summary>Used to create a new persona.</summary>
    public const string PersonaCreated = "persona_created";

    /// <summary>Merged into an existing persona as a re-import.</summary>
    public const string Merged = "merged";
}

/// <summary>One uploaded export and what was found in it.</summary>
public sealed class ImportRecord
{
    public required string Id { get; init; }
    public required string UserId { get; init; }
    public string? PersonaId { get; set; }
    public required string FileName { get; init; }
    public required string Status { get; set; }

    public required string ConsentVersion { get; init; }
    public required DateTime ConsentAcceptedAt { get; init; }

    public ExportFormat Format { get; init; }
    public DateOrder DateOrder { get; init; }
    public bool DateOrderWasGuessed { get; init; }
    public DateTime? FirstMessageAt { get; init; }
    public DateTime? LastMessageAt { get; init; }
    public List<ParticipantCount> Participants { get; init; } = new();
    public ParseStats Stats { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    /// <summary>For re-imports: how many messages were new and how many were skipped.</summary>
    public int? NewMessages { get; set; }
    public int? DuplicatesSkipped { get; set; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

/// <summary>A person the bot imitates, built from one or more imports of the same chat.</summary>
public sealed class PersonaRecord
{
    public required string Id { get; init; }
    public required string UserId { get; init; }

    /// <summary>The sender name exactly as it appears in the chat.</summary>
    public required string Name { get; set; }

    public List<string> ImportIds { get; init; } = new();
    public int MessageCount { get; set; }
    public int ExampleCount { get; set; }
    public DateTime? FirstMessageAt { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public StyleProfile? Profile { get; set; }
    public string Prompt { get; set; } = "";
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

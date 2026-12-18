namespace ChatPersona.Core.Import;

public sealed class MergeResult
{
    /// <summary>Messages from the new export that are not stored yet, oldest first.</summary>
    public List<ChatMessage> NewMessages { get; init; } = new();

    public int DuplicatesSkipped { get; init; }

    /// <summary>True when the new export shares at least one message with what is stored.</summary>
    public bool OverlapFound { get; init; }

    /// <summary>True when the new export starts after the stored chat ends, so some messages may be missing.</summary>
    public bool GapDetected { get; init; }

    /// <summary>Names in the new export that were not in the stored chat.</summary>
    public List<string> NewSenders { get; init; } = new();

    /// <summary>Names in the stored chat that do not appear in the new export.</summary>
    public List<string> MissingSenders { get; init; } = new();

    /// <summary>
    /// When exactly one name disappeared and one appeared, the contact was probably renamed.
    /// Ask the user to confirm before applying it.
    /// </summary>
    public (string OldName, string NewName)? SuggestedRename { get; init; }

    public List<string> Warnings { get; init; } = new();

    public string Summary
    {
        get
        {
            if (NewMessages.Count == 0)
                return DuplicatesSkipped > 0
                    ? $"No new messages found. {DuplicatesSkipped:N0} were already imported."
                    : "No new messages found.";
            return $"{NewMessages.Count:N0} new message(s) found, {DuplicatesSkipped:N0} duplicate(s) skipped.";
        }
    }
}

/// <summary>Compares a new export with the messages already stored and keeps only what is new.</summary>
public static class ImportMerger
{
    public static MergeResult Merge(IReadOnlyCollection<ChatMessage> existing, ParseResult incoming)
    {
        var stored = existing.Select(m => m.Fingerprint).ToHashSet(StringComparer.Ordinal);
        var fresh = new List<ChatMessage>();
        var dupes = 0;

        foreach (var m in incoming.Messages)
        {
            if (stored.Contains(m.Fingerprint)) dupes++;
            else fresh.Add(m);
        }

        var storedPeople = People(existing);
        var incomingPeople = People(incoming.Messages);
        var newSenders = incomingPeople.Except(storedPeople).ToList();
        var missing = storedPeople.Except(incomingPeople).ToList();

        var lastStored = existing.Count == 0 ? (DateTime?)null : existing.Max(m => m.Timestamp);
        var gap = existing.Count > 0 && dupes == 0 && incoming.FirstMessageAt > lastStored;

        var warnings = new List<string>();
        if (gap)
            warnings.Add($"The new export starts on {incoming.FirstMessageAt:dd MMM yyyy}, after the stored chat ends on {lastStored:dd MMM yyyy}. Messages in between may be missing.");
        if (existing.Count > 0 && dupes == 0 && !gap)
            warnings.Add("The new export shares no messages with the stored chat. Check that it is the same conversation.");

        (string, string)? rename = newSenders.Count == 1 && missing.Count == 1 ? (missing[0], newSenders[0]) : null;
        if (rename is { } r)
            warnings.Add($"\"{r.Item1}\" may have been renamed to \"{r.Item2}\". Confirm before merging.");

        return new MergeResult
        {
            NewMessages = fresh,
            DuplicatesSkipped = dupes,
            OverlapFound = dupes > 0,
            GapDetected = gap,
            NewSenders = newSenders,
            MissingSenders = missing,
            SuggestedRename = rename,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// Renames a sender (after the user confirms) and recomputes fingerprints so later
    /// re-imports match. Run this on the incoming messages before merging.
    /// </summary>
    public static void ApplyRename(List<ChatMessage> messages, string oldName, string newName)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            var m = messages[i];
            if (m.Sender != oldName) continue;
            messages[i] = new ChatMessage
            {
                Index = m.Index, Timestamp = m.Timestamp, Sender = newName, Text = m.Text,
                Kind = m.Kind, MediaType = m.MediaType, Edited = m.Edited,
            };
        }
        Fingerprinter.Assign(messages);
    }

    private static HashSet<string> People(IEnumerable<ChatMessage> messages) =>
        messages.Where(m => m.Kind != MessageKind.System && m.Sender.Length > 0)
                .Select(m => m.Sender)
                .ToHashSet(StringComparer.Ordinal);
}

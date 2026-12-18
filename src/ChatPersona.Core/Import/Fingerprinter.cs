using System.Security.Cryptography;
using System.Text;
using ChatPersona.Core.Parsing;

namespace ChatPersona.Core.Import;

/// <summary>
/// Gives each message an ID that stays the same when the same chat is exported again,
/// even from a different phone. Used to skip duplicates on re-import.
/// </summary>
public static class Fingerprinter
{
    /// <summary>
    /// The ID is built from the minute (Android exports have no seconds, iPhone ones do),
    /// the sender, the normalised text, and how many identical messages came earlier in
    /// that same minute (so "ok" sent twice in one minute stays two messages).
    /// </summary>
    public static void Assign(IList<ChatMessage> messages)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var m in messages)
        {
            var baseKey = BaseKey(m);
            seen.TryGetValue(baseKey, out var occurrence);
            seen[baseKey] = occurrence + 1;
            m.Fingerprint = Hash($"{baseKey}|{occurrence}");
        }
    }

    private static string BaseKey(ChatMessage m)
    {
        var minute = m.Timestamp.ToString("yyyy-MM-ddTHH:mm");
        var sender = TextCleaner.Normalize(m.Sender);
        var body = m.Kind switch
        {
            // Android says "<Media omitted>" where iPhone says "image omitted", so the media
            // type is left out; otherwise the same photo would count as two messages.
            MessageKind.Media => $"media:{TextCleaner.Normalize(m.Text)}",
            MessageKind.Deleted => "deleted",
            _ => TextCleaner.Normalize(m.Text),
        };
        return $"{minute}|{sender}|{body}";
    }

    private static string Hash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes, 0, 10).ToLowerInvariant(); // 80 bits is plenty per chat
    }
}

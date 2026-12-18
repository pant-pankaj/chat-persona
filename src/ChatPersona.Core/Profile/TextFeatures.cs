using System.Globalization;
using System.Text;

namespace ChatPersona.Core.Profile;

/// <summary>Small text helpers used by the style profiler. No external libraries.</summary>
public static class TextFeatures
{
    /// <summary>Common romanised Hindi words. Any of these in a Latin-script message marks it as Hinglish.</summary>
    public static readonly HashSet<string> HinglishMarkers = new(StringComparer.Ordinal)
    {
        "hai", "hain", "nahi", "nhi", "nahin", "kya", "kyu", "kyun", "kyon", "yaar", "yar", "acha", "accha",
        "achha", "haan", "kar", "karo", "kr", "krna", "karna", "tum", "tu", "mein", "mai", "bhi", "toh",
        "kuch", "kaise", "kaisa", "kaisi", "bas", "abhi", "matlab", "bhai", "theek", "thik", "chal", "chalo",
        "sahi", "mujhe", "tujhe", "aaj", "raha", "rahi", "rahe", "wala", "wali", "hoga", "hogi", "kab",
        "kaha", "kahan", "pata", "bol", "bata", "batao", "mera", "meri", "tera", "teri", "hum", "aap",
        "kal", "ho", "gaya", "gayi", "lekin", "aur", "kyunki", "arre", "arey", "re", "na", "ji",
    };

    /// <summary>Function words left out of "top words" so the list shows the person's own vocabulary.</summary>
    public static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "is", "am", "are", "was", "were", "be", "to", "of", "in", "on", "at", "for",
        "and", "or", "but", "it", "its", "i", "you", "u", "me", "my", "we", "he", "she", "they", "this",
        "that", "with", "so", "do", "did", "have", "has", "had", "not", "no", "if", "then", "there",
        "what", "just", "can", "will", "your", "im", "i'm", "it's", "dont", "don't", "from", "as", "by",
        "hai", "ka", "ki", "ke", "ko", "se", "to", "na", "ho", "hi", "h", "mein", "main", "mai", "ye",
        "yeh", "wo", "woh", "bhi", "toh", "aur", "par", "pe",
    };

    private static readonly string[] LaughForms = { "hahaha", "haha", "hehe", "lol", "lmao", "rofl", "😂", "🤣", "😆" };

    public static List<string> Words(string text)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            var partOfWord = char.IsLetterOrDigit(ch) || ch == '\''
                             || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            if (partOfWord) sb.Append(char.ToLowerInvariant(ch));
            else Flush();
        }
        Flush();
        return words;

        void Flush()
        {
            if (sb.Length == 0) return;
            var w = sb.ToString().Trim('\'');
            if (w.Length > 0) words.Add(w);
            sb.Clear();
        }
    }

    public static bool IsEmoji(Rune r)
    {
        var v = r.Value;
        return v is >= 0x1F300 and <= 0x1FAFF
            or >= 0x1F000 and <= 0x1F2FF
            or >= 0x2600 and <= 0x27BF
            or 0x2B50 or 0x2B55 or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x3030 or 0x303D;
    }

    public static List<string> Emojis(string text)
    {
        var list = new List<string>();
        foreach (var r in text.EnumerateRunes())
            if (IsEmoji(r)) list.Add(r.ToString());
        return list;
    }

    public static bool HasDevanagari(string text)
    {
        foreach (var ch in text)
            if (ch is >= '\u0900' and <= '\u097F') return true;
        return false;
    }

    public static bool HasLatinLetters(string text)
    {
        foreach (var ch in text)
            if (ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z') return true;
        return false;
    }

    public static bool IsAllLowercase(string text)
    {
        var hasLetter = false;
        foreach (var ch in text)
        {
            if (!char.IsLetter(ch)) continue;
            hasLetter = true;
            if (char.IsUpper(ch)) return false;
        }
        return hasLetter;
    }

    /// <summary>Returns the laugh style found in the text ("haha", "lol", "😂"...), or null.</summary>
    public static string? LaughStyle(string text)
    {
        var lower = text.ToLowerInvariant();
        foreach (var form in LaughForms)
            if (lower.Contains(form)) return form == "hahaha" ? "haha" : form;
        return null;
    }
}

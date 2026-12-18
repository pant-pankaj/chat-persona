using System.Text;

namespace ChatPersona.Core.Parsing;

/// <summary>Removes the invisible characters WhatsApp puts into exports.</summary>
public static class TextCleaner
{
    /// <summary>
    /// iPhone exports put U+200E (left-to-right mark) before many lines and U+202F (narrow space)
    /// before AM/PM. Android exports in some languages add U+200F and bidi controls. A BOM can sit
    /// at the very start. All of these break pattern matching, so they are removed or turned into
    /// plain spaces.
    /// </summary>
    public static string CleanLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return "";

        var sb = new StringBuilder(line.Length);
        foreach (var ch in line)
        {
            switch (ch)
            {
                case '\uFEFF': // byte order mark
                case '\u200E': // left-to-right mark
                case '\u200F': // right-to-left mark
                case '\u202A':
                case '\u202B':
                case '\u202C':
                case '\u202D':
                case '\u202E':
                case '\u2066':
                case '\u2067':
                case '\u2068':
                case '\u2069':
                case '\r':
                    break;
                case '\u202F': // narrow no-break space (iPhone, before AM/PM)
                case '\u00A0': // no-break space
                case '\u2007':
                case '\u2009':
                    sb.Append(' ');
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Lower case, single spaces, trimmed. Used for fingerprints and comparisons.</summary>
    public static string Normalize(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var ch in text.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastWasSpace = false;
            }
        }
        return sb.ToString();
    }
}

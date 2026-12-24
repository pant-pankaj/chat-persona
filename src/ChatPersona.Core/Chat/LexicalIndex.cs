using System.Text;
using ChatPersona.Core.Profile;
using ChatPersona.Core.Training;

namespace ChatPersona.Core.Chat;

public sealed class RetrievedExample
{
    public required ReplyExample Example { get; init; }
    public required double Score { get; init; }

    /// <summary>True when the example came from the user's feedback in the app, not from the imported chat.</summary>
    public bool Learned { get; init; }
}

/// <summary>
/// Finds the past exchanges most similar to a new message, so the model can copy how the
/// persona really answered. BM25 keyword ranking: no model or GPU needed, fast on a small server,
/// and it handles Hinglish spelling variety through <see cref="NormalizeToken"/>.
/// An embedding search can be added on top later; this stays as the fallback.
/// </summary>
public sealed class LexicalIndex
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    /// <summary>Feedback-approved examples rank a little higher than imported ones.</summary>
    public const double LearnedBoost = 1.5;

    private readonly List<(ReplyExample Example, bool Learned, Dictionary<string, int> Terms, int Length)> _docs = new();
    private readonly Dictionary<string, int> _docFreq = new(StringComparer.Ordinal);
    private double _avgLength;

    public int Count => _docs.Count;

    public LexicalIndex(IEnumerable<ReplyExample> imported, IEnumerable<ReplyExample>? learned = null)
    {
        foreach (var ex in imported) Add(ex, false);
        foreach (var ex in learned ?? Enumerable.Empty<ReplyExample>()) Add(ex, true);
        _avgLength = _docs.Count == 0 ? 1 : _docs.Average(d => d.Length);
    }

    private void Add(ReplyExample ex, bool learned)
    {
        // The incoming message counts twice: it matters more than the context before it.
        var tokens = Tokenize(ex.Message).Concat(Tokenize(ex.Message)).ToList();
        if (ex.Context.Count > 0) tokens.AddRange(Tokenize(ex.Context[^1]));

        var terms = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in tokens) terms[t] = terms.TryGetValue(t, out var c) ? c + 1 : 1;
        foreach (var t in terms.Keys) _docFreq[t] = _docFreq.TryGetValue(t, out var c) ? c + 1 : 1;
        _docs.Add((ex, learned, terms, Math.Max(tokens.Count, 1)));
    }

    /// <summary>The k best matches for the message, best first. Examples with no shared words are left out.</summary>
    public List<RetrievedExample> Search(string message, int k = 10, string? previousMessage = null)
    {
        var query = Tokenize(message);
        if (previousMessage != null) query.AddRange(Tokenize(previousMessage).Take(10));
        if (query.Count == 0 || _docs.Count == 0) return new();

        var n = _docs.Count;
        var results = new List<RetrievedExample>();
        foreach (var (example, learned, terms, length) in _docs)
        {
            double score = 0;
            foreach (var q in query.Distinct())
            {
                if (!terms.TryGetValue(q, out var tf)) continue;
                var df = _docFreq[q];
                var idf = Math.Log(1 + (n - df + 0.5) / (df + 0.5));
                score += idf * tf * (K1 + 1) / (tf + K1 * (1 - B + B * length / _avgLength));
            }
            if (score <= 0) continue;
            if (learned) score *= LearnedBoost;
            results.Add(new RetrievedExample { Example = example, Score = Math.Round(score, 3), Learned = learned });
        }

        return results.OrderByDescending(r => r.Score).ThenByDescending(r => r.Example.At).Take(k).ToList();
    }

    /// <summary>
    /// A spread of recent examples, used to show the persona's general style when a message
    /// matches nothing (for example "hmm" or a brand-new topic).
    /// </summary>
    public List<ReplyExample> StyleSamples(int count, IReadOnlyCollection<ReplyExample>? exclude = null)
    {
        var pool = _docs.Select(d => d.Example)
            .Where(e => exclude == null || !exclude.Contains(e))
            .OrderByDescending(e => e.At)
            .Take(count * 4)
            .ToList();
        if (pool.Count <= count) return pool;
        var step = (double)pool.Count / count;
        return Enumerable.Range(0, count).Select(i => pool[(int)(i * step)]).ToList();
    }

    public static List<string> Tokenize(string text) =>
        TextFeatures.Words(text).Select(NormalizeToken).Where(t => t.Length > 0).ToList();

    private static readonly Dictionary<string, string> Variants = new(StringComparer.Ordinal)
    {
        ["nhi"] = "nahi", ["nai"] = "nahi", ["nahin"] = "nahi", ["ni"] = "nahi",
        ["kr"] = "kar", ["krna"] = "karna", ["krta"] = "karta", ["krti"] = "karti", ["kro"] = "karo",
        ["hn"] = "han", ["hm"] = "hmm", ["hmmm"] = "hmm",
        ["kya"] = "kya", ["kia"] = "kya", ["kyu"] = "kyun", ["kyon"] = "kyun", ["q"] = "kyun",
        ["thk"] = "thik", ["thek"] = "thik", ["tik"] = "thik", // keys are after squeezing: "theek" -> "thek"
        ["u"] = "you", ["r"] = "are", ["ur"] = "your", ["pls"] = "please", ["plz"] = "please",
        ["thx"] = "thanks", ["ty"] = "thanks", ["msg"] = "message", ["bcz"] = "because", ["coz"] = "because",
    };

    /// <summary>
    /// Folds common spelling variety so "yaaar", "yaar" and "yar" match, as do "achha" and "acha",
    /// "nhi" and "nahi". Repeated letters are squeezed to one; then a small variant table is applied.
    /// </summary>
    public static string NormalizeToken(string token)
    {
        if (token.Length == 0) return token;
        var sb = new StringBuilder(token.Length);
        foreach (var ch in token)
            if (sb.Length == 0 || sb[^1] != ch) sb.Append(ch);
        var squeezed = sb.ToString();
        if (squeezed.StartsWith("ha") && squeezed.Replace("ha", "").Length == 0) return "haha";
        return Variants.TryGetValue(squeezed, out var v) ? v : squeezed;
    }
}

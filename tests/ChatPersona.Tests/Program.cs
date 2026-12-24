using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ChatPersona.Core;
using ChatPersona.Core.Import;
using ChatPersona.Core.Parsing;
using ChatPersona.Core.Profile;
using ChatPersona.Core.Training;

// A small dependency-free test runner. Swap for xUnit once NuGet is available; each test
// is a plain method, so moving them over is copy and paste plus [Fact].

Console.OutputEncoding = Encoding.UTF8;
var tests = new (string Name, Action Run)[]
{
    ("Android 12h export parses with day-first dates", Tests.Android12h),
    ("Android multi-line, media, deleted, edited and system lines", Tests.AndroidMessageKinds),
    ("iPhone export with BOM, LRM, narrow spaces and CRLF", Tests.IPhone),
    ("Month-first dates detected from 12/25", Tests.MonthFirst),
    ("Ambiguous dates fall back and warn; forced order works", Tests.Ambiguous),
    ("12am/12pm, Hindi AM/PM and dotted dates", Tests.TimeEdgeCases),
    ("iPhone group: group name is not a person; call notices vs real text", Tests.IPhoneGroup),
    ("Non-WhatsApp and empty files are rejected", Tests.Rejects),
    ("Zip exports: chat text read, media ignored, bad zips rejected", Tests.Zip),
    ("Fingerprints are stable and keep same-minute repeats apart", Tests.Fingerprints),
    ("Re-import adds only new messages", Tests.Reimport),
    ("Same chat exported from Android and iPhone matches", Tests.CrossDevice),
    ("Export after a gap is flagged", Tests.Gap),
    ("Renamed contact is detected and fixed", Tests.Rename),
    ("Style profile captures Hinglish, lowercase, emoji, bursts", Tests.Profile),
    ("Reply examples and fine-tune JSONL", Tests.Examples),
    ("Hinglish spelling variants match each other", ChatTests.Normalize),
    ("Retrieval finds the most similar past exchange", ChatTests.Retrieval),
    ("Prompt has style, examples, memories and history", ChatTests.Prompt),
    ("Model output is cleaned into chat messages", ChatTests.Formatter),
    ("Out-of-character replies are detected", ChatTests.Guard),
    ("No model: replies with the closest real reply", ChatTests.NoModel),
    ("Broken character is regenerated; failures fall back", ChatTests.ModelBehaviour),
};

int passed = 0, failed = 0;
foreach (var (name, run) in tests)
{
    try
    {
        run();
        passed++;
        Console.WriteLine($"  PASS  {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.WriteLine($"  FAIL  {name}\n        {ex.GetType().Name}: {ex.Message}");
    }
}
Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static class Tests
{
    static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "Samples", name);
    static ParseResult Load(string name, ParseOptions? o = null) => new WhatsAppParser(o).Parse(ExportReader.ReadFile(Sample(name)));
    static ParseResult ParseText(string text, ParseOptions? o = null) => new WhatsAppParser(o).Parse(text);

    public static void Android12h()
    {
        var c = Load("android_12h_dmy.txt");
        Assert.Equal(ExportFormat.Android, c.Format);
        Assert.Equal(DateOrder.DayMonthYear, c.DateOrder);
        Assert.False(c.DateOrderWasGuessed, "date order should be proven by day 23");
        Assert.SetEqual(new[] { "Priya", "Rahul" }, c.Participants);
        var first = c.Messages.First(m => m.Sender == "Rahul");
        Assert.Equal(new DateTime(2024, 11, 23, 21, 2, 0), first.Timestamp);
        Assert.Equal("hey kya kar rahi hai", first.Text);
        Assert.Equal(0, c.Stats.UnparsedLines);
    }

    public static void AndroidMessageKinds()
    {
        var c = Load("android_12h_dmy.txt");
        var multi = c.Messages.Single(m => m.Text.StartsWith("office ka kaam"));
        Assert.Equal(3, multi.Text.Split('\n').Length);
        Assert.Equal(2, c.Stats.MediaMessages);
        Assert.True(c.Messages.Any(m => m.MediaType == "photo"), "IMG-...jpg (file attached) should be a photo");
        Assert.Equal(1, c.Stats.DeletedMessages);
        Assert.Equal(2, c.Stats.SystemMessages); // encryption notice + missed call
        var edited = c.Messages.Single(m => m.Edited);
        Assert.Equal("konsi dekhni hai", edited.Text);
    }

    public static void IPhone()
    {
        var c = Load("iphone.txt");
        Assert.Equal(ExportFormat.IPhone, c.Format);
        Assert.SetEqual(new[] { "Priya", "Rahul" }, c.Participants);
        var first = c.Messages.First(m => m.Sender == "Rahul");
        Assert.Equal(new DateTime(2024, 11, 23, 21, 2, 14), first.Timestamp);
        Assert.True(c.Messages.Any(m => m.MediaType == "photo"), "image omitted -> photo");
        Assert.True(c.Messages.Any(m => m.MediaType == "voice note"), "<attached: ...AUDIO...> -> voice note");
        Assert.Equal(1, c.Stats.DeletedMessages);
        Assert.Equal(2, c.Stats.SystemMessages);
        Assert.True(c.Messages.All(m => !m.Text.Contains('\u200E') && !m.Text.Contains('\r')), "invisible characters removed");
        var multi = c.Messages.Single(m => m.Text.StartsWith("office ka kaam"));
        Assert.Equal(3, multi.Text.Split('\n').Length);
    }

    public static void MonthFirst()
    {
        var c = Load("android_24h_mdy.txt");
        Assert.Equal(DateOrder.MonthDayYear, c.DateOrder);
        Assert.Equal(new DateTime(2023, 12, 25, 9, 0, 0), c.Messages[2].Timestamp);
    }

    public static void Ambiguous()
    {
        var c = Load("ambiguous.txt");
        Assert.True(c.DateOrderWasGuessed, "should be flagged as guessed");
        Assert.Equal(DateOrder.DayMonthYear, c.DateOrder);
        Assert.Equal(new DateTime(2024, 6, 5, 10, 0, 0), c.Messages[0].Timestamp);
        Assert.True(c.Warnings.Any(w => w.Contains("day or the month")), "warning expected");

        var forced = Load("ambiguous.txt", new ParseOptions { ForceDateOrder = DateOrder.MonthDayYear });
        Assert.Equal(new DateTime(2024, 5, 6, 10, 0, 0), forced.Messages[0].Timestamp);
    }

    public static void TimeEdgeCases()
    {
        var c = ParseText("23/11/2024, 12:30 am - A: night\n23/11/2024, 12:05 pm - B: noon\n23/11/2024, 9:02 अपराह्न - A: hindi\n23.11.24, 21:02 - B: dots");
        Assert.Equal(new DateTime(2024, 11, 23, 0, 30, 0), c.Messages[0].Timestamp);
        Assert.Equal(new DateTime(2024, 11, 23, 12, 5, 0), c.Messages[1].Timestamp);
        Assert.Equal(new DateTime(2024, 11, 23, 21, 2, 0), c.Messages[2].Timestamp);
        Assert.Equal(new DateTime(2024, 11, 23, 21, 2, 0), c.Messages[3].Timestamp);
    }

    public static void IPhoneGroup()
    {
        var c = Load("iphone_group.txt");
        Assert.SetEqual(new[] { "Rahul", "Priya", "Aman" }, c.Participants);
        Assert.True(c.IsGroupChat, "group chat");
        Assert.True(c.Warnings.Any(w => w.Contains("group chat")), "group warning");
        var call = c.Messages.Single(m => m.Text.StartsWith("voice call kar"));
        Assert.Equal(MessageKind.Text, call.Kind);
    }

    public static void Rejects()
    {
        Assert.Throws("not_whatsapp", () => Load("not_whatsapp.txt"));
        Assert.Throws("empty_file", () => ParseText("   \n "));
    }

    public static void Zip()
    {
        var chat = File.ReadAllBytes(Sample("iphone.txt"));
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var e = zip.CreateEntry("00000042-PHOTO-2024-11-24.jpg").Open()) e.Write(new byte[5000]);
            using (var e = zip.CreateEntry("_chat.txt").Open()) e.Write(chat);
        }
        ms.Position = 0;
        var c = new WhatsAppParser().Parse(ExportReader.Read(ms, "WhatsApp Chat - Priya.zip"));
        Assert.Equal(ExportFormat.IPhone, c.Format);

        Assert.Throws("bad_zip", () => ExportReader.Read(new MemoryStream(Encoding.ASCII.GetBytes("PK this is not really a zip")), "x.zip"));

        using var empty = new MemoryStream();
        using (var zip = new ZipArchive(empty, ZipArchiveMode.Create, leaveOpen: true))
            using (var e = zip.CreateEntry("photo.jpg").Open()) e.Write(new byte[10]);
        empty.Position = 0;
        Assert.Throws("no_chat_in_zip", () => ExportReader.Read(empty, "x.zip"));
    }

    public static void Fingerprints()
    {
        var a = Load("android_12h_dmy.txt");
        var b = Load("android_12h_dmy.txt");
        Assert.True(a.Messages.Select(m => m.Fingerprint).SequenceEqual(b.Messages.Select(m => m.Fingerprint)), "same file, same fingerprints");
        Assert.Equal(a.Messages.Count, a.Messages.Select(m => m.Fingerprint).Distinct().Count());
        var oks = a.Messages.Where(m => m.Text == "ok").ToList();
        Assert.Equal(2, oks.Count);
        Assert.True(oks[0].Fingerprint != oks[1].Fingerprint, "two 'ok' in one minute stay two messages");
    }

    public static void Reimport()
    {
        var stored = Load("android_12h_dmy.txt");
        var r = ImportMerger.Merge(stored.Messages, Load("android_reimport.txt"));
        Assert.Equal(3, r.NewMessages.Count);
        Assert.Equal(6, r.DuplicatesSkipped);
        Assert.True(r.OverlapFound && !r.GapDetected, "overlap, no gap");
        Assert.Equal("movie mast thi", r.NewMessages[0].Text);
        Assert.Equal("3 new message(s) found, 6 duplicate(s) skipped.", r.Summary);

        var again = ImportMerger.Merge(stored.Messages, Load("android_12h_dmy.txt"));
        Assert.Equal(0, again.NewMessages.Count);
        Assert.True(again.Summary.StartsWith("No new messages"), again.Summary);
    }

    public static void CrossDevice()
    {
        var android = Load("android_12h_dmy.txt");
        var iphone = Load("iphone.txt");
        var r = ImportMerger.Merge(android.Messages, iphone);
        // Only the messages that exist in the iPhone file alone should be new:
        // the voice note and the "Tap to call back" call notice (it has different wording).
        Assert.True(r.DuplicatesSkipped >= 30, $"expected 30+ matches, got {r.DuplicatesSkipped}");
        Assert.True(r.NewMessages.Count <= 3, $"expected at most 3 new, got {r.NewMessages.Count}: {string.Join(" | ", r.NewMessages)}");
    }

    public static void Gap()
    {
        var r = ImportMerger.Merge(Load("android_12h_dmy.txt").Messages, Load("android_gap.txt"));
        Assert.True(r.GapDetected, "gap expected");
        Assert.Equal(2, r.NewMessages.Count);
        Assert.True(r.Warnings.Any(w => w.Contains("may be missing")), "gap warning");
    }

    public static void Rename()
    {
        var stored = Load("android_12h_dmy.txt");
        var incoming = Load("android_renamed.txt");
        var r = ImportMerger.Merge(stored.Messages, incoming);
        Assert.True(r.SuggestedRename is { OldName: "Priya", NewName: "Priya 🌸" }, "rename suggestion");

        ImportMerger.ApplyRename(incoming.Messages, "Priya 🌸", "Priya");
        var after = ImportMerger.Merge(stored.Messages, incoming);
        Assert.Equal(0, after.NewMessages.Count);
    }

    public static void Profile()
    {
        var c = Load("android_12h_dmy.txt");
        var p = StyleProfiler.Build(c, "Priya");
        Assert.True(p.HinglishShare > 0.4, $"Hinglish share {p.HinglishShare}");
        Assert.True(p.LowercaseShare > 0.9, $"lowercase share {p.LowercaseShare}");
        Assert.Equal("😂", p.TopEmojis[0].Value);
        Assert.True(p.AvgMessagesPerTurn > 1.5, $"burst {p.AvgMessagesPerTurn}");
        Assert.True(p.Warnings.Any(w => w.Contains("less accurate")), "small-chat warning");
        Assert.True(p.TopWords.Any(x => x.Value == "yaar" && x.Count == 3), "word 'yaar' used 3 times by Priya");
        Assert.True(p.TopPhrases.All(x => x.Count >= 3), "phrases need 3+ uses");
        var prompt = p.ToPromptText();
        Assert.True(prompt.Contains("Hinglish") && prompt.Contains("lowercase") && prompt.Contains("You are Priya"), prompt);
        Assert.Throws("unknown_persona", () => StyleProfiler.Build(c, "Someone"));
    }

    public static void Examples()
    {
        var c = Load("android_12h_dmy.txt");
        var ex = ExampleBuilder.Build(c, "Priya");
        Assert.True(ex.Count >= 8, $"examples {ex.Count}");
        Assert.Equal("hey kya kar rahi hai", ex[0].Message);
        Assert.Equal("kuch nahi yaar", ex[0].Reply[0]);
        Assert.True(ex.All(e => e.Reply.Count > 0), "every example has a reply");

        var sw = new StringWriter();
        ExampleBuilder.WriteFineTuneJsonl(ex, "You are Priya.", sw);
        var lines = sw.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(ex.Count, lines.Length);
        using var doc = JsonDocument.Parse(lines[0]);
        var msgs = doc.RootElement.GetProperty("messages");
        Assert.Equal("assistant", msgs[2].GetProperty("role").GetString()!);
        Assert.True(msgs[2].GetProperty("content").GetString()!.Contains("bas netflix 😂"), "burst kept together");
    }
}

static class Assert
{
    public static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"expected <{expected}> but got <{actual}>");
    }

    public static void True(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    public static void False(bool condition, string message) => True(!condition, message);

    public static void SetEqual(IEnumerable<string> expected, IEnumerable<string> actual)
    {
        var e = expected.OrderBy(x => x, StringComparer.Ordinal).ToList();
        var a = actual.OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (!e.SequenceEqual(a)) throw new Exception($"expected [{string.Join(", ", e)}] but got [{string.Join(", ", a)}]");
    }

    public static void Throws(string code, Action action)
    {
        try { action(); }
        catch (ChatImportException ex) when (ex.Code == code) { return; }
        catch (ChatImportException ex) { throw new Exception($"expected error '{code}' but got '{ex.Code}'"); }
        throw new Exception($"expected error '{code}' but nothing was thrown");
    }
}

static class ChatTests
{
    static ParseResult Chat() => new WhatsAppParser().Parse(ExportReader.ReadFile(Path.Combine(AppContext.BaseDirectory, "Samples", "android_12h_dmy.txt")));

    public static void Normalize()
    {
        var n = ChatPersona.Core.Chat.LexicalIndex.NormalizeToken;
        Assert.Equal(n("yaar"), n("yaaar"));
        Assert.Equal(n("achha"), n("accha"));
        Assert.Equal("nahi", n("nhi"));
        Assert.Equal("haha", n("hahahaha"));
        Assert.Equal("thik", n("theek"));
    }

    public static void Retrieval()
    {
        var ex = ExampleBuilder.Build(Chat(), "Priya");
        var index = new ChatPersona.Core.Chat.LexicalIndex(ex);
        var hits = index.Search("kya kar rahi ho abhi");
        Assert.True(hits.Count > 0, "should find matches");
        Assert.Equal("hey kya kar rahi hai", hits[0].Example.Message);

        var learned = new ReplyExample { At = DateTime.Now, Session = 99, Message = "kya kar rahi ho", Reply = new() { "padhai yaar 😭" } };
        var withLearned = new ChatPersona.Core.Chat.LexicalIndex(ex, new[] { learned });
        var top = withLearned.Search("kya kar rahi ho")[0];
        Assert.True(top.Learned, "an approved reply from the app should rank first for the same message");

        Assert.Equal(0, index.Search("quantum physics exam").Count);
        Assert.True(index.StyleSamples(3).Count == 3, "style samples");
    }

    public static void Prompt()
    {
        var ex = ExampleBuilder.Build(Chat(), "Priya");
        var p = ChatPersona.Core.Chat.PromptBuilder.Build("Priya", "Rahul", "You are Priya.", ex.Take(3).ToList(),
            new[] { "Rahul has an exam on Monday" },
            new[] { new ChatPersona.Core.Chat.ConversationLine(false, "hi"), new ChatPersona.Core.Chat.ConversationLine(true, "hii") },
            "kya chal raha");
        Assert.Equal("system", p[0].Role);
        Assert.True(p[0].Content.Contains("You are Priya.") && p[0].Content.Contains("Rahul: hey kya kar rahi hai")
                    && p[0].Content.Contains("exam on Monday") && p[0].Content.Contains("texting with Rahul"), p[0].Content);
        Assert.Equal("user", p[1].Role);
        Assert.Equal("assistant", p[2].Role);
        Assert.Equal("kya chal raha", p[^1].Content);

        // Two user messages in a row are merged (some chat templates reject them).
        var q = ChatPersona.Core.Chat.PromptBuilder.Build("Priya", null, "x", ex.Take(1).ToList(), Array.Empty<string>(),
            new[] { new ChatPersona.Core.Chat.ConversationLine(false, "hello") }, "anyone?");
        Assert.Equal(2, q.Count);
        Assert.Equal("hello\nanyone?", q[1].Content);
    }

    public static void Formatter()
    {
        var f = ChatPersona.Core.Chat.ReplyFormatter.Split;
        Assert.True(f("<think>she is casual</think>\nPriya: kuch nahi yaar\n\"bas netflix 😂\"", "Priya", 4)
            .SequenceEqual(new[] { "kuch nahi yaar", "bas netflix 😂" }), "prefix, quotes and think block removed");
        Assert.Equal(3, f("haha / pagal / tu bata", "Priya", 4).Count);
        Assert.Equal(2, f("a\nb\nc\nd\ne", "Priya", 2).Count);
        Assert.Equal(0, f("   ", "Priya", 4).Count);
    }

    public static void Guard()
    {
        Assert.True(ChatPersona.Core.Chat.CharacterGuard.IsBroken("As an AI, I don't have plans"), "AI mention");
        Assert.True(ChatPersona.Core.Chat.CharacterGuard.IsBroken("I'm sorry but I can't assist with that"), "refusal");
        Assert.False(ChatPersona.Core.Chat.CharacterGuard.IsBroken("haha pagal 😂 kal chalein?"), "normal reply");
    }

    public static void NoModel()
    {
        var plan = Plan("kya kar rahi ho");
        var reply = ChatPersona.Core.Chat.ChatEngine.ReplyAsync(plan, null).Result;
        Assert.Equal("retrieval", reply.Source);
        Assert.Equal("kuch nahi yaar", reply.Lines[0]);
    }

    public static void ModelBehaviour()
    {
        var plan = Plan("kya kar rahi ho");

        var good = new FakeModel("kuch khaas nahi\ntu bata 😂");
        var r1 = ChatPersona.Core.Chat.ChatEngine.ReplyAsync(plan, good).Result;
        Assert.Equal("model", r1.Source);
        Assert.Equal(2, r1.Lines.Count);
        Assert.False(r1.Regenerated, "no regeneration needed");

        var flaky = new FakeModel("As an AI I can't say", "arre kuch nahi yaar");
        var r2 = ChatPersona.Core.Chat.ChatEngine.ReplyAsync(plan, flaky).Result;
        Assert.True(r2.Regenerated && r2.Lines[0] == "arre kuch nahi yaar", "regenerated in character");
        Assert.True(flaky.LastPrompt![0].Content.Contains("Never mention being an AI"), "stricter note added");

        var stubborn = new FakeModel("As an AI language model...", "As an AI language model...");
        var r3 = ChatPersona.Core.Chat.ChatEngine.ReplyAsync(plan, stubborn).Result;
        Assert.Equal("fallback", r3.Source);
        Assert.Equal("kuch nahi yaar", r3.Lines[0]);

        var down = new FakeModel(fail: true);
        var r4 = ChatPersona.Core.Chat.ChatEngine.ReplyAsync(plan, down).Result;
        Assert.True(r4.Source == "fallback" && r4.Error != null, "server down falls back to a real reply");
    }

    static ChatPersona.Core.Chat.ChatPlan Plan(string message)
    {
        var chat = Chat();
        return ChatPersona.Core.Chat.ChatEngine.Plan(new ChatPersona.Core.Chat.ChatRequest
        {
            PersonaName = "Priya",
            UserName = "Rahul",
            StylePrompt = StyleProfiler.Build(chat, "Priya").ToPromptText(),
            ImportedExamples = ExampleBuilder.Build(chat, "Priya"),
            Message = message,
        });
    }

    sealed class FakeModel : ChatPersona.Core.Chat.IChatModel
    {
        private readonly Queue<string> _answers;
        private readonly bool _fail;
        public IReadOnlyList<ChatPersona.Core.Chat.PromptMessage>? LastPrompt;
        public FakeModel(params string[] answers) { _answers = new Queue<string>(answers); }
        public FakeModel(bool fail) { _answers = new(); _fail = fail; }
        public string Name => "fake";

        public Task<string> CompleteAsync(IReadOnlyList<ChatPersona.Core.Chat.PromptMessage> prompt, CancellationToken ct = default)
        {
            LastPrompt = prompt;
            if (_fail) throw new HttpRequestException("connection refused");
            return Task.FromResult(_answers.Dequeue());
        }

        public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<ChatPersona.Core.Chat.PromptMessage> prompt,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return await CompleteAsync(prompt, ct);
        }
    }
}

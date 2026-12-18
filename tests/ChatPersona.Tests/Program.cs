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

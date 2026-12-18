using System.Text;
using System.Text.Json;
using ChatPersona.Core;
using ChatPersona.Core.Import;
using ChatPersona.Core.Parsing;
using ChatPersona.Core.Profile;
using ChatPersona.Core.Training;

Console.OutputEncoding = Encoding.UTF8;

if (args.Length < 2 || args[0] is "-h" or "--help")
{
    PrintHelp();
    return 1;
}

try
{
    var command = args[0];
    var options = ParseOptionsFrom(args);
    switch (command)
    {
        case "parse":
            return Parse(args[1], options);
        case "profile":
            return Profile(args[1], Arg(args, "--persona"), Arg(args, "--out") ?? "out", options);
        case "merge":
            if (args.Length < 3) { PrintHelp(); return 1; }
            return Merge(args[1], args[2], options);
        default:
            PrintHelp();
            return 1;
    }
}
catch (ChatImportException ex)
{
    Console.Error.WriteLine($"Import failed ({ex.Code}): {ex.Message}");
    return 2;
}

static int Parse(string path, ParseOptions options)
{
    var chat = Load(path, options);
    Console.WriteLine($"Format:       {chat.Format}");
    Console.WriteLine($"Date order:   {chat.DateOrder}{(chat.DateOrderWasGuessed ? " (guessed)" : "")}");
    Console.WriteLine($"Period:       {chat.FirstMessageAt:dd MMM yyyy} to {chat.LastMessageAt:dd MMM yyyy}");
    Console.WriteLine($"Messages:     {chat.Stats.Messages:N0} (text {chat.Stats.TextMessages:N0}, media {chat.Stats.MediaMessages:N0}, deleted {chat.Stats.DeletedMessages:N0}, system {chat.Stats.SystemMessages:N0})");
    Console.WriteLine("Participants:");
    foreach (var p in chat.Participants)
        Console.WriteLine($"  {p,-24} {chat.Messages.Count(m => m.Sender == p),6:N0} messages");
    PrintWarnings(chat.Warnings);
    return 0;
}

static int Profile(string path, string? persona, string outDir, ParseOptions options)
{
    var chat = Load(path, options);
    if (persona is null)
    {
        Console.Error.WriteLine("Choose who the bot should imitate with --persona \"Name\". People in this chat:");
        foreach (var p in chat.Participants) Console.Error.WriteLine($"  {p}");
        return 1;
    }

    var profile = StyleProfiler.Build(chat, persona);
    var examples = ExampleBuilder.Build(chat, persona);
    var prompt = profile.ToPromptText();

    Directory.CreateDirectory(outDir);
    var json = new JsonSerializerOptions
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    File.WriteAllText(Path.Combine(outDir, "profile.json"), JsonSerializer.Serialize(profile, json));
    File.WriteAllText(Path.Combine(outDir, "prompt.txt"), prompt);
    File.WriteAllText(Path.Combine(outDir, "examples.json"), JsonSerializer.Serialize(examples, json));
    using (var w = new StreamWriter(Path.Combine(outDir, "finetune.jsonl"), false, new UTF8Encoding(false)))
        ExampleBuilder.WriteFineTuneJsonl(examples, prompt, w);

    Console.WriteLine($"Persona:            {profile.Persona}");
    Console.WriteLine($"Text messages:      {profile.TextMessages:N0} in {profile.Turns:N0} replies");
    Console.WriteLine($"Avg words/message:  {profile.AvgWordsPerMessage}");
    Console.WriteLine($"Messages per reply: {profile.AvgMessagesPerTurn}");
    Console.WriteLine($"Hinglish:           {profile.HinglishShare:P0}   lowercase: {profile.LowercaseShare:P0}   emoji/msg: {profile.EmojiPerMessage}");
    Console.WriteLine($"Top emoji:          {string.Join(" ", profile.TopEmojis.Take(5).Select(e => e.Value))}");
    Console.WriteLine($"Top phrases:        {string.Join(", ", profile.TopPhrases.Take(5).Select(p => p.Value))}");
    Console.WriteLine($"Usual reply time:   {(profile.MedianReplyMinutes is { } m ? $"{m} min" : "n/a")}");
    Console.WriteLine($"Reply examples:     {examples.Count:N0}");
    Console.WriteLine();
    Console.WriteLine("--- System prompt ---");
    Console.WriteLine(prompt);
    Console.WriteLine();
    Console.WriteLine($"Wrote profile.json, prompt.txt, examples.json, finetune.jsonl to {Path.GetFullPath(outDir)}");
    PrintWarnings(profile.Warnings.Concat(chat.Warnings));
    return 0;
}

static int Merge(string oldPath, string newPath, ParseOptions options)
{
    var oldChat = Load(oldPath, options);
    var newChat = Load(newPath, options);
    var result = ImportMerger.Merge(oldChat.Messages, newChat);
    Console.WriteLine(result.Summary);
    if (result.NewMessages.Count > 0)
        Console.WriteLine($"New messages run from {result.NewMessages[0].Timestamp:dd MMM yyyy HH:mm} to {result.NewMessages[^1].Timestamp:dd MMM yyyy HH:mm}.");
    PrintWarnings(result.Warnings);
    return 0;
}

static ParseResult Load(string path, ParseOptions options) =>
    new WhatsAppParser(options).Parse(ExportReader.ReadFile(path));

static ParseOptions ParseOptionsFrom(string[] args) => Arg(args, "--date-order")?.ToLowerInvariant() switch
{
    "dmy" => new ParseOptions { ForceDateOrder = DateOrder.DayMonthYear },
    "mdy" => new ParseOptions { ForceDateOrder = DateOrder.MonthDayYear },
    "ymd" => new ParseOptions { ForceDateOrder = DateOrder.YearMonthDay },
    _ => new ParseOptions(),
};

static string? Arg(string[] args, string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static void PrintWarnings(IEnumerable<string> warnings)
{
    foreach (var w in warnings) Console.WriteLine($"Note: {w}");
}

static void PrintHelp()
{
    Console.WriteLine("""
        ChatPersona CLI - try the WhatsApp import on a real export

          chatpersona parse   <chat.txt|chat.zip> [--date-order dmy|mdy|ymd]
          chatpersona profile <chat.txt|chat.zip> --persona "Name" [--out folder]
          chatpersona merge   <old-export> <new-export>
        """);
}

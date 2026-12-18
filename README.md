# ChatPersona

Imports a WhatsApp chat export, learns how one person texts, and prepares everything the chat model needs to reply in their style.

This is **step 1 of the build plan**: the import pipeline. The API, model and app come next and are built on top of this library.

## What's here

```
src/ChatPersona.Core     The library (no external packages, .NET 8 only)
  Parsing/               WhatsApp export reader and parser
  Import/                Fingerprints and re-import merging
  Profile/               Turns (message bursts) and the style profile
  Training/              Reply examples for retrieval and fine-tuning
src/ChatPersona.Cli      Command-line tool to try it on a real export
tests/ChatPersona.Tests  16 tests and 9 sample exports
docs/oracle-setup.md     Setting up the free Oracle server
```

## What the import handles

| Case | Handled |
| --- | --- |
| Android and iPhone formats | Detected automatically from the first 200 lines |
| Day-first vs month-first dates | Proven from any date with a value over 12; otherwise assumed day-first and flagged |
| 12h and 24h clocks, `am`/`pm`, `a.m.`, Hindi `पूर्वाह्न`/`अपराह्न` | Yes |
| Dates with `/`, `.` or `-`, 2 or 4 digit years | Yes |
| Invisible characters (BOM, U+200E, U+202F) and Windows line endings | Removed |
| Multi-line messages | Joined back into one message |
| Media placeholders (both formats) | Marked as media with a type: photo, video, voice note, sticker, document, location |
| Deleted messages, "edited" marker, call notices, encryption and group notices | Classified and kept out of training data |
| iPhone group exports (group name used as sender) | Group name is not treated as a person |
| `.zip` exports with media | Only the chat text is read; limit 200 MB |
| Re-import of a newer export | Only new messages added; duplicates skipped; gaps and renamed contacts flagged |
| Same chat exported from Android and from iPhone | Recognised as the same messages |
| Wrong or empty files | Rejected with a clear message and an error code |

## Try it

You need the .NET 8 SDK.

```bash
dotnet build
dotnet run --project tests/ChatPersona.Tests          # run the tests

# Try a real export (a .txt or the .zip from WhatsApp)
dotnet run --project src/ChatPersona.Cli -- parse "WhatsApp Chat with Priya.zip"
dotnet run --project src/ChatPersona.Cli -- profile "WhatsApp Chat with Priya.zip" --persona "Priya" --out out
dotnet run --project src/ChatPersona.Cli -- merge old-export.txt new-export.txt
```

`profile` writes four files to the output folder:

| File | What it is | Used by |
| --- | --- | --- |
| `profile.json` | Measured style: message length, bursts, Hinglish share, emoji, phrases, reply time, active hours | Shown in the app; rebuilt after each import |
| `prompt.txt` | The style as plain instructions | The chat model's system prompt |
| `examples.json` | Every real "message → reply" pair with a little context | Stored as vectors and retrieved for each new message |
| `finetune.jsonl` | The same pairs in chat format | LoRA fine-tuning on Colab or Kaggle (phase 2) |

## Using the library

```csharp
var text    = ExportReader.ReadFile(path);                 // .txt or .zip
var chat    = new WhatsAppParser().Parse(text);            // throws ChatImportException with a Code
var profile = StyleProfiler.Build(chat, "Priya");
var prompt  = profile.ToPromptText();
var examples = ExampleBuilder.Build(chat, "Priya");

// Re-import
var result = ImportMerger.Merge(storedMessages, new WhatsAppParser().Parse(newText));
Console.WriteLine(result.Summary);   // "418 new message(s) found, 1,203 duplicate(s) skipped."
```

Error codes from `ChatImportException.Code`: `empty_file`, `not_whatsapp`, `no_messages`, `too_large`, `bad_zip`, `no_chat_in_zip`, `not_text`, `file_missing`, `unknown_persona`.

## Notes

- **Tests** use a small built-in runner so they need no packages. To move to xUnit, add the xUnit packages and mark each method in `Tests` with `[Fact]`.
- **Time zones:** timestamps are kept exactly as the phone wrote them. Fingerprints use the minute, because Android exports have no seconds.
- **Test with real exports before building further.** Export 3 to 5 real chats from different phones, run `parse`, and check that nothing shows up under "lines could not be read".

## Next steps

1. Run `parse` on real exports from Android and iPhone and fix anything they reveal.
2. Set up the Oracle server (`docs/oracle-setup.md`) and test a model's reply speed on it.
3. Add the ASP.NET Core API with SQLite: `POST /imports` using this library, then the chat endpoint.

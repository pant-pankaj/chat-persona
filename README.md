# ChatPersona

Imports a WhatsApp chat export, learns how one person texts, and prepares everything the chat model needs to reply in their style.

**Done so far:** the import pipeline (step 1), the API for accounts, imports and personas (step 2), and chat (step 3): retrieval of real past replies, prompt building, streaming replies from a local open-source model, and learning from feedback.

## What's here

```
src/ChatPersona.Core     The library (no external packages, .NET 8 only)
  Parsing/               WhatsApp export reader and parser
  Import/                Fingerprints and re-import merging
  Profile/               Turns (message bursts) and the style profile
  Training/              Reply examples for retrieval and fine-tuning
src/ChatPersona.Api      ASP.NET Core API: accounts, consent, imports, personas
src/ChatPersona.Cli      Command-line tool to try it on a real export
  Chat/                  Retrieval, prompt building, model client, reply cleanup
tests/ChatPersona.Tests  23 tests and 9 sample exports
scripts/smoke-test.sh    42 end-to-end checks against a running API
scripts/mock-llm.py      Fake model server for testing without a real model
scripts/oci-retry-create.sh  Keeps trying to create the free Oracle Arm server
docs/oracle-setup.md     Setting up the free Oracle server
```

## API

Run it:

```bash
dotnet run --project src/ChatPersona.Api          # http://localhost:5116
scripts/smoke-test.sh                             # in another terminal (needs curl and jq)
```

Settings: `Storage:Path` (default `data`), e.g. `Storage__Path=/srv/chatpersona dotnet ChatPersona.Api.dll`.

| Method | Path | What it does |
| --- | --- | --- |
| GET | `/health` | Server is up |
| GET | `/terms` | Current terms text and version; the app shows this before every upload |
| POST | `/auth/register` | `{email, password}` → access and refresh tokens |
| POST | `/auth/login` | `{email, password}` → tokens |
| POST | `/auth/refresh` | `{refreshToken}` → new tokens (access tokens last 1 hour, refresh tokens 30 days) |
| POST | `/imports` | Multipart: `file`, `consent=true`, `consentVersion`, optional `dateOrder=dmy\|mdy\|ymd` → who is in the chat |
| GET | `/imports`, `/imports/{id}` | Import history and details |
| POST | `/imports/{id}/persona` | `{name}` → creates the persona, style profile, prompt and reply examples |
| DELETE | `/imports/{id}` | Discard an import before choosing a persona |
| GET | `/personas`, `/personas/{id}` | Personas; the detail includes the profile and prompt |
| GET | `/personas/{id}/examples?skip=&take=` | Real message → reply pairs, paged |
| POST | `/personas/{id}/imports` | Re-import a newer export. Optional `confirmRename=true`, `confirmNoOverlap=true` |
| DELETE | `/personas/{id}` | Delete a persona and all its messages |
| POST | `/personas/{id}/chat` | `{message}` → the persona's reply (1 to 4 messages) |
| POST | `/personas/{id}/chat/stream` | Same, streamed as Server-Sent Events: `start`, `token`…, `done` |
| GET | `/personas/{id}/chat?before=&take=` | Conversation history, newest last |
| POST | `/personas/{id}/chat/{messageId}/feedback` | `{rating: "up"\|"down", editedText}`; liked and edited replies are used as examples from the next message on |
| DELETE | `/personas/{id}/chat` | Clear the conversation (learned examples stay) |
| DELETE | `/account` | Delete the account and everything in it |

Send `Authorization: Bearer <accessToken>` on everything except `/health`, `/terms` and `/auth/*`.

Errors always look like `{ "status": 400, "detail": "readable message", "code": "consent_required" }`. The app switches on `code`:

| Code | When |
| --- | --- |
| `consent_required`, `terms_changed` | Terms not accepted, or accepted an older version (`details.termsVersion` has the current one) |
| `not_whatsapp`, `empty_file`, `bad_zip`, `no_chat_in_zip`, `too_large` | Bad upload |
| `unknown_persona` | Chosen name is not in the chat (`details.participants` lists who is) |
| `rename_suggested` | Re-import where a contact seems renamed; resend with `confirmRename=true` |
| `no_overlap` | Re-import shares nothing with the stored chat; resend with `confirmNoOverlap=true` only if it is the same chat |
| `persona_not_in_chat` | Re-import of a different chat |
| `import_used` | Import already turned into a persona |
| `email_taken`, `weak_password`, `invalid_email`, `invalid_login`, `refresh_expired` | Accounts |
| `empty_message`, `message_too_long`, `invalid_rating`, `empty_feedback` | Chat |

### How a reply is made

1. The user's message is saved to the conversation.
2. **Retrieval:** the persona's real past exchanges are ranked against the message (BM25 keyword search, with Hinglish spelling folded so "yaaar", "yaar" and "yar" match, and "nhi" matches "nahi"). The best 9 plus 3 general style samples go into the prompt. Replies the user liked or corrected rank higher.
3. **Prompt:** style rules from the profile, who they are texting, the examples, and the last 16 messages.
4. **Model:** generates 1 to 4 short messages. If it says something like "As an AI…", it is asked once more with a stricter note; if it still breaks character, the closest real reply is used instead.
5. **No model or model down:** the closest real reply is sent, so the user always gets an answer. `meta.source` says which happened: `model`, `retrieval` or `fallback`.

### Connecting a model

Without settings, the API runs in **retrieval mode**: no model needed, it answers with the most fitting real reply. Good for testing the whole app today.

To use a real model, run any OpenAI-compatible server on the same machine and point the API at it. Both options below are open source and keep chats on your own server.

**llama.cpp** (lightest; best for the Oracle Arm server):

```bash
./build/bin/llama-server -m qwen2.5-3b-instruct-q4_k_m.gguf -c 4096 -t 4 --host 127.0.0.1 --port 8080
Model__Provider=openai Model__BaseUrl=http://localhost:8080/v1 dotnet ChatPersona.Api.dll
```

**Ollama** (easiest to install):

```bash
ollama pull qwen2.5:3b
Model__Provider=openai Model__BaseUrl=http://localhost:11434/v1 Model__Model=qwen2.5:3b dotnet ChatPersona.Api.dll
```

Other settings: `Model__MaxTokens` (default 160), `Model__Temperature` (0.8), `Model__TimeoutSeconds` (120). `GET /health` shows which model is in use. When a reply falls back, the server log says why.

To test with no model at all, `python3 scripts/mock-llm.py` starts a fake one on port 8099.

### Storage and privacy

- Every user's data is in its own folder, **compressed and encrypted** with ASP.NET Data Protection (AES-256). The user index stores only a SHA-256 of each email.
- **Back up `data/keys`.** Without it, stored chats cannot be decrypted.
- Deleting a persona or an account deletes the files, not just a flag.
- Login and sign-up are limited to 10 attempts a minute per IP address. Uploads are limited to 200 MB.
- Storage sits behind `IChatStore`, so it can move to SQLite or Postgres later without changing the endpoints. Encrypted files were used for now because the package feed was not reachable while building; they need no database server, which suits the small free machine.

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
3. Once a server with a model exists, try real chats and tune `Model__Temperature` and the number of examples.
4. Memory: pull facts out of new conversations ("exam on Monday") and add them to the prompt.
5. The MAUI app: import, consent, chat screen with streaming, feedback buttons.

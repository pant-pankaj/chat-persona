using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ChatPersona.Core;
using ChatPersona.Core.Training;
using Microsoft.AspNetCore.DataProtection;

namespace ChatPersona.Api.Storage;

/// <summary>
/// Stores everything as compressed, encrypted files, one folder per user:
///
///   data/users-index.json            sha256(email) -> user id (no emails in plain text)
///   data/users/{userId}/user.bin
///   data/users/{userId}/imports/{id}.bin  and  {id}.messages.bin
///   data/users/{userId}/personas/{id}.bin, {id}.messages.bin, {id}.examples.bin
///
/// Encryption uses ASP.NET Data Protection (AES-256-CBC + HMACSHA256), keys in data/keys.
/// Deleting a user deletes their folder, so nothing is left behind.
/// Fine for one server and a modest number of users; swap in a database later through IChatStore.
/// </summary>
public sealed class EncryptedFileStore : IChatStore
{
    private readonly string _root;
    private readonly IDataProtector _protector;
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _userLocks = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public EncryptedFileStore(string root, IDataProtectionProvider dataProtection)
    {
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(Path.Combine(_root, "users"));
        _protector = dataProtection.CreateProtector("ChatPersona.Storage.v1");
    }

    // ---------- users ----------

    public async Task<UserRecord?> FindUserByEmailAsync(string email)
    {
        var index = await ReadIndexAsync();
        return index.TryGetValue(EmailKey(email), out var id) ? await GetUserAsync(id) : null;
    }

    public Task<UserRecord?> GetUserAsync(string userId) =>
        ReadAsync<UserRecord>(Path.Combine(UserDir(userId), "user.bin"));

    public async Task<bool> TryCreateUserAsync(UserRecord user)
    {
        await _indexLock.WaitAsync();
        try
        {
            var index = await ReadIndexAsync();
            var key = EmailKey(user.Email);
            if (index.ContainsKey(key)) return false;

            Directory.CreateDirectory(UserDir(user.Id));
            await WriteAsync(Path.Combine(UserDir(user.Id), "user.bin"), user);
            index[key] = user.Id;
            await WritePlainAsync(IndexPath, index);
            return true;
        }
        finally { _indexLock.Release(); }
    }

    public async Task DeleteUserAsync(string userId)
    {
        await _indexLock.WaitAsync();
        try
        {
            var index = await ReadIndexAsync();
            foreach (var key in index.Where(kv => kv.Value == userId).Select(kv => kv.Key).ToList())
                index.Remove(key);
            await WritePlainAsync(IndexPath, index);

            var dir = UserDir(userId);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            _userLocks.TryRemove(userId, out _);
        }
        finally { _indexLock.Release(); }
    }

    // ---------- imports ----------

    public Task SaveImportAsync(ImportRecord import, List<ChatMessage>? messages = null) =>
        WithUserLock(import.UserId, async () =>
        {
            var dir = Path.Combine(UserDir(import.UserId), "imports");
            Directory.CreateDirectory(dir);
            if (messages != null) await WriteAsync(Path.Combine(dir, $"{import.Id}.messages.bin"), messages);
            await WriteAsync(Path.Combine(dir, $"{import.Id}.bin"), import);
        });

    public Task<ImportRecord?> GetImportAsync(string userId, string importId) =>
        ReadAsync<ImportRecord>(Path.Combine(UserDir(userId), "imports", $"{SafeId(importId)}.bin"));

    public async Task<List<ChatMessage>> GetImportMessagesAsync(string userId, string importId) =>
        await ReadAsync<List<ChatMessage>>(Path.Combine(UserDir(userId), "imports", $"{SafeId(importId)}.messages.bin")) ?? new();

    public Task<List<ImportRecord>> ListImportsAsync(string userId) =>
        ListAsync<ImportRecord>(Path.Combine(UserDir(userId), "imports"), r => r.CreatedAt);

    public Task DeleteImportAsync(string userId, string importId) =>
        WithUserLock(userId, () =>
        {
            var dir = Path.Combine(UserDir(userId), "imports");
            DeleteIfExists(Path.Combine(dir, $"{SafeId(importId)}.bin"));
            DeleteIfExists(Path.Combine(dir, $"{SafeId(importId)}.messages.bin"));
            return Task.CompletedTask;
        });

    // ---------- personas ----------

    public Task SavePersonaAsync(PersonaRecord persona) =>
        WithUserLock(persona.UserId, async () =>
        {
            var dir = Path.Combine(UserDir(persona.UserId), "personas");
            Directory.CreateDirectory(dir);
            await WriteAsync(Path.Combine(dir, $"{persona.Id}.bin"), persona);
        });

    public Task<PersonaRecord?> GetPersonaAsync(string userId, string personaId) =>
        ReadAsync<PersonaRecord>(Path.Combine(UserDir(userId), "personas", $"{SafeId(personaId)}.bin"));

    public Task<List<PersonaRecord>> ListPersonasAsync(string userId) =>
        ListAsync<PersonaRecord>(Path.Combine(UserDir(userId), "personas"), p => p.CreatedAt);

    public Task DeletePersonaAsync(string userId, string personaId) =>
        WithUserLock(userId, () =>
        {
            var dir = Path.Combine(UserDir(userId), "personas");
            var id = SafeId(personaId);
            DeleteIfExists(Path.Combine(dir, $"{id}.bin"));
            DeleteIfExists(Path.Combine(dir, $"{id}.messages.bin"));
            DeleteIfExists(Path.Combine(dir, $"{id}.examples.bin"));
            DeleteIfExists(Path.Combine(dir, $"{id}.chat.bin"));
            DeleteIfExists(Path.Combine(dir, $"{id}.learned.bin"));
            return Task.CompletedTask;
        });

    public Task SavePersonaMessagesAsync(string userId, string personaId, List<ChatMessage> messages) =>
        WithUserLock(userId, () =>
            WriteAsync(Path.Combine(EnsureDir(userId, "personas"), $"{SafeId(personaId)}.messages.bin"), messages));

    public async Task<List<ChatMessage>> GetPersonaMessagesAsync(string userId, string personaId) =>
        await ReadAsync<List<ChatMessage>>(Path.Combine(UserDir(userId), "personas", $"{SafeId(personaId)}.messages.bin")) ?? new();

    public Task SaveExamplesAsync(string userId, string personaId, List<ReplyExample> examples) =>
        WithUserLock(userId, () =>
            WriteAsync(Path.Combine(EnsureDir(userId, "personas"), $"{SafeId(personaId)}.examples.bin"), examples));

    public async Task<List<ReplyExample>> GetExamplesAsync(string userId, string personaId) =>
        await ReadAsync<List<ReplyExample>>(Path.Combine(UserDir(userId), "personas", $"{SafeId(personaId)}.examples.bin")) ?? new();

    public Task SaveConversationAsync(string userId, string personaId, List<ChatTurn> turns) =>
        WithUserLock(userId, () =>
            WriteAsync(Path.Combine(EnsureDir(userId, "personas"), $"{SafeId(personaId)}.chat.bin"), turns));

    public async Task<List<ChatTurn>> GetConversationAsync(string userId, string personaId) =>
        await ReadAsync<List<ChatTurn>>(Path.Combine(UserDir(userId), "personas", $"{SafeId(personaId)}.chat.bin")) ?? new();

    public Task SaveLearnedAsync(string userId, string personaId, List<LearnedExample> learned) =>
        WithUserLock(userId, () =>
            WriteAsync(Path.Combine(EnsureDir(userId, "personas"), $"{SafeId(personaId)}.learned.bin"), learned));

    public async Task<List<LearnedExample>> GetLearnedAsync(string userId, string personaId) =>
        await ReadAsync<List<LearnedExample>>(Path.Combine(UserDir(userId), "personas", $"{SafeId(personaId)}.learned.bin")) ?? new();

    // ---------- helpers ----------

    private string IndexPath => Path.Combine(_root, "users-index.json");

    private string UserDir(string userId) => Path.Combine(_root, "users", SafeId(userId));

    private string EnsureDir(string userId, string sub)
    {
        var dir = Path.Combine(UserDir(userId), sub);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>IDs come from URLs; only letters, digits and dashes may reach the file system.</summary>
    private static string SafeId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 64 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new ArgumentException("Invalid id.");
        return id;
    }

    private static string EmailKey(string email) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(email.Trim().ToLowerInvariant())));

    private async Task<Dictionary<string, string>> ReadIndexAsync()
    {
        if (!File.Exists(IndexPath)) return new();
        await using var fs = File.OpenRead(IndexPath);
        return await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(fs) ?? new();
    }

    private async Task WriteAsync<T>(string path, T value)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(json);
        var encrypted = _protector.Protect(ms.ToArray());
        await AtomicWriteAsync(path, encrypted);
    }

    private async Task<T?> ReadAsync<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        var encrypted = await File.ReadAllBytesAsync(path);
        var compressed = _protector.Unprotect(encrypted);
        using var gz = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
        return await JsonSerializer.DeserializeAsync<T>(gz, JsonOptions);
    }

    private async Task<List<T>> ListAsync<T>(string dir, Func<T, DateTime> orderBy) where T : class
    {
        var list = new List<T>();
        if (!Directory.Exists(dir)) return list;
        foreach (var file in Directory.EnumerateFiles(dir, "*.bin"))
        {
            var name = Path.GetFileName(file);
            if (name.Count(c => c == '.') != 1) continue; // skip *.messages.bin and *.examples.bin
            if (await ReadAsync<T>(file) is { } item) list.Add(item);
        }
        return list.OrderByDescending(orderBy).ToList();
    }

    private static async Task WritePlainAsync<T>(string path, T value) =>
        await AtomicWriteAsync(path, JsonSerializer.SerializeToUtf8Bytes(value));

    /// <summary>Write to a temp file and rename, so a crash never leaves a half-written file.</summary>
    private static async Task AtomicWriteAsync(string path, byte[] bytes)
    {
        var tmp = path + ".tmp";
        await File.WriteAllBytesAsync(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }

    private async Task WithUserLock(string userId, Func<Task> action)
    {
        var sem = _userLocks.GetOrAdd(userId, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync();
        try { await action(); }
        finally { sem.Release(); }
    }
}

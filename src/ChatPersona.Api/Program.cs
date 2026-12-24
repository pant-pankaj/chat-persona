using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ChatPersona.Api.Endpoints;
using ChatPersona.Api.Services;
using ChatPersona.Api.Storage;
using ChatPersona.Core;
using ChatPersona.Core.Chat;
using ChatPersona.Core.Parsing;
using Microsoft.AspNetCore.Authentication.BearerToken;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);

var dataPath = Path.GetFullPath(builder.Configuration["Storage:Path"] ?? "data");
Directory.CreateDirectory(dataPath);

// Encryption keys for stored chats and for login tokens. Back up data/keys: without it,
// stored chats cannot be read and everyone has to log in again.
builder.Services.AddDataProtection()
    .SetApplicationName("ChatPersona")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataPath, "keys")));

builder.Services.AddSingleton<IChatStore>(sp =>
    new EncryptedFileStore(dataPath, sp.GetRequiredService<IDataProtectionProvider>()));
builder.Services.AddSingleton<PersonaBuilder>();

// The model that writes replies. Provider "retrieval" (default) needs no model: it answers with the
// closest real reply. "openai" talks to llama.cpp's llama-server, Ollama or any OpenAI-compatible server.
var modelOptions = builder.Configuration.GetSection("Model").Get<ModelOptions>() ?? new ModelOptions();
builder.Services.AddSingleton(modelOptions);
builder.Services.AddHttpClient("model");
builder.Services.AddSingleton<ChatModelProvider>();
builder.Services.AddSingleton<ChatService>();
builder.Services.AddSingleton<IPasswordHasher<UserRecord>, PasswordHasher<UserRecord>>();

builder.Services.AddAuthentication(BearerTokenDefaults.AuthenticationScheme)
    .AddBearerToken(options =>
    {
        options.BearerTokenExpiration = TimeSpan.FromHours(1);
        options.RefreshTokenExpiration = TimeSpan.FromDays(30);
    });
builder.Services.AddAuthorization();

// Login and sign-up: 10 attempts a minute per IP address.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

// Uploads up to the same 200 MB limit the reader enforces (zips with media can be large).
var maxUpload = ExportReader.MaxUploadBytes + 1024 * 1024;
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = maxUpload);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = maxUpload);

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});
builder.Services.AddProblemDetails();

var app = builder.Build();

// Import errors become 400s with their code; anything unexpected becomes a 500 without internals.
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (status, code, message) = error switch
    {
        ChatImportException ex => (400, ex.Code, ex.Message),
        BadHttpRequestException ex when ex.StatusCode == 413 => (413, "too_large", "The file is larger than 200 MB. Export the chat again without media."),
        BadHttpRequestException ex => (400, "bad_request", ex.Message),
        _ => (500, "server_error", "Something went wrong on our side. Please try again."),
    };
    if (status == 500)
        context.RequestServices.GetRequiredService<ILogger<Program>>().LogError(error, "Unhandled error");

    context.Response.StatusCode = status;
    await Results.Problem(detail: message, statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code }).ExecuteAsync(context);
}));

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", (ChatModelProvider models) =>
    Results.Ok(new { status = "ok", model = models.Model?.Name ?? "retrieval (no model configured)" }));
app.MapGet("/terms", () => Results.Ok(new { version = Terms.Version, text = Terms.Text }));

app.MapAuthEndpoints();
app.MapImportEndpoints();
app.MapPersonaEndpoints();
app.MapChatEndpoints();

app.MapDelete("/account", async (System.Security.Claims.ClaimsPrincipal user, IChatStore store) =>
{
    await store.DeleteUserAsync(user.UserId());
    return Results.NoContent();
}).RequireAuthorization().WithTags("Account");

app.Run();

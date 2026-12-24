using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChatPersona.Core.Chat;

/// <summary>Anything that can turn a prompt into a reply.</summary>
public interface IChatModel
{
    /// <summary>Short name shown in responses and logs, e.g. "openai:qwen2.5-3b" or "retrieval".</summary>
    string Name { get; }

    /// <summary>The whole reply at once.</summary>
    Task<string> CompleteAsync(IReadOnlyList<PromptMessage> prompt, CancellationToken ct = default);

    /// <summary>The reply piece by piece, as the model writes it.</summary>
    IAsyncEnumerable<string> StreamAsync(IReadOnlyList<PromptMessage> prompt, CancellationToken ct = default);
}

public sealed class ModelOptions
{
    /// <summary>"openai" for llama.cpp's llama-server, Ollama or any OpenAI-compatible server; "retrieval" for no model.</summary>
    public string Provider { get; set; } = "retrieval";

    /// <summary>Server address, e.g. http://localhost:8080/v1 (llama-server) or http://localhost:11434/v1 (Ollama).</summary>
    public string BaseUrl { get; set; } = "http://localhost:8080/v1";

    /// <summary>Model name. llama-server ignores it; Ollama needs it, e.g. "qwen2.5:3b".</summary>
    public string Model { get; set; } = "local";

    /// <summary>Only for servers that require a key. Local llama.cpp and Ollama do not.</summary>
    public string? ApiKey { get; set; }

    public int MaxTokens { get; set; } = 160;
    public double Temperature { get; set; } = 0.8;
    public int TimeoutSeconds { get; set; } = 120;
}

/// <summary>
/// Talks to any server with the OpenAI chat API: llama.cpp's llama-server, Ollama, LM Studio, vLLM.
/// All open-source and self-hosted, so chats never leave your own machine.
/// </summary>
public sealed class OpenAiCompatibleModel : IChatModel
{
    private readonly HttpClient _http;
    private readonly ModelOptions _options;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public OpenAiCompatibleModel(HttpClient http, ModelOptions options)
    {
        _http = http;
        _options = options;
        _http.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
        _http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        if (!string.IsNullOrEmpty(options.ApiKey))
            _http.DefaultRequestHeaders.Authorization = new("Bearer", options.ApiKey);
    }

    public string Name => $"openai:{_options.Model}";

    private object Body(IReadOnlyList<PromptMessage> prompt, bool stream) => new
    {
        model = _options.Model,
        messages = prompt.Select(m => new { role = m.Role, content = m.Content }),
        max_tokens = _options.MaxTokens,
        temperature = _options.Temperature,
        stream,
    };

    /// <summary>
    /// A fixed-length JSON body. JsonContent would send it chunked, which some model servers
    /// (and simple proxies) do not accept.
    /// </summary>
    private StringContent JsonBody(IReadOnlyList<PromptMessage> prompt, bool stream) =>
        new(JsonSerializer.Serialize(Body(prompt, stream), Json), Encoding.UTF8, "application/json");

    public async Task<string> CompleteAsync(IReadOnlyList<PromptMessage> prompt, CancellationToken ct = default)
    {
        using var response = await _http.PostAsync("chat/completions", JsonBody(prompt, false), ct);
        await EnsureOk(response, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        return doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
    }

    public async IAsyncEnumerable<string> StreamAsync(IReadOnlyList<PromptMessage> prompt, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = JsonBody(prompt, true),
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        await EnsureOk(response, ct);

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (!line.StartsWith("data:")) continue;
            var data = line[5..].Trim();
            if (data == "[DONE]") yield break;

            string? piece = null;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var choice = doc.RootElement.GetProperty("choices")[0];
                if (choice.TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var content))
                    piece = content.GetString();
            }
            catch (JsonException) { /* keep-alive or partial line: skip */ }

            if (!string.IsNullOrEmpty(piece)) yield return piece;
        }
    }

    private static async Task EnsureOk(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        throw new ModelUnavailableException($"Model server answered {(int)response.StatusCode}: {body[..Math.Min(body.Length, 300)]}");
    }
}

public sealed class ModelUnavailableException : Exception
{
    public ModelUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

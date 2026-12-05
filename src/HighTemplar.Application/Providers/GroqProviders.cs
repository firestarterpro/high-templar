using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HighTemplar.Engine;

namespace HighTemplar.Application.Providers;

/// <summary>Groq endpoints and models carried over from the prototype (free plan; no paid or metered services).</summary>
public static class GroqDefaults
{
    public const string BaseUrl = "https://api.groq.com/openai/v1/";
    public const string SpeechModel = "whisper-large-v3-turbo";
    public const string TextModel = "openai/gpt-oss-20b";
}

static class GroqHttp
{
    public static async Task<JsonElement> SendAsync(HttpClient http, string key, string route, HttpContent body, TimeSpan timeout, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ProviderException(ReasonCode.ProviderNotConfigured, "No Groq API key is configured.", false);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        using var request = new HttpRequestMessage(HttpMethod.Post, GroqDefaults.BaseUrl + route) { Content = body };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await http.SendAsync(request, deadline.Token);
            if (!response.IsSuccessStatusCode)
            {
                TimeSpan? after = response.Headers.RetryAfter?.Delta;
                throw ProviderErrors.FromHttpStatus((int)response.StatusCode, after);
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
            return document.RootElement.Clone();
        }
        catch (JsonException) { throw ProviderErrors.BadResponse("Provider returned an unreadable response."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw ProviderErrors.Timeout(); }
        catch (HttpRequestException e) { throw ProviderErrors.Network(e); }
    }
}

public sealed class GroqTranscriptionProvider(HttpClient http, IProviderSettings settings) : ITranscriptionProvider
{
    public ProviderId Id => ProviderId.Groq;

    public async Task<string> TranscribeAsync(TranscriptionRequest request, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(request.Wav);
        file.Headers.ContentType = new("audio/wav");
        form.Add(file, "file", "dictation.wav");
        form.Add(new StringContent(GroqDefaults.SpeechModel), "model");
        // Pin the language and disable sampling so short or quiet clips are not guessed into filler text.
        form.Add(new StringContent("en"), "language");
        form.Add(new StringContent("0"), "temperature");
        string vocabulary = string.Join(", ", request.VocabularyHints.Where(t => t.Length <= 80).Distinct().Take(12));
        if (vocabulary.Length > 0) form.Add(new StringContent(vocabulary[..Math.Min(400, vocabulary.Length)]), "prompt");
        var root = await GroqHttp.SendAsync(http, settings.GroqApiKey, "audio/transcriptions", form, TimeSpan.FromSeconds(25), ct);
        // An empty result is silence, not an error: the coordinator's text hygiene decides.
        return root.TryGetProperty("text", out var text) ? text.GetString()?.Trim() ?? "" : throw ProviderErrors.BadResponse("Provider returned no text field.");
    }
}

public sealed class GroqTransformProvider(HttpClient http, IProviderSettings settings) : ITransformProvider
{
    public ProviderId Id => ProviderId.Groq;

    public async Task<string> TransformAsync(string raw, DictationMode mode, IReadOnlyList<string> hints, ContextPack? context, CancellationToken ct)
    {
        if (ModeCatalog.Get(mode).Path is ModePath.NoCall or ModePath.RulesOnly) return raw;
        var user = new Dictionary<string, object?> { ["transcript"] = raw };
        if (hints.Count > 0) user["vocabulary"] = hints.Distinct().Take(12);
        if (context is { Lines.Count: > 0 }) user["context"] = context.Lines;
        if (context?.Clipboard is { Length: > 0 } clip) user["clipboard"] = clip;
        using var body = JsonContent.Create(new
        {
            model = GroqDefaults.TextModel,
            reasoning_effort = "low",
            max_completion_tokens = 3000,
            messages = new[]
            {
                new { role = "system", content = $"{ModePrompts.SharedBase} {ModePrompts.For(mode)}" },
                new { role = "user", content = JsonSerializer.Serialize(user) }
            }
        });
        var timeout = TimeSpan.FromSeconds(ModeCatalog.Get(mode).PackTokens >= 800 ? 20 : 10);
        var result = await GroqHttp.SendAsync(http, settings.GroqApiKey, "chat/completions", body, timeout, ct);
        if (!result.TryGetProperty("choices", out var choices) || choices.GetArrayLength() == 0)
            throw ProviderErrors.BadResponse("Provider returned no choices.");
        var choice = choices[0];
        if (choice.GetProperty("finish_reason").GetString() != "stop")
            throw ProviderErrors.BadResponse("Provider returned an incomplete rewrite.");
        string text = choice.GetProperty("message").GetProperty("content").GetString()?.Trim() ?? "";
        return text.Length > 0 ? text : throw ProviderErrors.BadResponse("Provider returned no text.");
    }
}

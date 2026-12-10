using System.Net.Http.Json;
using System.Text.Json;

namespace AgentTown.Agents;

public record LlmPrompt(string System, string User);

// Text is the answer of the model, or null if the call failed (then Failure says why).
public record LlmResult(string? Text, string? Failure);

// Talks to a local Ollama server (qwen2.5 for decisions, nomic-embed-text for memory embeddings).
public class OllamaLlm
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly string _embeddingModel;

    public OllamaLlm(Uri endpoint, string model, string embeddingModel)
    {
        _http = new HttpClient { BaseAddress = endpoint, Timeout = Timeout.InfiniteTimeSpan };
        _model = model;
        _embeddingModel = embeddingModel;
    }

    public async Task<string> CompleteAsync(LlmPrompt prompt, CancellationToken token)
    {
        var body = new { model = _model, system = prompt.System, prompt = prompt.User, format = "json", stream = false };
        var response = await _http.PostAsJsonAsync("/api/generate", body, token);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        return json.GetProperty("response").GetString() ?? "";
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken token)
    {
        var body = new { model = _embeddingModel, input = new[] { text } };
        var response = await _http.PostAsJsonAsync("/api/embed", body, token);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(token);
        return json.GetProperty("embeddings")[0].Deserialize<float[]>()!;
    }
}

// Protects the LLM from too much work (ADR-003): at most 2 calls at the same time, at most 4 new calls per tick
// and 15 seconds per call. It never throws: it returns a failure and the agent follows the rules instead.
// Without Ollama (llm = null) the whole town simply runs on rules.
public class LlmScheduler
{
    private const int MaxCallsPerTick = 4;
    private const int TimeoutSeconds = 15;
    private readonly OllamaLlm? _llm;
    private readonly SemaphoreSlim _slots = new SemaphoreSlim(2, 2);
    private readonly object _lock = new object();
    private int _callsThisTick;

    public LlmScheduler(OllamaLlm? llm)
    {
        _llm = llm;
    }

    public bool Enabled
    {
        get { return _llm != null; }
    }

    public void OnTick()
    {
        lock (_lock)
            _callsThisTick = 0;
    }

    // Takes one call from this tick's budget. Returns false if the budget is used up.
    public bool TryReserve()
    {
        lock (_lock)
        {
            if (_callsThisTick >= MaxCallsPerTick)
                return false;
            _callsThisTick++;
            return true;
        }
    }

    public async Task<LlmResult> RequestAsync(LlmPrompt prompt)
    {
        if (!TryReserve())
            return new LlmResult(null, "BudgetExceeded");
        return await RunReservedAsync(prompt);
    }

    // Calls the LLM with a call that was already taken with TryReserve.
    public async Task<LlmResult> RunReservedAsync(LlmPrompt prompt)
    {
        if (_llm == null)
            return new LlmResult(null, "NoLlm");
        var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds)); // waiting in the queue counts too
        bool gotSlot = false;
        try
        {
            await _slots.WaitAsync(timeout.Token);
            gotSlot = true;
            string text = await _llm.CompleteAsync(prompt, timeout.Token);
            return new LlmResult(text, null);
        }
        catch (OperationCanceledException)
        {
            return new LlmResult(null, "Timeout");
        }
        catch (Exception)
        {
            return new LlmResult(null, "Error");
        }
        finally
        {
            if (gotSlot)
                _slots.Release();
        }
    }

    // Embedding with a short timeout. Returns null on any problem (memories still work, just without relevance).
    public async Task<float[]?> TryEmbedAsync(string text)
    {
        if (_llm == null || string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            return await _llm.EmbedAsync(text, timeout.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Small models often put the JSON inside ```json ... ``` or write some text around it.
    public static string ExtractJson(string text)
    {
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
            return text.Substring(start, end - start + 1);
        return text;
    }
}

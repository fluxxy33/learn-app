using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace StudyDesk.Core.Ai;

/// <summary>
/// API « Chat Completions » avec appels de fonctions : OpenAI (ChatGPT), Mistral, Ollama, OpenRouter, Groq, DeepSeek…
/// </summary>
public sealed class OpenAiConversation : IAiConversation
{
    private readonly HttpClient _http;
    private readonly string _model;
    private readonly string _url;
    private readonly JsonArray _tools = new();
    private readonly JsonArray _messages = new();
    private readonly AiProvider _provider;

    public OpenAiConversation(string apiKey, string model, string baseUrl, string system, IReadOnlyList<AiToolDef> tools, HttpMessageHandler? handler, AiProvider provider)
    {
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromMinutes(5);
        if (!string.IsNullOrWhiteSpace(apiKey)) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        _model = model;
        _provider = provider;
        _url = baseUrl.TrimEnd('/') + "/chat/completions";
        foreach (var t in tools)
            _tools.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = JsonNode.Parse(t.Schema.GetRawText()) }
            });
        _messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });
    }

    public Task<AiReply> SendUserAsync(string text, CancellationToken ct)
    {
        _messages.Add(new JsonObject { ["role"] = "user", ["content"] = text });
        return CallAsync(1, ct);
    }

    public Task<AiReply> SendToolResultsAsync(IReadOnlyList<AiToolResult> results, CancellationToken ct)
    {
        foreach (var r in results)
            _messages.Add(new JsonObject
            {
                ["role"] = "tool", ["tool_call_id"] = r.Call.Id, ["name"] = r.Call.Name,
                ["content"] = r.IsError ? "ERREUR : " + r.Content : r.Content
            });
        return CallAsync(results.Count, ct);
    }

    private async Task<AiReply> CallAsync(int added, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = _model,
            ["messages"] = JsonNode.Parse(_messages.ToJsonString()),
            ["tools"] = JsonNode.Parse(_tools.ToJsonString()),
        };
        HttpResponseMessage res;
        string text;
        try
        {
            res = await _http.PostAsync(_url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            text = await res.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Rollback(added);
            throw;
        }
        catch (Exception ex)
        {
            Rollback(added);
            var hint = _provider == AiProvider.Ollama ? " Vérifie qu'Ollama est lancé sur ce PC." : " Vérifie ta connexion Internet et l'adresse du service.";
            throw new AiException("Impossible de joindre le service d'IA." + hint + " (" + ex.Message + ")", ex);
        }
        if (!res.IsSuccessStatusCode)
        {
            Rollback(added);
            throw new AiException(JsonHelpers.Friendly((int)res.StatusCode, JsonHelpers.ErrorMessage(text)));
        }

        var reply = new AiReply();
        var root = JsonNode.Parse(text)!;
        var choice = root["choices"]?[0];
        var message = choice?["message"] as JsonObject;
        if (message == null) throw new AiException("Réponse inattendue du service d'IA.");
        reply.Text = message["content"]?.GetValue<string>() ?? "";
        var assistant = new JsonObject { ["role"] = "assistant", ["content"] = reply.Text };
        if (message["tool_calls"] is JsonArray calls && calls.Count > 0)
        {
            var kept = new JsonArray();
            int n = 0;
            foreach (var c in calls)
            {
                var id = c?["id"]?.GetValue<string>() ?? $"call_{n++}";
                var name = c?["function"]?["name"]?.GetValue<string>() ?? "";
                var argsText = c?["function"]?["arguments"]?.ToString() ?? "{}";
                JsonElement args;
                try { args = JsonHelpers.Parse(string.IsNullOrWhiteSpace(argsText) ? "{}" : argsText); }
                catch { args = JsonHelpers.EmptyObject(); }
                reply.ToolCalls.Add(new AiToolCall(id, name, args));
                kept.Add(new JsonObject
                {
                    ["id"] = id, ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = name, ["arguments"] = argsText }
                });
            }
            assistant["tool_calls"] = kept;
        }
        var finish = choice?["finish_reason"]?.GetValue<string>();
        if (finish == "length") reply.Notice = "La réponse a été coupée car elle était trop longue. Demande une version plus courte.";
        if (finish == "content_filter") reply.Notice = "Le service a bloqué cette réponse. Reformule ta demande.";
        _messages.Add(assistant);
        return reply;
    }

    private void Rollback(int count)
    {
        for (int i = 0; i < count && _messages.Count > 1; i++) _messages.RemoveAt(_messages.Count - 1);
    }
}

/// <summary>API Gemini (generateContent) avec déclarations de fonctions.</summary>
public sealed class GeminiConversation : IAiConversation
{
    private readonly HttpClient _http;
    private readonly string _url;
    private readonly string _system;
    private readonly JsonArray _functions = new();
    private readonly JsonArray _contents = new();

    public GeminiConversation(string apiKey, string model, string baseUrl, string system, IReadOnlyList<AiToolDef> tools, HttpMessageHandler? handler)
    {
        _http = handler == null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromMinutes(5);
        _http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey.Trim());
        _url = $"{baseUrl.TrimEnd('/')}/models/{Uri.EscapeDataString(model)}:generateContent";
        _system = system;
        foreach (var t in tools)
            _functions.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = ToGeminiSchema(JsonNode.Parse(t.Schema.GetRawText())!) });
    }

    /// <summary>Gemini n'accepte qu'un sous-ensemble de JSON Schema : on retire les mots-clés qu'il ne connaît pas.</summary>
    private static JsonNode ToGeminiSchema(JsonNode node)
    {
        if (node is JsonObject o)
        {
            var copy = new JsonObject();
            foreach (var (k, v) in o)
            {
                if (k is "additionalProperties" or "$schema" or "default" or "examples") continue;
                copy[k] = v == null ? null : ToGeminiSchema(v);
            }
            return copy;
        }
        if (node is JsonArray a)
        {
            var arr = new JsonArray();
            foreach (var x in a) arr.Add(x == null ? null : ToGeminiSchema(x));
            return arr;
        }
        return node.DeepClone();
    }

    public Task<AiReply> SendUserAsync(string text, CancellationToken ct)
    {
        _contents.Add(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) });
        return CallAsync(ct);
    }

    public Task<AiReply> SendToolResultsAsync(IReadOnlyList<AiToolResult> results, CancellationToken ct)
    {
        var parts = new JsonArray();
        foreach (var r in results)
            parts.Add(new JsonObject
            {
                ["functionResponse"] = new JsonObject
                {
                    ["name"] = r.Call.Name,
                    ["response"] = new JsonObject { [r.IsError ? "error" : "result"] = r.Content }
                }
            });
        _contents.Add(new JsonObject { ["role"] = "user", ["parts"] = parts });
        return CallAsync(ct);
    }

    private async Task<AiReply> CallAsync(CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = _system }) },
            ["contents"] = JsonNode.Parse(_contents.ToJsonString()),
            ["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = JsonNode.Parse(_functions.ToJsonString()) }),
        };
        HttpResponseMessage res;
        string text;
        try
        {
            res = await _http.PostAsync(_url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            text = await res.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _contents.RemoveAt(_contents.Count - 1);
            throw;
        }
        catch (Exception ex)
        {
            _contents.RemoveAt(_contents.Count - 1);
            throw new AiException("Impossible de joindre Gemini. Vérifie ta connexion Internet. (" + ex.Message + ")", ex);
        }
        if (!res.IsSuccessStatusCode)
        {
            _contents.RemoveAt(_contents.Count - 1);
            throw new AiException(JsonHelpers.Friendly((int)res.StatusCode, JsonHelpers.ErrorMessage(text)));
        }

        var reply = new AiReply();
        var root = JsonNode.Parse(text)!;
        var candidate = root["candidates"]?[0];
        var content = candidate?["content"] as JsonObject;
        if (content == null)
        {
            _contents.RemoveAt(_contents.Count - 1);
            var reason = root["promptFeedback"]?["blockReason"]?.ToString() ?? candidate?["finishReason"]?.ToString() ?? "réponse vide";
            reply.Notice = "Gemini n'a pas répondu (" + reason + "). Reformule ta demande.";
            return reply;
        }
        int n = 0;
        if (content["parts"] is JsonArray parts)
            foreach (var p in parts)
            {
                if (p?["text"] is JsonNode t && p["thought"]?.GetValue<bool>() != true) reply.Text += t.GetValue<string>();
                if (p?["functionCall"] is JsonObject fc)
                {
                    var name = fc["name"]?.GetValue<string>() ?? "";
                    var args = fc["args"] is JsonNode a ? JsonHelpers.Parse(a.ToJsonString()) : JsonHelpers.EmptyObject();
                    reply.ToolCalls.Add(new AiToolCall(fc["id"]?.GetValue<string>() ?? $"gemini_{n++}", name, args));
                }
            }
        if (candidate?["finishReason"]?.ToString() == "MAX_TOKENS") reply.Notice = "La réponse a été coupée car elle était trop longue.";
        // Le contenu du modèle est renvoyé tel quel (y compris les signatures de réflexion)
        content["role"] = "model";
        _contents.Add(JsonNode.Parse(content.ToJsonString()));
        return reply;
    }
}

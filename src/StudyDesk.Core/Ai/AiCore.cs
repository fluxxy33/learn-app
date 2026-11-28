using System.Text.Json;

namespace StudyDesk.Core.Ai;

/// <summary>Fournisseurs d'IA pris en charge. L'utilisateur utilise sa propre clé API.</summary>
public enum AiProvider
{
    Claude,
    OpenAI,
    Gemini,
    Mistral,
    Ollama,
    OpenAICompatible
}

public enum AiEffort
{
    Low,
    Medium,
    High
}

/// <summary>Réglages de l'assistant IA (la clé est stockée chiffrée par l'application Windows).</summary>
public sealed class AiSettings
{
    public bool Enabled { get; set; }
    public AiProvider Provider { get; set; } = AiProvider.Claude;
    public string Model { get; set; } = "";
    /// <summary>Adresse du serveur pour Ollama ou un service compatible OpenAI (OpenRouter, Groq, DeepSeek…).</summary>
    public string BaseUrl { get; set; } = "";
    /// <summary>Clé API chiffrée (DPAPI sous Windows), en base64.</summary>
    public string? ProtectedApiKey { get; set; }
    public AiEffort Effort { get; set; } = AiEffort.Medium;
    /// <summary>Autoriser l'IA à créer et modifier des contenus (sinon : lecture seule).</summary>
    public bool AllowWrite { get; set; } = true;
    /// <summary>StudyDesk est branché à Claude Desktop (connecteur MCP) : le pont local tourne quand l'application est ouverte.</summary>
    public bool ClaudeDesktopEnabled { get; set; }
}

public sealed record AiProviderInfo(
    AiProvider Provider, string Name, string DefaultModel, string[] SuggestedModels,
    bool NeedsKey, string KeyUrl, string DefaultBaseUrl, string Help);

public static class AiProviders
{
    public static readonly IReadOnlyList<AiProviderInfo> All = new[]
    {
        new AiProviderInfo(AiProvider.Claude, "Claude (Anthropic)", "claude-opus-5-5",
            new[] { "claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5", "claude-fable-5-2" },
            true, "https://console.anthropic.com/settings/keys", "",
            "Crée une clé sur console.anthropic.com (Settings › API Keys). L'utilisation est facturée par Anthropic sur ton compte."),
        new AiProviderInfo(AiProvider.OpenAI, "ChatGPT (OpenAI)", "gpt-5",
            new[] { "gpt-5", "gpt-5-mini", "gpt-4.1", "gpt-4o" },
            true, "https://platform.openai.com/api-keys", "https://api.openai.com/v1",
            "Crée une clé sur platform.openai.com (API keys). Attention : l'abonnement ChatGPT Plus ne donne pas accès à l'API, elle est facturée à part."),
        new AiProviderInfo(AiProvider.Gemini, "Gemini (Google)", "gemini-2.5-flash",
            new[] { "gemini-2.5-flash", "gemini-2.5-pro", "gemini-2.0-flash" },
            true, "https://aistudio.google.com/apikey", "https://generativelanguage.googleapis.com/v1beta",
            "Crée une clé gratuite sur aistudio.google.com (Get API key)."),
        new AiProviderInfo(AiProvider.Mistral, "Mistral AI", "mistral-large-latest",
            new[] { "mistral-large-latest", "mistral-medium-latest", "mistral-small-latest" },
            true, "https://console.mistral.ai/api-keys", "https://api.mistral.ai/v1",
            "Crée une clé sur console.mistral.ai (API Keys). IA française."),
        new AiProviderInfo(AiProvider.Ollama, "Ollama (IA locale, gratuite)", "llama3.1",
            new[] { "llama3.1", "qwen2.5", "mistral-nemo", "gemma2" },
            false, "https://ollama.com/download", "http://localhost:11434/v1",
            "Installe Ollama sur ce PC, puis tape « ollama pull llama3.1 » dans un terminal. Tout reste sur ton ordinateur, sans clé. Choisis un modèle qui gère les outils (llama3.1, qwen2.5…)."),
        new AiProviderInfo(AiProvider.OpenAICompatible, "Autre service compatible OpenAI", "",
            new[] { "deepseek-chat", "llama-3.3-70b-versatile", "openai/gpt-5" },
            true, "", "https://openrouter.ai/api/v1",
            "OpenRouter, Groq, DeepSeek, LM Studio… Indique l'adresse de l'API (finissant souvent par /v1), ta clé et le nom du modèle."),
    };

    public static AiProviderInfo Get(AiProvider p) => All.First(x => x.Provider == p);
}

/// <summary>Un outil que l'IA peut appeler.</summary>
public sealed record AiToolDef(string Name, string Description, JsonElement Schema);

/// <summary>Un appel d'outil demandé par l'IA.</summary>
public sealed record AiToolCall(string Id, string Name, JsonElement Input);

public sealed record AiToolResult(AiToolCall Call, string Content, bool IsError);

/// <summary>Réponse d'un tour : du texte et/ou des appels d'outils.</summary>
public sealed class AiReply
{
    public string Text { get; set; } = "";
    public List<AiToolCall> ToolCalls { get; } = new();
    /// <summary>Message à afficher si la réponse a été coupée ou refusée.</summary>
    public string? Notice { get; set; }
}

/// <summary>Une conversation avec un fournisseur. Chaque implémentation garde son propre historique, dans son format natif.</summary>
public interface IAiConversation
{
    Task<AiReply> SendUserAsync(string text, CancellationToken ct);
    Task<AiReply> SendToolResultsAsync(IReadOnlyList<AiToolResult> results, CancellationToken ct);
}

public sealed class AiException : Exception
{
    public AiException(string message, Exception? inner = null) : base(message, inner) { }
}

public static class AiConversationFactory
{
    public static IAiConversation Create(AiSettings s, string apiKey, string system, IReadOnlyList<AiToolDef> tools, HttpMessageHandler? handler = null)
    {
        var info = AiProviders.Get(s.Provider);
        var model = string.IsNullOrWhiteSpace(s.Model) ? info.DefaultModel : s.Model.Trim();
        if (model.Length == 0) throw new AiException("Indique le nom du modèle à utiliser dans les réglages de l'assistant.");
        if (info.NeedsKey && string.IsNullOrWhiteSpace(apiKey)) throw new AiException("Ajoute ta clé API dans les réglages de l'assistant.");
        var baseUrl = string.IsNullOrWhiteSpace(s.BaseUrl) ? info.DefaultBaseUrl : s.BaseUrl.Trim();
        return s.Provider switch
        {
            AiProvider.Claude => new ClaudeConversation(apiKey, model, s.Effort, system, tools, string.IsNullOrWhiteSpace(s.BaseUrl) ? null : s.BaseUrl.Trim()),
            AiProvider.Gemini => new GeminiConversation(apiKey, model, baseUrl, system, tools, handler),
            _ => new OpenAiConversation(apiKey, model, baseUrl, system, tools, handler, s.Provider)
        };
    }
}

internal static class JsonHelpers
{
    public static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    public static JsonElement EmptyObject() => Parse("{}");

    /// <summary>Message d'erreur lisible à partir du corps d'une réponse HTTP en erreur.</summary>
    public static string ErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0) root = root[0];
            if (root.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.String) return e.GetString() ?? body;
                if (e.TryGetProperty("message", out var m)) return m.GetString() ?? body;
            }
            if (root.TryGetProperty("message", out var msg)) return msg.GetString() ?? body;
        }
        catch { /* pas du JSON */ }
        return body.Length > 300 ? body[..300] : body;
    }

    public static string Friendly(int status, string message) => status switch
    {
        401 or 403 => "Clé API refusée. Vérifie qu'elle est correcte et active. (" + message + ")",
        404 => "Modèle ou adresse introuvable. Vérifie le nom du modèle. (" + message + ")",
        429 => "Trop de demandes ou crédit épuisé sur ton compte. Réessaie dans un moment. (" + message + ")",
        >= 500 => "Le service d'IA a un problème. Réessaie plus tard. (" + message + ")",
        _ => message
    };
}

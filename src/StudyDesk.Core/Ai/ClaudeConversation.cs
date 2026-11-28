using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace StudyDesk.Core.Ai;

/// <summary>
/// Conversation avec Claude via le SDK officiel Anthropic (Messages API, boucle d'outils gérée par l'application).
/// Les blocs de réflexion sont renvoyés tels quels à chaque tour.
/// </summary>
public sealed class ClaudeConversation : IAiConversation
{
    private readonly AnthropicClient _client;
    private readonly string _model;
    private readonly AiEffort _effort;
    private readonly string _system;
    private readonly List<BetaToolUnion> _tools;
    private readonly List<BetaMessageParam> _messages = new();

    /// <summary>Modèles qui acceptent le repli automatique côté serveur en cas de refus.</summary>
    private static readonly HashSet<string> FallbackModels = new(StringComparer.OrdinalIgnoreCase)
    {
        "claude-opus-5-5", "claude-opus-5", "claude-fable-5-2", "claude-fable-5-1", "claude-sonnet-5-5"
    };

    /// <summary>Modèles qui acceptent le paramètre d'effort.</summary>
    private static bool SupportsEffort(string model) =>
        model.StartsWith("claude-opus-5", StringComparison.OrdinalIgnoreCase) ||
        model.StartsWith("claude-sonnet-5", StringComparison.OrdinalIgnoreCase) ||
        model.StartsWith("claude-fable", StringComparison.OrdinalIgnoreCase) ||
        model.StartsWith("claude-haiku-5", StringComparison.OrdinalIgnoreCase) ||
        model.StartsWith("claude-opus-4-", StringComparison.OrdinalIgnoreCase);

    public ClaudeConversation(string apiKey, string model, AiEffort effort, string system, IReadOnlyList<AiToolDef> tools, string? baseUrl = null)
    {
        _client = baseUrl == null ? new AnthropicClient { ApiKey = apiKey } : new AnthropicClient { ApiKey = apiKey, BaseUrl = baseUrl };
        _model = model;
        _effort = effort;
        _system = system;
        _tools = tools.Select(ToTool).ToList();
    }

    private static BetaToolUnion ToTool(AiToolDef def)
    {
        var props = new Dictionary<string, JsonElement>();
        if (def.Schema.TryGetProperty("properties", out var p))
            foreach (var prop in p.EnumerateObject()) props[prop.Name] = prop.Value.Clone();
        var required = new List<string>();
        if (def.Schema.TryGetProperty("required", out var r))
            foreach (var x in r.EnumerateArray()) required.Add(x.GetString()!);
        return new BetaTool
        {
            Name = def.Name,
            Description = def.Description,
            InputSchema = new InputSchema { Properties = props, Required = required },
        };
    }

    public Task<AiReply> SendUserAsync(string text, CancellationToken ct)
    {
        _messages.Add(new BetaUserMessageParam { Content = text });
        return CallAsync(ct);
    }

    public Task<AiReply> SendToolResultsAsync(IReadOnlyList<AiToolResult> results, CancellationToken ct)
    {
        // Tous les résultats dans un seul message utilisateur
        List<BetaContentBlockParam> blocks = new();
        foreach (var r in results)
            blocks.Add(new BetaToolResultBlockParam { ToolUseID = r.Call.Id, Content = r.Content, IsError = r.IsError });
        _messages.Add(new BetaUserMessageParam { Content = blocks });
        return CallAsync(ct);
    }

    private async Task<AiReply> CallAsync(CancellationToken ct)
    {
        var parameters = new MessageCreateParams
        {
            Model = _model,
            MaxTokens = 16000,
            System = _system,
            Messages = _messages.ToList(),
            Tools = _tools,
        };
        if (SupportsEffort(_model))
            parameters = parameters with
            {
                OutputConfig = new BetaOutputConfig
                {
                    Effort = _effort switch { AiEffort.Low => Effort.Low, AiEffort.High => Effort.High, _ => Effort.Medium }
                }
            };
        if (FallbackModels.Contains(_model))
            parameters = parameters with
            {
                // Si le modèle refuse une demande, un autre modèle reprend automatiquement
                Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(),
            };

        BetaMessage response;
        try
        {
            response = await _client.Beta.Messages.Create(parameters, ct);
        }
        catch (AnthropicApiException ex)
        {
            _messages.RemoveAt(_messages.Count - 1);
            throw new AiException(JsonHelpers.Friendly((int)ex.StatusCode, ex.Message), ex);
        }
        catch (OperationCanceledException)
        {
            _messages.RemoveAt(_messages.Count - 1);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or AnthropicException)
        {
            _messages.RemoveAt(_messages.Count - 1);
            throw new AiException("Impossible de joindre Claude. Vérifie ta connexion Internet. (" + ex.Message + ")", ex);
        }

        var reply = new AiReply();
        var assistant = new List<BetaContentBlockParam>();
        var content = response.Content.ToList();
        // Après un repli en cours de réponse, les blocs de réflexion et d'outils placés avant le dernier
        // bloc « fallback » ne sont pas renvoyés ; le bloc « fallback » reste à sa place.
        int lastFallback = content.FindLastIndex(b => b.TryPickFallback(out _));
        for (int i = 0; i < content.Count; i++)
        {
            var block = content[i];
            bool beforeFallback = i < lastFallback;
            if (block.TryPickText(out var text))
            {
                assistant.Add(new BetaTextBlockParam { Text = text.Text });
                if (!beforeFallback) reply.Text += text.Text;
            }
            else if (block.TryPickFallback(out var fb))
            {
                assistant.Add(new BetaFallbackBlockParam { From = new BetaFallbackInfoParam { Model = fb.From.Model }, To = new BetaFallbackInfoParam { Model = fb.To.Model } });
            }
            else if (beforeFallback)
            {
                continue;
            }
            else if (block.TryPickThinking(out var thinking))
            {
                assistant.Add(new BetaThinkingBlockParam { Thinking = thinking.Thinking, Signature = thinking.Signature });
            }
            else if (block.TryPickRedactedThinking(out var redacted))
            {
                assistant.Add(new BetaRedactedThinkingBlockParam { Data = redacted.Data });
            }
            else if (block.TryPickToolUse(out var toolUse))
            {
                assistant.Add(new BetaToolUseBlockParam { ID = toolUse.ID, Name = toolUse.Name, Input = toolUse.Input });
                reply.ToolCalls.Add(new AiToolCall(toolUse.ID, toolUse.Name, JsonSerializer.SerializeToElement(toolUse.Input)));
            }
        }

        var stop = response.StopReason?.ToString() ?? "";
        if (stop.Contains("refusal", StringComparison.OrdinalIgnoreCase))
        {
            reply.Notice = "Claude a refusé cette demande. Reformule-la autrement.";
            reply.ToolCalls.Clear();
            // La demande refusée n'est pas gardée dans l'historique
            _messages.RemoveAt(_messages.Count - 1);
            return reply;
        }
        if (stop.Contains("max_tokens", StringComparison.OrdinalIgnoreCase))
        {
            reply.Notice = "La réponse a été coupée car elle était trop longue. Demande une version plus courte, ou en plusieurs fois.";
            // Un appel d'outil coupé ne peut pas être exécuté
            reply.ToolCalls.Clear();
            assistant.RemoveAll(b => b.TryPickToolUse(out _));
        }
        if (assistant.Count == 0) assistant.Add(new BetaTextBlockParam { Text = "(réponse vide)" });
        _messages.Add(new BetaAssistantMessageParam { Content = assistant });
        return reply;
    }
}

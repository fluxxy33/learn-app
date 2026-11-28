using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StudyDesk.Core.Phone;
using StudyDesk.Core.Services;

namespace StudyDesk.Core.Ai;

/// <summary>Exécute les outils de StudyDesk pour un client MCP (Claude Desktop…).</summary>
public interface IMcpToolHost
{
    Task<(string Text, bool IsError)> CallAsync(string name, JsonElement arguments, CancellationToken ct);
}

/// <summary>
/// Serveur MCP (Model Context Protocol) sur l'entrée / la sortie standard : Claude Desktop lance « StudyDesk.exe --mcp »
/// et peut alors utiliser les outils de StudyDesk avec l'abonnement Claude de l'élève, sans clé API.
/// </summary>
public static class McpServer
{
    public const string ProtocolVersion = "2025-06-18";

    public static string Instructions =>
        """
        StudyDesk est l'application d'apprentissage de l'élève (collège, lycée ou études). Ces outils donnent accès à sa bibliothèque :
        matières, chapitres, documents de cours, diaporamas, paquets de fiches de révision et quiz, ainsi qu'à sa progression.
        Lis ses cours avec les outils avant d'en parler (commence par list_library pour connaître les identifiants).
        Quand il demande de créer des fiches, un quiz, un document ou un diaporama, crée-le vraiment avec l'outil, dans la bonne matière.
        Pour des fiches : une idée par fiche, question précise au recto, réponse courte au verso. Pour un quiz : varie les types de questions.
        Réponds en français, simplement, et aide l'élève à comprendre plutôt que de faire ses devoirs à sa place.
        """;

    public static async Task RunAsync(TextReader input, TextWriter output, IMcpToolHost host, string version, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(ct);
            if (line == null) break;
            if (line.Trim().Length == 0) continue;
            var response = await HandleAsync(line, host, version, ct);
            if (response != null)
            {
                await output.WriteLineAsync(response);
                await output.FlushAsync(ct);
            }
        }
    }

    /// <summary>Traite un message JSON-RPC et renvoie la réponse (null pour une notification).</summary>
    public static async Task<string?> HandleAsync(string line, IMcpToolHost host, string version, CancellationToken ct)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(line); }
        catch { return Error(null, -32700, "JSON invalide"); }
        if (msg is not JsonObject obj) return Error(null, -32600, "Requête invalide");
        var id = obj["id"]?.DeepClone();
        var method = obj["method"]?.GetValue<string>();
        if (method == null) return null; // réponse à une requête du serveur : ignorée
        var isNotification = !obj.ContainsKey("id");
        var p = obj["params"] as JsonObject;
        try
        {
            switch (method)
            {
                case "initialize":
                    var requested = p?["protocolVersion"]?.GetValue<string>();
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = string.IsNullOrEmpty(requested) ? ProtocolVersion : requested,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "studydesk", ["title"] = "StudyDesk", ["version"] = version },
                        ["instructions"] = Instructions
                    });
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    var tools = new JsonArray();
                    foreach (var t in StudyTools.AllDefinitions)
                        tools.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = JsonNode.Parse(t.Schema.GetRawText()) });
                    return Result(id, new JsonObject { ["tools"] = tools });
                case "tools/call":
                    var name = p?["name"]?.GetValue<string>() ?? "";
                    var args = p?["arguments"] is JsonNode a ? JsonHelpers.Parse(a.ToJsonString()) : JsonHelpers.EmptyObject();
                    var (text, isError) = await host.CallAsync(name, args, ct);
                    return Result(id, new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                        ["isError"] = isError
                    });
                case "resources/list":
                    return Result(id, new JsonObject { ["resources"] = new JsonArray() });
                case "prompts/list":
                    return Result(id, new JsonObject { ["prompts"] = new JsonArray() });
                default:
                    return isNotification ? null : Error(id, -32601, "Méthode inconnue : " + method);
            }
        }
        catch (Exception ex)
        {
            return isNotification ? null : Error(id, -32603, ex.Message);
        }
    }

    private static string Result(JsonNode? id, JsonNode result) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();

    private static string Error(JsonNode? id, int code, string message) =>
        new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }.ToJsonString();
}

/// <summary>Exécute les outils directement sur les fichiers du dernier profil ouvert (quand StudyDesk est fermé).</summary>
public sealed class LocalToolHost : IMcpToolHost
{
    private readonly string? _root;
    public LocalToolHost(string? root = null) => _root = root;

    public Task<(string Text, bool IsError)> CallAsync(string name, JsonElement arguments, CancellationToken ct)
    {
        // Les données sont relues à chaque appel, pour ne jamais écraser une modification faite ailleurs
        var pm = new ProfileManager(_root);
        var profile = pm.Index.Profiles.FirstOrDefault(p => p.Id == pm.Index.LastProfileId) ?? pm.Index.Profiles.FirstOrDefault();
        if (profile == null) return Task.FromResult(("Aucun profil StudyDesk : ouvre StudyDesk une première fois pour créer ton profil.", true));
        var store = new ProfileStore(profile, pm.ProfileFolder(profile));
        var tools = new StudyTools(store, null, store.Library.Ai.AllowWrite);
        var text = tools.Execute(new AiToolCall("mcp", name, arguments), out var isError);
        return Task.FromResult((text, isError));
    }
}

/// <summary>Informations du pont local, écrites par StudyDesk quand il est ouvert.</summary>
public sealed class BridgeInfo
{
    public int Port { get; set; }
    public string Token { get; set; } = "";
    public int ProcessId { get; set; }

    public static string PathIn(string root) => System.IO.Path.Combine(root, "pont-claude.json");
}

/// <summary>Passe par StudyDesk s'il est ouvert (les modifications apparaissent tout de suite), sinon travaille sur les fichiers.</summary>
public sealed class BridgeOrLocalToolHost : IMcpToolHost
{
    private readonly string _root;
    private readonly LocalToolHost _local;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(2) };

    public BridgeOrLocalToolHost(string? root = null)
    {
        _root = root ?? new ProfileManager().Root;
        _local = new LocalToolHost(root);
    }

    public async Task<(string Text, bool IsError)> CallAsync(string name, JsonElement arguments, CancellationToken ct)
    {
        var path = BridgeInfo.PathIn(_root);
        if (File.Exists(path))
        {
            try
            {
                var info = JsonSerializer.Deserialize<BridgeInfo>(File.ReadAllText(path), Json.Web);
                if (info != null && info.Port > 0)
                {
                    var body = new JsonObject { ["name"] = name, ["arguments"] = JsonNode.Parse(arguments.GetRawText()) };
                    var res = await _http.PostAsync($"http://127.0.0.1:{info.Port}/call?t={Uri.EscapeDataString(info.Token)}",
                        new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
                    if (res.IsSuccessStatusCode)
                    {
                        var json = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!;
                        return (json["text"]?.GetValue<string>() ?? "", json["isError"]?.GetValue<bool>() ?? false);
                    }
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // StudyDesk ne répond pas (fermé brutalement) : on travaille directement sur les fichiers
            }
        }
        return await _local.CallAsync(name, arguments, ct);
    }
}

/// <summary>
/// Pont local entre Claude Desktop et StudyDesk ouvert : écoute uniquement sur 127.0.0.1, protégé par un jeton.
/// </summary>
public sealed class LocalBridgeServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Func<string, JsonElement, Task<(string Text, bool IsError)>> _execute;
    private readonly string _infoPath;
    private readonly CancellationTokenSource _cts = new();
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    public int Port { get; }
    public event Action<string, bool>? ToolCalled;

    public LocalBridgeServer(string root, Func<string, JsonElement, Task<(string Text, bool IsError)>> execute)
    {
        _execute = execute;
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _infoPath = BridgeInfo.PathIn(root);
        Directory.CreateDirectory(root);
        File.WriteAllText(_infoPath, JsonSerializer.Serialize(new BridgeInfo { Port = Port, Token = Token, ProcessId = Environment.ProcessId }, Json.Web));
        _ = Loop();
    }

    private async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { break; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        var req = await HttpRequest.ReadAsync(stream, _cts.Token);
                        if (req == null) return;
                        HttpResponse res;
                        if (req.Query.GetValueOrDefault("t") != Token) res = HttpResponse.Text(403, "Accès refusé");
                        else if (req.Method == "POST" && req.Path == "/call")
                        {
                            var body = JsonNode.Parse(req.Body) as JsonObject ?? new JsonObject();
                            var name = body["name"]?.GetValue<string>() ?? "";
                            var args = body["arguments"] is JsonNode a ? JsonHelpers.Parse(a.ToJsonString()) : JsonHelpers.EmptyObject();
                            var (text, isError) = await _execute(name, args);
                            ToolCalled?.Invoke(name, isError);
                            res = HttpResponse.Json(200, new JsonObject { ["text"] = text, ["isError"] = isError }.ToJsonString());
                        }
                        else res = HttpResponse.Text(404, "Introuvable");
                        await res.WriteAsync(stream, _cts.Token);
                    }
                    catch { /* connexion interrompue */ }
                }
            });
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
        try
        {
            // On n'efface le fichier que s'il est toujours le nôtre
            if (File.Exists(_infoPath) && File.ReadAllText(_infoPath).Contains(Token)) File.Delete(_infoPath);
        }
        catch { }
    }
}

/// <summary>Ajoute StudyDesk dans la configuration de Claude Desktop (claude_desktop_config.json) sans toucher au reste.</summary>
public static class ClaudeDesktopConfig
{
    public const string ServerName = "studydesk";

    /// <summary>Emplacements possibles du fichier de configuration de Claude Desktop sous Windows.</summary>
    public static List<string> CandidatePaths()
    {
        var list = new List<string>();
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // Version installée depuis le Microsoft Store (application empaquetée)
        var packages = System.IO.Path.Combine(local, "Packages");
        if (Directory.Exists(packages))
            foreach (var dir in Directory.GetDirectories(packages, "Claude_*"))
                list.Add(System.IO.Path.Combine(dir, "LocalCache", "Roaming", "Claude", "claude_desktop_config.json"));
        list.Add(System.IO.Path.Combine(roaming, "Claude", "claude_desktop_config.json"));
        return list;
    }

    public static string Snippet(string exePath) =>
        new JsonObject { ["mcpServers"] = new JsonObject { [ServerName] = Entry(exePath) } }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    private static JsonObject Entry(string exePath) => new() { ["command"] = exePath, ["args"] = new JsonArray("--mcp") };

    /// <summary>Renvoie la configuration avec StudyDesk ajouté (ou mis à jour), en gardant les autres réglages.</summary>
    public static string Merge(string? existingJson, string exePath)
    {
        JsonObject root;
        try { root = string.IsNullOrWhiteSpace(existingJson) ? new JsonObject() : JsonNode.Parse(existingJson) as JsonObject ?? new JsonObject(); }
        catch (JsonException) { throw new InvalidDataException("Le fichier de configuration de Claude Desktop n'est pas un JSON valide. Corrige-le ou ajoute StudyDesk à la main."); }
        if (root["mcpServers"] is not JsonObject servers)
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }
        servers[ServerName] = Entry(exePath);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public static bool IsInstalled(string json, string exePath)
    {
        try
        {
            var cmd = JsonNode.Parse(json)?["mcpServers"]?[ServerName]?["command"]?.GetValue<string>();
            return cmd != null && string.Equals(System.IO.Path.GetFullPath(cmd), System.IO.Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static string Remove(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? new JsonObject();
        (root["mcpServers"] as JsonObject)?.Remove(ServerName);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using StudyDesk.Core.Ai;
using StudyDesk.Core.Models;
using StudyDesk.Core.Services;

namespace StudyDesk.Tests;

/// <summary>Faux serveur d'IA : renvoie des réponses préparées et garde les requêtes reçues.</summary>
public sealed class FakeAiServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Queue<string> _responses;
    public List<(string Path, string Body, string Headers)> Requests { get; } = new();
    public string Url { get; }

    public FakeAiServer(params string[] responses)
    {
        _responses = new Queue<string>(responses);
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Url = $"http://127.0.0.1:{port}";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = Loop();
    }

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); } catch { return; }
            using var reader = new StreamReader(ctx.Request.InputStream);
            var body = await reader.ReadToEndAsync();
            var headers = string.Join("\n", ctx.Request.Headers.AllKeys.Select(k => $"{k}: {ctx.Request.Headers[k]}"));
            Requests.Add((ctx.Request.Url!.PathAndQuery, body, headers));
            var resp = _responses.Count > 0 ? _responses.Dequeue() : "{}";
            var bytes = Encoding.UTF8.GetBytes(resp);
            ctx.Response.ContentType = "application/json";
            ctx.Response.StatusCode = resp.StartsWith("{\"error_status\":") ? 401 : 200;
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        }
    }

    public void Dispose() => _listener.Close();
}

public class AiTests
{
    private static ProfileStore NewStore(TempDir tmp)
    {
        var pm = new ProfileManager(tmp.Path);
        return TestData.Seeded(pm.Open(pm.Create("Léa")));
    }

    private static AiToolCall Call(string name, string json) => new("t1", name, JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void Tools_Create_And_Read_Content()
    {
        using var tmp = new TempDir();
        var store = NewStore(tmp);
        var tools = new StudyTools(store, null, allowWrite: true);

        var r = tools.Execute(Call("create_document", """{"title":"La photosynthèse","subject":"SVT","chapter":"Les plantes","content":"# La photosynthèse\n\nLes plantes fabriquent du **glucose**.\n\nChlorophylle : pigment vert des feuilles."}"""), out var err);
        Assert.False(err, r);
        var doc = store.ItemsOf(ItemKind.Document).Single(i => i.Title == "La photosynthèse");
        Assert.Contains("glucose", tools.Execute(Call("read_item", $$"""{"item_id":"{{doc.Id}}"}"""), out _));
        Assert.Contains(store.GetSubject(doc.SubjectId)!.Chapters, c => c.Name == "Les plantes");

        r = tools.Execute(Call("create_flashcards", """{"title":"Photosynthèse","subject":"SVT","cards":[{"front":"Pigment vert ?","back":"Chlorophylle"},{"front":"","back":"vide"}]}"""), out err);
        Assert.False(err, r);
        var deck = store.ItemsOf(ItemKind.Deck).Single(i => i.Title == "Photosynthèse");
        Assert.Single(store.LoadDeck(deck.Id).Cards);

        r = tools.Execute(Call("create_quiz", """
            {"title":"Quiz SVT","subject":"SVT","exam_mode":true,"questions":[
              {"type":"MultipleChoice","prompt":"Produit ?","choices":[{"text":"Glucose","correct":true},{"text":"Sel","correct":false}]},
              {"type":"Numeric","prompt":"2+2","numeric_answer":4},
              {"type":"Ordering","prompt":"Ordre","items":["a","b","c"]},
              {"type":"Categorize","prompt":"Classe","pairs":[{"left":"chat","right":"Animal"},{"left":"rose","right":"Plante"}]},
              {"type":"WordOrder","prompt":"Phrase","sentence":"The cat is black."},
              {"type":"FillBlanks","cloze_text":"La [chlorophylle] est verte."},
              {"type":"MultipleChoice","prompt":"Incomplète"}]}
            """), out err);
        Assert.False(err, r);
        Assert.Contains("ignorées", r);
        var quiz = store.LoadQuiz(store.ItemsOf(ItemKind.Quiz).Single(i => i.Title == "Quiz SVT").Id);
        Assert.Equal(6, quiz.Questions.Count);
        Assert.True(quiz.ExamMode);

        r = tools.Execute(Call("create_slideshow", """{"title":"Exposé","subject":"SVT","theme":"labo","slides":[{"title":"Intro","bullets":["Un","Deux"],"notes":"Bonjour"},{"title":"Partie 1","section":true}]}"""), out err);
        Assert.False(err, r);
        var show = store.LoadSlideshow(store.ItemsOf(ItemKind.Slideshow).Single(i => i.Title == "Exposé").Id);
        Assert.Equal(3, show.Slides.Count);
        Assert.Equal("labo", show.ThemeId);
        Assert.Equal("Bonjour", show.Slides[1].Notes);

        Assert.Contains("La photosynthèse", tools.Execute(Call("list_library", "{}"), out _));
        Assert.Contains("chlorophylle", tools.Execute(Call("search", """{"query":"Chlorophylle"}"""), out _).ToLowerInvariant());
        Assert.Contains("Aujourd'hui", tools.Execute(Call("get_progress", "{}"), out _));

        r = tools.Execute(Call("append_to_document", $$"""{"item_id":"{{doc.Id}}","content":"## Résumé\n\nLa lumière est indispensable."}"""), out err);
        Assert.False(err, r);
        Assert.Contains("indispensable", File.ReadAllText(DefaultContent.SeedPath(store, doc.Id)));
    }

    [Fact]
    public void Tools_Errors_And_Read_Only()
    {
        using var tmp = new TempDir();
        var store = NewStore(tmp);
        var ro = new StudyTools(store, null, allowWrite: false);
        Assert.DoesNotContain(ro.Definitions, d => d.Name == "create_quiz");
        ro.Execute(Call("create_quiz", """{"title":"x","subject":"y","questions":[]}"""), out var err);
        Assert.True(err);
        var rw = new StudyTools(store, null, allowWrite: true);
        var msg = rw.Execute(Call("read_item", """{"item_id":"inexistant"}"""), out err);
        Assert.True(err);
        Assert.Contains("list_library", msg);
        rw.Execute(Call("outil_inconnu", "{}"), out err);
        Assert.True(err);
        // Tous les schémas sont des objets JSON valides
        foreach (var d in rw.Definitions) Assert.Equal("object", d.Schema.GetProperty("type").GetString());
    }

    [Fact]
    public async Task Claude_Tool_Loop_With_Official_Sdk()
    {
        using var tmp = new TempDir();
        var store = NewStore(tmp);
        using var server = new FakeAiServer(
            """{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"thinking","thinking":"","signature":"sig123"},{"type":"tool_use","id":"toolu_1","name":"create_flashcards","input":{"title":"Capitales","subject":"Géographie","cards":[{"front":"France","back":"Paris"}]}}],"stop_reason":"tool_use","stop_sequence":null,"usage":{"input_tokens":10,"output_tokens":5}}""",
            """{"id":"msg_2","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"text","text":"J'ai créé 1 fiche."}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":20,"output_tokens":5}}""");
        var tools = new StudyTools(store, null, true);
        var settings = new AiSettings { Provider = AiProvider.Claude, BaseUrl = server.Url };
        var conv = AiConversationFactory.Create(settings, "sk-test", StudyAssistant.SystemPrompt(store), tools.Definitions);
        var assistant = new StudyAssistant(conv, tools);
        var events = new List<StudyToolEvent>();
        assistant.ToolUsed += events.Add;
        var reply = await assistant.AskAsync("Fais-moi une fiche", CancellationToken.None);

        Assert.Equal("J'ai créé 1 fiche.", reply.Text);
        Assert.Single(events);
        Assert.Contains(store.ItemsOf(ItemKind.Deck), i => i.Title == "Capitales");
        Assert.Equal(2, server.Requests.Count);
        var first = JsonDocument.Parse(server.Requests[0].Body).RootElement;
        Assert.Equal("claude-opus-5-5", first.GetProperty("model").GetString());
        Assert.Equal("default", first.GetProperty("fallbacks").GetString());
        Assert.Equal("medium", first.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.True(first.GetProperty("tools").GetArrayLength() >= 10);
        Assert.Contains("server-side-fallback-2026-07-01", server.Requests[0].Headers);
        Assert.Contains("sk-test", server.Requests[0].Headers);
        // Deuxième requête : réflexion renvoyée telle quelle + résultat d'outil
        var second = JsonDocument.Parse(server.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal(3, second.GetArrayLength());
        var assistantBlocks = second[1].GetProperty("content");
        Assert.Equal("thinking", assistantBlocks[0].GetProperty("type").GetString());
        Assert.Equal("sig123", assistantBlocks[0].GetProperty("signature").GetString());
        Assert.Equal("tool_result", second[2].GetProperty("content")[0].GetProperty("type").GetString());
        Assert.Equal("toolu_1", second[2].GetProperty("content")[0].GetProperty("tool_use_id").GetString());
    }

    [Fact]
    public async Task OpenAI_Tool_Loop()
    {
        using var tmp = new TempDir();
        var store = NewStore(tmp);
        using var server = new FakeAiServer(
            """{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"list_library","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}""",
            """{"choices":[{"message":{"role":"assistant","content":"Tu as 8 matières."},"finish_reason":"stop"}]}""");
        var tools = new StudyTools(store, null, true);
        var conv = AiConversationFactory.Create(new AiSettings { Provider = AiProvider.OpenAI, Model = "gpt-test", BaseUrl = server.Url + "/v1" }, "sk-openai", "système", tools.Definitions);
        var reply = await new StudyAssistant(conv, tools).AskAsync("Mes matières ?", CancellationToken.None);
        Assert.Equal("Tu as 8 matières.", reply.Text);
        Assert.Equal("/v1/chat/completions", server.Requests[0].Path);
        Assert.Contains("Bearer sk-openai", server.Requests[0].Headers);
        var msgs = JsonDocument.Parse(server.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal("tool", msgs[3].GetProperty("role").GetString());
        Assert.Equal("call_1", msgs[3].GetProperty("tool_call_id").GetString());
        Assert.Contains("Mathématiques", msgs[3].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Gemini_Tool_Loop()
    {
        using var tmp = new TempDir();
        var store = NewStore(tmp);
        using var server = new FakeAiServer(
            """{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"name":"get_progress","args":{}},"thoughtSignature":"abc"}]},"finishReason":"STOP"}]}""",
            """{"candidates":[{"content":{"role":"model","parts":[{"text":"Révise l'anglais."}]},"finishReason":"STOP"}]}""");
        var tools = new StudyTools(store, null, true);
        var conv = AiConversationFactory.Create(new AiSettings { Provider = AiProvider.Gemini, Model = "gemini-test", BaseUrl = server.Url + "/v1beta" }, "g-key", "système", tools.Definitions);
        var reply = await new StudyAssistant(conv, tools).AskAsync("Quoi réviser ?", CancellationToken.None);
        Assert.Equal("Révise l'anglais.", reply.Text);
        Assert.Equal("/v1beta/models/gemini-test:generateContent", server.Requests[0].Path);
        Assert.Contains("g-key", server.Requests[0].Headers);
        var first = JsonDocument.Parse(server.Requests[0].Body).RootElement;
        Assert.DoesNotContain("additionalProperties", first.GetProperty("tools").GetRawText());
        var contents = JsonDocument.Parse(server.Requests[1].Body).RootElement.GetProperty("contents");
        Assert.Equal("abc", contents[1].GetProperty("parts")[0].GetProperty("thoughtSignature").GetString());
        Assert.Equal("get_progress", contents[2].GetProperty("parts")[0].GetProperty("functionResponse").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Errors_Are_Friendly_And_History_Rolled_Back()
    {
        using var tmp = new TempDir();
        var store = NewStore(tmp);
        using var server = new FakeAiServer(
            """{"error_status":401,"error":{"message":"Incorrect API key"}}""",
            """{"choices":[{"message":{"role":"assistant","content":"OK"},"finish_reason":"stop"}]}""");
        var tools = new StudyTools(store, null, true);
        var conv = AiConversationFactory.Create(new AiSettings { Provider = AiProvider.Mistral, BaseUrl = server.Url + "/v1" }, "bad", "s", tools.Definitions);
        var ex = await Assert.ThrowsAsync<AiException>(() => conv.SendUserAsync("bonjour", CancellationToken.None));
        Assert.Contains("Clé API refusée", ex.Message);
        var ok = await conv.SendUserAsync("bonjour", CancellationToken.None);
        Assert.Equal("OK", ok.Text);
        var msgs = JsonDocument.Parse(server.Requests[1].Body).RootElement.GetProperty("messages");
        Assert.Equal(2, msgs.GetArrayLength()); // système + un seul message utilisateur
        Assert.Throws<AiException>(() => AiConversationFactory.Create(new AiSettings { Provider = AiProvider.Claude }, "", "s", tools.Definitions));
    }
}

public class AnkiTests
{
    private static string MakeApkg(string dir, bool modern)
    {
        var db = Path.Combine(dir, "col.db");
        using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
        {
            con.Open();
            var cmd = con.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE col (id integer, models text, decks text);
                CREATE TABLE notes (id integer, mid integer, flds text);
                INSERT INTO col VALUES (1, '{"100":{"type":0},"200":{"type":1}}', '{"1":{"name":"Default"},"55":{"name":"Géo::Capitales"}}');
                INSERT INTO notes VALUES (1, 100, 'France' || char(31) || '<b>Paris</b><br>capitale&nbsp;française');
                INSERT INTO notes VALUES (2, 100, 'Japon<img src="tokyo.jpg">' || char(31) || 'Tokyo [sound:t.mp3]');
                INSERT INTO notes VALUES (3, 200, 'Le roi {{c1::Louis XVI}} meurt en {{c2::1793::année}}.' || char(31) || '');
                INSERT INTO notes VALUES (4, 100, '' || char(31) || '');
                """;
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var apkg = Path.Combine(dir, modern ? "moderne.apkg" : "ancien.apkg");
        using (var zip = System.IO.Compression.ZipFile.Open(apkg, System.IO.Compression.ZipArchiveMode.Create))
        {
            if (modern)
            {
                var e = zip.CreateEntry("collection.anki21b");
                using (var s = e.Open())
                using (var z = new ZstdSharp.CompressionStream(s))
                    z.Write(File.ReadAllBytes(db));
                // Ancien fichier « factice » que les versions récentes ajoutent
                var old = zip.CreateEntry("collection.anki2");
                using (var os = old.Open()) os.Write(new byte[] { 1, 2, 3 });
            }
            else { var ce = zip.CreateEntry("collection.anki2"); using (var cs = ce.Open()) cs.Write(File.ReadAllBytes(db)); }
            var media = zip.CreateEntry("media");
            using (var ms = media.Open()) ms.Write(Encoding.UTF8.GetBytes("""{"0":"tokyo.jpg"}"""));
            var img = zip.CreateEntry("0");
            using (var imgs = img.Open()) imgs.Write(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 });
        }
        return apkg;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Imports_Anki_Package(bool modern)
    {
        using var tmp = new TempDir();
        var pm = new ProfileManager(tmp.Path);
        var store = pm.Open(pm.Create("A"));
        var apkg = MakeApkg(tmp.Path, modern);
        var data = AnkiImporter.Read(apkg);
        Assert.Equal("Géo › Capitales", data.Title);
        Assert.Equal(2, data.Cards.Count);
        Assert.Equal("Paris\ncapitale française", data.Cards[0].Back);
        Assert.Equal("tokyo.jpg", data.Cards[1].FrontImage);
        Assert.Equal("Tokyo", data.Cards[1].Back);
        Assert.Single(data.Clozes);
        Assert.Equal(1, data.Skipped);

        var subject = store.Library.Subjects[0];
        var (deck, quiz, cards, clozes) = AnkiImporter.Import(store, apkg, subject.Id, null);
        Assert.Equal(3, cards);
        var d = store.LoadDeck(deck!.Id);
        Assert.NotNull(d.Cards[1].FrontImage);
        Assert.True(File.Exists(store.MediaPath(d.Cards[1].FrontImage!)));
        Assert.Equal("Le roi […] meurt en [… année].", d.Cards[2].Front);
        var q = store.LoadQuiz(quiz!.Id).Questions.Single();
        Assert.Equal("Le roi [Louis XVI] meurt en [1793].", q.ClozeText);
        Assert.Equal(1, QuizGrader.GradeFillBlanks(q, new[] { "louis xvi", "1793" }, out _));
    }
}

public class McpTests
{
    [Fact]
    public async Task Mcp_Protocol_Over_Stdio()
    {
        using var tmp = new TempDir();
        var pm = new ProfileManager(tmp.Path);
        pm.Create("Léa");
        var input = new StringReader(string.Join("\n",
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"claude-ai","version":"1"}}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"create_flashcards","arguments":{"title":"MCP","subject":"Anglais","cards":[{"front":"cat","back":"chat"}]}}}""",
            """{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"read_item","arguments":{"item_id":"nope"}}}""",
            """{"jsonrpc":"2.0","id":5,"method":"inconnue"}""",
            "pas du json"));
        var output = new StringWriter();
        await McpServer.RunAsync(input, output, new LocalToolHost(tmp.Path), "1.3.0", CancellationToken.None);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal(6, lines.Count); // la notification n'a pas de réponse
        Assert.Equal("2025-06-18", lines[0].GetProperty("result").GetProperty("protocolVersion").GetString());
        Assert.Equal("studydesk", lines[0].GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        var tools = lines[1].GetProperty("result").GetProperty("tools");
        Assert.True(tools.GetArrayLength() >= 12);
        Assert.Equal("object", tools[0].GetProperty("inputSchema").GetProperty("type").GetString());
        Assert.False(lines[2].GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.True(lines[3].GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Equal(-32601, lines[4].GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(-32700, lines[5].GetProperty("error").GetProperty("code").GetInt32());
        var store = new ProfileManager(tmp.Path);
        var s = store.Open(store.Index.Profiles[0]);
        Assert.Contains(s.ItemsOf(ItemKind.Deck), i => i.Title == "MCP");
    }

    [Fact]
    public async Task Bridge_Routes_Calls_To_Running_App()
    {
        using var tmp = new TempDir();
        new ProfileManager(tmp.Path).Create("Léa");
        var calls = new List<string>();
        using (var bridge = new LocalBridgeServer(tmp.Path, (name, args) =>
               {
                   calls.Add(name + args.GetRawText());
                   return Task.FromResult(("depuis l'application", false));
               }))
        {
            Assert.True(File.Exists(BridgeInfo.PathIn(tmp.Path)));
            var host = new BridgeOrLocalToolHost(tmp.Path);
            var (text, err) = await host.CallAsync("list_library", JsonDocument.Parse("""{"subject":"Maths"}""").RootElement, CancellationToken.None);
            Assert.Equal("depuis l'application", text);
            Assert.False(err);
            Assert.Single(calls);
            Assert.Contains("Maths", calls[0]);
        }
        Assert.False(File.Exists(BridgeInfo.PathIn(tmp.Path)));
        // Application fermée : on travaille sur les fichiers
        var (local, _) = await new BridgeOrLocalToolHost(tmp.Path).CallAsync("list_library", JsonDocument.Parse("{}").RootElement, CancellationToken.None);
        Assert.Contains("Mathématiques", local);
    }

    [Fact]
    public void Claude_Desktop_Install_And_Diagnose()
    {
        using var tmp = new TempDir();
        var roaming = Path.Combine(tmp.Path, "Roaming");
        var local = Path.Combine(tmp.Path, "Local");
        var store = Path.Combine(local, "Packages", "Claude_pzs8sxrjxfjjc", "LocalCache", "Roaming", "Claude");
        Directory.CreateDirectory(store);
        File.WriteAllText(Path.Combine(store, "claude_desktop_config.json"), "{\"a\":1}{\"mcpServers\":{}}");
        var exe = Path.Combine(tmp.Path, "StudyDesk.exe");
        File.WriteAllText(exe, "");
        Assert.Contains("JSON INVALIDE", ClaudeDesktopConfig.Diagnose(exe, roaming, local));
        var written = ClaudeDesktopConfig.InstallEverywhere(exe, roaming, local);
        Assert.Equal(2, written.Count); // installation classique + Microsoft Store
        Assert.True(File.Exists(Path.Combine(store, "claude_desktop_config.json.avant-studydesk")));
        var report = ClaudeDesktopConfig.Diagnose(exe, roaming, local);
        Assert.DoesNotContain("INVALIDE", report);
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(report, "StudyDesk présent").Count);
        Directory.CreateDirectory(Path.Combine(roaming, "Claude", "logs"));
        File.WriteAllText(Path.Combine(roaming, "Claude", "logs", "mcp-server-studydesk.log"), "spawn ENOENT\n");
        Assert.Contains("spawn ENOENT", ClaudeDesktopConfig.Diagnose(exe, roaming, local));
    }

    [Fact]
    public void Claude_Desktop_Config_Merge_Keeps_Other_Settings()
    {
        var existing = """{"mcpServers":{"autre":{"command":"x.exe"}},"globalShortcut":"Ctrl+Space"}""";
        var merged = ClaudeDesktopConfig.Merge(existing, @"C:\Apps\StudyDesk.exe");
        var root = JsonDocument.Parse(merged).RootElement;
        Assert.Equal("Ctrl+Space", root.GetProperty("globalShortcut").GetString());
        Assert.Equal("x.exe", root.GetProperty("mcpServers").GetProperty("autre").GetProperty("command").GetString());
        Assert.Equal(@"C:\Apps\StudyDesk.exe", root.GetProperty("mcpServers").GetProperty("studydesk").GetProperty("command").GetString());
        Assert.Equal("--mcp", root.GetProperty("mcpServers").GetProperty("studydesk").GetProperty("args")[0].GetString());
        Assert.Contains("studydesk", ClaudeDesktopConfig.Merge(null, "a.exe"));
        Assert.DoesNotContain("studydesk", ClaudeDesktopConfig.Remove(merged));
        Assert.Throws<InvalidDataException>(() => ClaudeDesktopConfig.Merge("{pas valide", "a.exe"));
        // Bloc collé à côté du contenu existant + virgule en trop : réparé, rien n'est perdu
        var broken = "{\"globalShortcut\":\"Ctrl+Space\",}\n{\n  \"mcpServers\": { \"autre\": { \"command\": \"x.exe\" } }\n}";
        var repaired = JsonDocument.Parse(ClaudeDesktopConfig.Merge(broken, "a.exe")).RootElement;
        Assert.Equal("Ctrl+Space", repaired.GetProperty("globalShortcut").GetString());
        Assert.Equal("x.exe", repaired.GetProperty("mcpServers").GetProperty("autre").GetProperty("command").GetString());
        Assert.Equal("a.exe", repaired.GetProperty("mcpServers").GetProperty("studydesk").GetProperty("command").GetString());
    }
}

using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StudyDesk.Core.Models;
using StudyDesk.Core.Services;
using StudyDesk.Helpers;
using StudyDesk.Themes;
using StudyDesk.Views;

namespace StudyDesk.Services;

/// <summary>
/// Autotest lancé avec « StudyDesk.exe --selftest » (utilisé par la compilation automatique) :
/// ouvre chaque écran avec des données d'exemple, fait des captures et note les erreurs.
/// </summary>
public static class SelfTest
{
    public static readonly List<string> Errors = new();
    private static readonly StringBuilder Report = new();
    private static string _out = "";

    public static async Task RunAsync(MainWindow main)
    {
        _out = Environment.GetEnvironmentVariable("STUDYDESK_SELFTEST_OUT") ?? Path.Combine(Environment.CurrentDirectory, "selftest");
        Directory.CreateDirectory(_out);
        await Wait(1500);
        var store = AppState.Store;
        await Check("00-profil-neuf-vide", () =>
        {
            if (store.Library.Items.Count != 0 || store.Library.Exams.Count != 0) throw new Exception("Un nouveau profil devrait être vide");
        });
        await Step("00-accueil-vide", () => main.NavigateTo("home"), main);
        await Step("00b-reglages-couleur", () => main.NavigateTo("settings"), main);
        DefaultContent.SeedExamples(store);
        var doc = store.ItemsOf(ItemKind.Document).First();
        var deck = store.ItemsOf(ItemKind.Deck).First();
        var quiz = store.ItemsOf(ItemKind.Quiz).First();
        var show = store.ItemsOf(ItemKind.Slideshow).First();

        // Quelques révisions pour avoir des statistiques
        var d = store.LoadDeck(deck.Id);
        var rnd = new Random(3);
        for (int day = 12; day >= 1; day--)
            foreach (var c in d.Cards.Take(rnd.Next(2, 8)))
            {
                var t = DateTime.Now.AddDays(-day);
                Srs.Apply(c, (ReviewGrade)rnd.Next(0, 4), t);
                store.Stats.Reviews.Add(new ReviewLogEntry { DeckId = deck.Id, CardId = c.Id, Time = t, Grade = ReviewGrade.Good });
            }
        store.SaveDeck(d);
        store.Stats.QuizResults.Add(new QuizResult { QuizId = quiz.Id, Time = DateTime.Now.AddDays(-2), Score = 4, Max = 5 });
        store.Stats.Sessions.Add(new StudySession { Start = DateTime.Now.AddDays(-1), Minutes = 50 });
        store.SaveStats();

        await Step("01-accueil", () => main.NavigateTo("home"), main);
        await Step("02-bibliotheque", () => main.NavigateTo("library"), main);
        await Step("03-reviser", () => main.NavigateTo("review"), main);
        await Step("04-quiz", () => main.NavigateTo("quiz"), main);
        await Step("05-statistiques", () => main.NavigateTo("stats"), main);
        await Step("06-tutoriels", () => main.NavigateTo("tutorials"), main);
        await Step("07-tutoriel-expose", () => main.Navigate(new TutorialsView("expose")), main);
        await Step("08-reglages", () => main.NavigateTo("settings"), main);

        await Step("10-document", () => ItemActions.Open(doc), main);
        await Check("10b-document-enregistrement", () =>
        {
            if (main.CurrentPage is not DocumentEditorView) throw new Exception("L'éditeur de document n'est pas ouvert");
            ((IPage)main.CurrentPage).OnLeave();
            var loaded = DocumentIO.Load(store, doc);
            var outline = DocumentIO.Outline(loaded);
            var cards = Converters.CardsFromOutline(outline);
            var questions = Converters.QuizFromOutline(outline);
            if (!File.Exists(store.ContentPath(doc))) throw new Exception("Fichier .sdoc absent");
            if (!File.ReadAllText(store.DocumentHtmlPath(doc.Id)).Contains("<h1>")) throw new Exception("HTML sans titre");
            if (cards.Count < 3) throw new Exception($"Seulement {cards.Count} fiches générées");
            if (!questions.Any(q => q.Type == QuestionType.FillBlanks)) throw new Exception("Aucun texte à trous généré");
            Log($"   document : {outline.Count} blocs, {cards.Count} fiches, {questions.Count} questions");
            // Image + tableau : aller-retour d'enregistrement
            var bmp = new RenderTargetBitmap(64, 48, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (var ctx = dv.RenderOpen()) ctx.DrawRectangle(Brushes.OrangeRed, null, new Rect(0, 0, 64, 48));
            bmp.Render(dv);
            loaded.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Image { Source = bmp, Width = 64 }));
            loaded.Blocks.Add(DocStyles.CreateBox("Test"));
            DocumentIO.Save(store, doc, loaded);
            var again = DocumentIO.Load(store, doc);
            var hasImage = again.Blocks.OfType<BlockUIContainer>().Any(b => b.Child is System.Windows.Controls.Image);
            if (!hasImage) throw new Exception("L'image n'a pas été conservée à l'enregistrement");
            if (!File.ReadAllText(store.DocumentHtmlPath(doc.Id)).Contains("data:image")) throw new Exception("Image absente du HTML");
        });
        await Step("11-document-rouvert", () => { main.GoBack(); ItemActions.Open(doc); }, main);
        await Step("12-diaporama", () => { main.GoBack(); ItemActions.Open(show); }, main);
        await Check("12b-presentation", async () =>
        {
            var s = store.LoadSlideshow(show.Id);
            var w = new PresenterWindow(s, 1) { WindowState = WindowState.Normal, Width = 1280, Height = 720, Topmost = false };
            w.Show();
            await Wait(900);
            Capture(w, "12b-presentation");
            w.Close();
        });
        await Step("13-fiches", () => { main.GoBack(); ItemActions.Open(deck); }, main);
        await Step("14-seance-revision", () => { main.GoBack(); ReviewSessionView.StartPractice(deck.Id); }, main);
        await Step("15-quiz-editeur", () => { main.GoBack(); ItemActions.Open(quiz); }, main);
        await Step("16-quiz-joueur", () => { main.GoBack(); QuizPlayerView.Start(quiz); }, main);
        await Step("17-telephone", () => { main.GoBack(); main.NavigateTo("phone"); }, main);
        await Step("17c-telephone-active", () => (main.CurrentPage as PhoneView)?.Start(null), main);
        AppState.StopPhone();
        await Check("17b-telephone-serveur", async () =>
        {
            var server = new Core.Phone.PhoneServer(store, f => Application.Current.Dispatcher.InvokeAsync(f).Task, "selftest");
            server.Start(0, "127.0.0.1");
            using var http = new System.Net.Http.HttpClient();
            var json = await http.GetStringAsync($"http://127.0.0.1:{server.Port}/api/data?t=selftest");
            var html = await http.GetStringAsync($"http://127.0.0.1:{server.Port}/api/doc/{doc.Id}?t=selftest");
            server.Dispose();
            if (!json.Contains("\"decks\"") || !html.Contains("Pythagore")) throw new Exception("Réponse du serveur incomplète");
        });

        // Nouveautés 1.1 : catalogue, nouveaux types de quiz, thèmes décorés, écrire la réponse
        await Step("40-catalogue", () => { main.GoBack(); main.NavigateTo("catalog"); }, main);
        LibraryItem? solarQuiz = null, solarDeck = null;
        await Check("40b-catalogue-import", () =>
        {
            foreach (var pack in ContentPacks.All)
            {
                var (dk, qz) = ContentPacks.Import(store, pack);
                if (pack.Id == "systeme-solaire") { solarQuiz = qz; solarDeck = dk; }
            }
            Log($"   catalogue : {ContentPacks.All.Count} contenus importés");
        });
        await Step("41-quiz-nouveaux-types-editeur", () =>
        {
            var q = store.LoadQuiz(solarQuiz!.Id);
            q.ShuffleQuestions = false;
            q.Questions = q.Questions.OrderByDescending(x => x.Type == QuestionType.Ordering).ToList();
            store.SaveQuiz(q);
            ItemActions.Open(solarQuiz!);
        }, main);
        await Step("42-quiz-remettre-dans-ordre", () => { main.GoBack(); QuizPlayerView.Start(solarQuiz!); }, main);
        await Step("43-quiz-classer", () =>
        {
            main.GoBack();
            var q = store.LoadQuiz(solarQuiz!.Id);
            q.Questions = q.Questions.OrderByDescending(x => x.Type == QuestionType.Categorize).ToList();
            q.SecondsPerQuestion = 30;
            store.SaveQuiz(q);
            QuizPlayerView.Start(solarQuiz!);
        }, main);
        await Step("44-quiz-phrase", () =>
        {
            main.GoBack();
            var vocab = store.ItemsOf(ItemKind.Quiz).First(i => i.Title.StartsWith("Vocabulaire anglais"));
            var q = store.LoadQuiz(vocab.Id);
            q.ShuffleQuestions = false;
            q.ExamMode = true;
            q.Questions = q.Questions.OrderByDescending(x => x.Type == QuestionType.WordOrder).ToList();
            store.SaveQuiz(q);
            QuizPlayerView.Start(vocab);
        }, main);
        await Step("45-ecrire-la-reponse", () => { main.GoBack(); ReviewSessionView.StartTyping(solarDeck!.Id); }, main);
        foreach (var themeId in new[] { "cahier", "tableau", "minuit", "histoire" })
        {
            await Step("46-theme-" + themeId, () =>
            {
                main.GoBack();
                var s = store.LoadSlideshow(show.Id);
                s.ThemeId = themeId;
                store.SaveSlideshow(s);
                ItemActions.Open(show);
            }, main);
        }
        main.GoBack();
        await Check("47-themes-rendu", () =>
        {
            var s = store.LoadSlideshow(show.Id);
            foreach (var t in SlideThemes.All)
            {
                var canvas = SlideRenderer.Render(s.Slides[0], t);
                canvas.Measure(new Size(1280, 720));
                canvas.Arrange(new Rect(0, 0, 1280, 720));
                var rtb = new RenderTargetBitmap(320, 180, 24, 24, PixelFormats.Pbgra32);
                rtb.Render(canvas);
            }
            Log($"   thèmes : {SlideThemes.All.Count} rendus sans erreur");
        });

        await Check("48-import-anki", () =>
        {
            var dir = Path.Combine(_out, "anki");
            Directory.CreateDirectory(dir);
            var db = Path.Combine(dir, "col.db");
            using (var con = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False"))
            {
                con.Open();
                var cmd = con.CreateCommand();
                cmd.CommandText = "CREATE TABLE col (id integer, models text, decks text); CREATE TABLE notes (id integer, mid integer, flds text);" +
                                  "INSERT INTO col VALUES (1, '{}', '{\"2\":{\"name\":\"Anglais::Couleurs\"}}');" +
                                  "INSERT INTO notes VALUES (1, 1, 'red' || char(31) || 'rouge'); INSERT INTO notes VALUES (2, 1, 'blue' || char(31) || 'bleu');" +
                                  "INSERT INTO notes VALUES (3, 1, 'The sky is {{c1::blue}}.' || char(31) || '');";
                cmd.ExecuteNonQuery();
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            var apkg = Path.Combine(dir, "couleurs.apkg");
            using (var zip = System.IO.Compression.ZipFile.Open(apkg, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = zip.CreateEntry("collection.anki21b");
                using (var es = e.Open())
                using (var z = new ZstdSharp.CompressionStream(es)) z.Write(File.ReadAllBytes(db));
            }
            var (deck, quiz, cards, clozes) = AnkiImporter.Import(store, apkg, store.Library.Subjects[0].Id, null);
            if (deck == null || cards != 3 || clozes != 1 || quiz == null) throw new Exception($"Import Anki incomplet : {cards} fiches, {clozes} textes à trous");
            Log($"   anki : {cards} fiches importées dans « {deck.Title} »");
        });

        // Assistant IA : écran de connexion, puis une vraie conversation avec un faux serveur local
        await Step("50-assistant-non-connecte", () => { store.Library.Ai = new Core.Ai.AiSettings(); main.NavigateTo("assistant"); }, main);
        await Check("51-assistant-reglages", async () =>
        {
            var d = new AiSetupDialog(new Core.Ai.AiSettings { Provider = Core.Ai.AiProvider.Claude }) { Owner = null, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            d.Show();
            await Wait(600);
            Capture(d, "51-assistant-reglages");
            d.Close();
        });
        using (var fake = new FakeAi(
            """{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_1","type":"function","function":{"name":"list_library","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}""",
            """{"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[{"id":"call_2","type":"function","function":{"name":"create_quiz","arguments":"{\"title\":\"Pythagore — quiz IA\",\"subject\":\"Mathématiques\",\"questions\":[{\"type\":\"Numeric\",\"prompt\":\"Hypoténuse si les côtés font 3 et 4 cm ?\",\"numeric_answer\":5,\"unit\":\"cm\"},{\"type\":\"TrueFalse\",\"prompt\":\"L'hypoténuse est le plus long côté.\",\"correct_bool\":true}]}"}}]},"finish_reason":"tool_calls"}]}""",
            """{"choices":[{"message":{"role":"assistant","content":"J'ai créé le quiz **Pythagore — quiz IA** avec 2 questions dans *Mathématiques*.\n\n- une question de calcul\n- un vrai / faux\n\nBon courage !"},"finish_reason":"stop"}]}"""))
        {
            store.Library.Ai = new Core.Ai.AiSettings { Enabled = true, Provider = Core.Ai.AiProvider.Ollama, Model = "test", BaseUrl = fake.Url + "/v1" };
            store.SaveLibrary();
            await Step("52-assistant-accueil", () => main.NavigateTo("assistant"), main);
            await Step("53-assistant-conversation", () => main.Navigate(new AssistantView("Fais-moi un quiz sur Pythagore")), main);
            await Wait(2500);
            Capture(main, "53-assistant-conversation");
            await Check("54-assistant-quiz-cree", () =>
            {
                var created = store.ItemsOf(ItemKind.Quiz).FirstOrDefault(i => i.Title == "Pythagore — quiz IA")
                              ?? throw new Exception($"Le quiz créé par l'IA est introuvable ({fake.Count} requêtes reçues)");
                if (store.LoadQuiz(created.Id).Questions.Count != 2) throw new Exception("Le quiz n'a pas 2 questions");
                Log($"   assistant : {fake.Count} requêtes, quiz créé");
            });
        }
        store.Library.Ai = new Core.Ai.AiSettings();
        store.SaveLibrary();

        // Claude Desktop : StudyDesk se lance lui-même en mode connecteur (--mcp) et passe par le pont de l'application ouverte
        await Check("55-claude-desktop-dialogue", async () =>
        {
            var d = new ClaudeDesktopDialog { Owner = null, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            d.Show();
            await Wait(600);
            Capture(d, "55-claude-desktop");
            d.Close();
        });
        await Check("56-claude-desktop-connecteur", async () =>
        {
            store.Library.Ai.ClaudeDesktopEnabled = true;
            ClaudeBridge.Start();
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--mcp")
                {
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
                    StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false)
                };
                psi.Environment["STUDYDESK_DATA"] = AppState.Profiles.Root;
                using var p = System.Diagnostics.Process.Start(psi)!;
                async Task<string> Rpc(string json)
                {
                    await p.StandardInput.WriteLineAsync(json);
                    await p.StandardInput.FlushAsync();
                    var read = p.StandardOutput.ReadLineAsync();
                    if (await Task.WhenAny(read, Task.Delay(30000)) != read) throw new Exception("Le connecteur ne répond pas");
                    return await read ?? throw new Exception("Le connecteur s'est arrêté : " + p.StandardError.ReadToEnd());
                }
                var init = await Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
                if (!init.Contains("\"studydesk\"")) throw new Exception("initialize : " + init);
                await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
                var list = await Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
                if (!list.Contains("create_flashcards")) throw new Exception("tools/list : " + list);
                var call = await Rpc("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"create_flashcards","arguments":{"title":"Claude Desktop — test","subject":"Anglais","cards":[{"front":"dog","back":"chien"},{"front":"cat","back":"chat"}]}}}""");
                if (!call.Contains("\"isError\":false")) throw new Exception("tools/call : " + call);
                p.StandardInput.Close();
                if (!p.WaitForExit(15000)) { p.Kill(); throw new Exception("Le connecteur ne s'arrête pas"); }
                await Wait(300);
                if (store.ItemsOf(ItemKind.Deck).All(i => i.Title != "Claude Desktop — test")) throw new Exception("Le paquet créé via Claude Desktop n'est pas dans l'application");
                Log("   claude desktop : connecteur MCP lancé, paquet créé dans l'application ouverte");
            }
            finally
            {
                store.Library.Ai.ClaudeDesktopEnabled = false;
                ClaudeBridge.Stop();
            }
        });

        // Vraie souris, vrai clavier, fonctions en ligne
        SelfTestInteractive.SelfTestLog = Log;
        await Interactive("30-diaporama-souris-clavier", () => SelfTestInteractive.SlideDragWithRealMouse(main), main);
        await Interactive("31-document-clavier-insertion", () => SelfTestInteractive.TypeInDocument(main), main);
        await Interactive("32-revision-clavier", () => SelfTestInteractive.ReviewWithKeyboard(main), main);
        await Check("33-dessin-export", SelfTestInteractive.DrawingDialogExport);
        await Check("34-en-ligne-wikimedia-wikipedia", SelfTestInteractive.Online);
        main.NavigateTo("home");

        // Thème sombre
        await Step("20-sombre-accueil", () => { ThemeService.Apply(AppTheme.Dark); main.NavigateTo("home"); }, main);
        await Step("21-sombre-document", () => ItemActions.Open(doc), main);
        await Step("22-sombre-diaporama", () => { main.GoBack(); ItemActions.Open(show); }, main);
        await Step("23-sombre-statistiques", () => { main.GoBack(); main.NavigateTo("stats"); }, main);
        ThemeService.Apply(AppTheme.Light);

        Log(Errors.Count == 0 ? "RÉSULTAT : OK" : $"RÉSULTAT : {Errors.Count} ERREUR(S)");
        foreach (var e in Errors) Log("ERREUR : " + e);
        File.WriteAllText(Path.Combine(_out, "report.txt"), Report.ToString());
        Application.Current.Shutdown(Errors.Count == 0 ? 0 : 1);
    }

    private static void Log(string line) => Report.AppendLine(line);

    private static async Task Wait(int ms)
    {
        await Task.Delay(ms);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static async Task Step(string name, Action action, Window window)
    {
        var before = Errors.Count;
        try
        {
            action();
            await Wait(700);
            Capture(window, name);
            Log((Errors.Count == before ? "OK      " : "ERREUR  ") + name);
        }
        catch (Exception ex)
        {
            Errors.Add(name + " : " + ex);
            Log("ERREUR  " + name + " : " + ex.Message);
        }
    }

    private static async Task Check(string name, Func<Task> action)
    {
        try
        {
            await action();
            Log("OK      " + name);
        }
        catch (Exception ex)
        {
            Errors.Add(name + " : " + ex);
            Log("ERREUR  " + name + " : " + ex.Message);
        }
    }

    private static async Task Interactive(string name, Func<Task<string?>> action, Window window)
    {
        try
        {
            var result = await action();
            await Wait(400);
            Capture(window, name);
            Log((result == null ? "OK      " : "INFO    ") + name + (result == null ? "" : " : " + result));
        }
        catch (Exception ex)
        {
            Errors.Add(name + " : " + ex);
            Log("ERREUR  " + name + " : " + ex.Message);
        }
    }

    private static Task Check(string name, Action action) => Check(name, () => { action(); return Task.CompletedTask; });

    private static void Capture(Window w, string name)
    {
        if (w.Content is not FrameworkElement root || root.ActualWidth < 1) return;
        var rtb = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var ctx = dv.RenderOpen())
        {
            ctx.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            ctx.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        }
        rtb.Render(dv);
        var enc = new JpegBitmapEncoder { QualityLevel = 88 };
        var scale = Math.Min(1.0, 1100 / root.ActualWidth);
        enc.Frames.Add(BitmapFrame.Create(new TransformedBitmap(rtb, new ScaleTransform(scale, scale))));
        using var fs = File.Create(Path.Combine(_out, name + ".jpg"));
        enc.Save(fs);
    }
}

/// <summary>Faux service d'IA compatible OpenAI pour l'autotest : renvoie des réponses préparées.</summary>
internal sealed class FakeAi : IDisposable
{
    private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
    private readonly Queue<string> _responses;
    public int Count;
    public string Url { get; }

    public FakeAi(params string[] responses)
    {
        _responses = new Queue<string>(responses);
        _listener.Start();
        Url = "http://127.0.0.1:" + ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Loop();
    }

    private async Task Loop()
    {
        while (true)
        {
            System.Net.Sockets.TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); } catch { return; }
            _ = Task.Run(async () =>
            {
                using (client)
                {
                    var stream = client.GetStream();
                    var buf = new byte[65536];
                    var data = new MemoryStream();
                    int headerEnd = -1, length = 0;
                    while (true)
                    {
                        int n = await stream.ReadAsync(buf);
                        if (n <= 0) break;
                        data.Write(buf, 0, n);
                        var text = System.Text.Encoding.UTF8.GetString(data.ToArray());
                        if (headerEnd < 0)
                        {
                            headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                            if (headerEnd >= 0)
                            {
                                var m = System.Text.RegularExpressions.Regex.Match(text[..headerEnd], @"Content-Length:\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                                length = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                            }
                        }
                        if (headerEnd >= 0 && data.Length - headerEnd - 4 >= length) break;
                    }
                    Interlocked.Increment(ref Count);
                    string body;
                    lock (_responses) body = _responses.Count > 0 ? _responses.Dequeue() : "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}";
                    var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                    var head = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(head);
                    await stream.WriteAsync(bytes);
                }
            });
        }
    }

    public void Dispose() => _listener.Stop();
}

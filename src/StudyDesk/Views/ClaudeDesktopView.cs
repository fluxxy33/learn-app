using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StudyDesk.Core.Ai;
using StudyDesk.Dialogs;
using StudyDesk.Helpers;
using StudyDesk.Services;

namespace StudyDesk.Views;

/// <summary>
/// Pont entre Claude Desktop et StudyDesk ouvert : Claude Desktop lance « StudyDesk.exe --mcp », qui transmet
/// les demandes ici pour que les créations apparaissent tout de suite dans l'application.
/// </summary>
public static class ClaudeBridge
{
    private static LocalBridgeServer? _server;
    public static bool Running => _server != null;
    public static event Action<string>? Activity;

    public static void Start()
    {
        Stop();
        if (AppState.SelfTest && !AppState.Store.Library.Ai.ClaudeDesktopEnabled) return;
        try
        {
            _server = new LocalBridgeServer(AppState.Profiles.Root, (name, args) =>
                Application.Current.Dispatcher.InvokeAsync(() => Execute(name, args)).Task);
        }
        catch (Exception ex) { AppState.LogError(ex); }
    }

    private static (string, bool) Execute(string name, JsonElement args)
    {
        var tools = new StudyTools(AppState.Store, new WpfStudyBridge(), AppState.Store.Library.Ai.AllowWrite);
        var text = tools.Execute(new AiToolCall("claude-desktop", name, args), out var isError);
        var ev = tools.Events.LastOrDefault();
        if (ev != null) Activity?.Invoke("Claude : " + ev.Summary);
        // Les contenus créés ou modifiés apparaissent tout de suite
        if (ev?.CreatedItem != null || name is "create_subject" or "update_flashcard" or "append_to_document")
        {
            AppState.Main.RefreshBadges();
            if (AppState.Main.CurrentPage is IPage page && page is not IEditor) page.Refresh();
        }
        return (text, isError);
    }

    public static void Stop()
    {
        _server?.Dispose();
        _server = null;
    }

    /// <summary>Mode « --mcp » : StudyDesk sert de connecteur pour Claude Desktop, sans fenêtre.</summary>
    public static async Task RunMcpAsync()
    {
        var version = typeof(ClaudeBridge).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var root = Environment.GetEnvironmentVariable("STUDYDESK_DATA") is { Length: > 0 } r ? r : null;
        // Claude Desktop recopie la sortie d'erreur dans son journal mcp-server-studydesk.log
        Console.Error.WriteLine($"StudyDesk {version} : connecteur démarré ({Environment.ProcessPath})");
        Log($"démarrage {version} — {Environment.ProcessPath}");
        try
        {
            var utf8 = new System.Text.UTF8Encoding(false);
            using var input = new StreamReader(Console.OpenStandardInput(), utf8);
            await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
            await McpServer.RunAsync(new LoggingReader(input), output, new BridgeOrLocalToolHost(root), version, CancellationToken.None);
            Log("arrêt normal (Claude Desktop a fermé la connexion)");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("StudyDesk : erreur du connecteur : " + ex);
            Log("ERREUR " + ex);
            throw;
        }
    }

    /// <summary>Journal du connecteur, dans le dossier de données de StudyDesk.</summary>
    public static string LogPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StudyDesk", "connecteur-claude.log");

    private static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 500_000) File.Delete(LogPath);
            File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {line}\n");
        }
        catch { /* le journal ne doit jamais bloquer le connecteur */ }
    }

    /// <summary>Note chaque demande reçue (seulement le nom de la méthode).</summary>
    private sealed class LoggingReader(TextReader inner) : TextReader
    {
        public override async ValueTask<string?> ReadLineAsync(CancellationToken ct)
        {
            var line = await inner.ReadLineAsync(ct);
            if (line != null)
            {
                var m = System.Text.RegularExpressions.Regex.Match(line, "\"method\"\\s*:\\s*\"([^\"]+)\"");
                var tool = System.Text.RegularExpressions.Regex.Match(line, "\"name\"\\s*:\\s*\"([^\"]+)\"");
                Log("reçu " + (m.Success ? m.Groups[1].Value : "réponse") + (m.Success && m.Groups[1].Value == "tools/call" && tool.Success ? " " + tool.Groups[1].Value : ""));
            }
            return line;
        }
    }

    /// <summary>Lance « StudyDesk.exe --mcp » comme le ferait Claude Desktop, et vérifie qu'il répond.</summary>
    public static async Task<string> ProbeAsync(string? dataRoot = null, string? createDeckTitle = null)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--mcp")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = new System.Text.UTF8Encoding(false), StandardInputEncoding = new System.Text.UTF8Encoding(false)
        };
        if (dataRoot != null) psi.Environment["STUDYDESK_DATA"] = dataRoot;
        using var p = System.Diagnostics.Process.Start(psi) ?? throw new Exception("Impossible de lancer le connecteur");
        var stderr = p.StandardError.ReadToEndAsync();
        async Task<string> Rpc(string json)
        {
            await p.StandardInput.WriteLineAsync(json);
            await p.StandardInput.FlushAsync();
            var read = p.StandardOutput.ReadLineAsync();
            if (await Task.WhenAny(read, Task.Delay(30000)) != read) throw new Exception("Le connecteur ne répond pas (30 s)");
            return await read ?? throw new Exception("Le connecteur s'est arrêté : " + await stderr);
        }
        try
        {
            var init = await Rpc("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"studydesk-diagnostic","version":"1"}}}""");
            if (!init.Contains("\"studydesk\"")) throw new Exception("Réponse inattendue à initialize : " + init);
            await p.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            var list = await Rpc("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            var count = System.Text.RegularExpressions.Regex.Matches(list, "\"inputSchema\"").Count;
            if (count == 0) throw new Exception("Aucun outil proposé : " + list);
            var msg = $"Le connecteur démarre et répond ✓ ({count} outils proposés à Claude)";
            if (createDeckTitle != null)
            {
                var call = await Rpc("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"create_flashcards\",\"arguments\":{\"title\":" +
                                     JsonSerializer.Serialize(createDeckTitle) + ",\"subject\":\"Anglais\",\"cards\":[{\"front\":\"dog\",\"back\":\"chien\"},{\"front\":\"cat\",\"back\":\"chat\"}]}}}");
                if (!call.Contains("\"isError\":false")) throw new Exception("tools/call : " + call);
            }
            p.StandardInput.Close();
            if (!p.WaitForExit(15000)) { p.Kill(); throw new Exception("Le connecteur ne s'arrête pas quand Claude se déconnecte"); }
            return msg;
        }
        finally
        {
            if (!p.HasExited) try { p.Kill(); } catch { }
        }
    }
}

/// <summary>Brancher StudyDesk à Claude Desktop : l'élève utilise son abonnement Claude, sans clé API.</summary>
public sealed class ClaudeDesktopDialog : DialogWindow
{
    private readonly TextBlock _status = Ui.Text("", "Body");

    public ClaudeDesktopDialog() : base("Utiliser mon abonnement Claude", 600)
    {
        var intro = Ui.Text("Avec l'application Claude Desktop (gratuite, ou avec ton abonnement Claude Pro / Max), Claude peut lire tes cours et créer des fiches, des quiz, des documents et des diaporamas dans StudyDesk. Pas besoin de clé API : c'est ton compte Claude qui est utilisé, de façon officielle.", "Body");
        Body.Children.Add(intro);

        Body.Children.Add(FieldLabel("Comment ça marche"));
        foreach (var (n, step) in new[]
                 {
                     ("1", "Installe Claude Desktop pour Windows (claude.ai/download) et connecte-toi à ton compte Claude."),
                     ("2", "Range StudyDesk.exe dans un dossier fixe (par exemple Documents\\StudyDesk) : Claude Desktop le lancera depuis cet endroit."),
                     ("3", "Clique sur « Brancher à Claude Desktop » ci-dessous, puis quitte complètement Claude Desktop (icône près de l'horloge › Quitter) et rouvre-le."),
                     ("4", "Dans Claude Desktop, demande par exemple : « Regarde mes cours StudyDesk et fais-moi 10 fiches sur la Révolution française ». Claude te demandera la permission la première fois."),
                 })
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var badge = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top, Child = new TextBlock { Text = n, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            badge.SetResourceReference(Border.BackgroundProperty, "Accent");
            DockPanel.SetDock(badge, Dock.Left);
            row.Children.Add(badge);
            row.Children.Add(Ui.Text(step, "Body"));
            Body.Children.Add(row);
        }

        var exe = Environment.ProcessPath ?? "StudyDesk.exe";
        var buttons = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(Ui.Button("Brancher à Claude Desktop", (_, _) => Install(exe), "AccentButton", Icons.Link));
        var dl = Ui.Button("Télécharger Claude Desktop", (_, _) => OpenUrl("https://claude.ai/download"), "SecondaryButton", Icons.Download);
        dl.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(dl);
        var quit = Ui.Button("Fermer Claude Desktop", (_, _) => QuitClaude(), "SecondaryButton", Icons.Sync, "Pour qu'il relise sa configuration");
        quit.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(quit);
        if (AppState.Store.Library.Ai.ClaudeDesktopEnabled)
        {
            var off = Ui.Button("Débrancher", (_, _) => Uninstall(), "SubtleButton", Icons.Cancel);
            off.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(off);
        }
        Body.Children.Add(buttons);
        _status.Margin = new Thickness(0, 10, 0, 0);
        Body.Children.Add(_status);
        if (AppState.Store.Library.Ai.ClaudeDesktopEnabled)
        {
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Good");
            _status.Text = "StudyDesk est branché à Claude Desktop ✓";
        }

        var report = new TextBox
        {
            IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 11, Padding = new Thickness(8), Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed
        };
        var diagRow = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        Button? diagButton = null;
        diagButton = Ui.Button("Diagnostic", (_, _) => _ = RunDiagnostic(report, diagButton!), "SubtleButton", Icons.Search, "Vérifie la configuration de Claude Desktop et lit ses journaux d'erreurs");
        diagRow.Children.Add(diagButton);
        var copyReport = Ui.Button("Copier le rapport", (_, _) => { if (report.Text.Length > 0) Clipboard.SetText(report.Text); }, "SubtleButton", Icons.Copy);
        diagRow.Children.Add(copyReport);
        Body.Children.Add(diagRow);
        Body.Children.Add(report);

        var manualPanel = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        manualPanel.Children.Add(Ui.Text("Dans Claude Desktop : Paramètres › Développeur › Modifier la configuration, puis colle ceci dans le fichier claude_desktop_config.json :", "Muted"));
        var snippet = new TextBox
        {
            Text = ClaudeDesktopConfig.Snippet(exe), IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12,
            Padding = new Thickness(8), Margin = new Thickness(0, 6, 0, 6), TextWrapping = TextWrapping.Wrap
        };
        manualPanel.Children.Add(snippet);
        var copy = Ui.Button("Copier", (_, _) => { Clipboard.SetText(snippet.Text); _status.Text = "Copié dans le presse-papiers."; }, "SubtleButton", Icons.Copy);
        copy.HorizontalAlignment = HorizontalAlignment.Left;
        manualPanel.Children.Add(copy);
        Body.Children.Add(new Expander { Header = "Configuration manuelle (si le bouton ne trouve pas Claude Desktop)", Content = manualPanel, Margin = new Thickness(0, 12, 0, 0) });

        var note = Ui.Text("Claude travaille sur tes cours même quand StudyDesk est fermé ; s'il est ouvert, ce que Claude crée apparaît tout de suite. Ce que Claude lit est envoyé à Anthropic, comme une conversation normale avec Claude. Le réglage « Autoriser l'assistant à créer et compléter des contenus » s'applique aussi à Claude Desktop.", "Muted");
        note.Margin = new Thickness(0, 12, 0, 0);
        Body.Children.Add(note);
        var close = new Button { Content = "Fermer", Style = Ui.Style("AccentButton"), IsCancel = true, IsDefault = true, MinWidth = 90 };
        close.Click += (_, _) => Close();
        Buttons.Children.Add(close);
    }

    private void Install(string exe)
    {
        try
        {
            var written = ClaudeDesktopConfig.InstallEverywhere(exe);
            AppState.Store.Library.Ai.ClaudeDesktopEnabled = true;
            AppState.Store.SaveLibrary();
            ClaudeBridge.Start();
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Good");
            _status.Text = "C'est branché ✓ (" + Ui.Plural(written.Count, "fichier de configuration", "fichiers de configuration") + ")\n" +
                           "Maintenant, ferme Claude Desktop pour de bon avec le bouton « Fermer Claude Desktop » (fermer la fenêtre ne suffit pas : il reste près de l'horloge), puis rouvre-le. " +
                           "StudyDesk apparaît dans Paramètres › Développeur, et dans le bouton « + » › Connecteurs d'une conversation.";
            if (exe.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase) || exe.Contains(@"\Téléchargements\", StringComparison.OrdinalIgnoreCase))
                _status.Text += "\nAttention : StudyDesk est dans Téléchargements. Si tu le déplaces ou le remplaces, clique à nouveau sur « Brancher ».";
        }
        catch (Exception ex)
        {
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            _status.Text = "Impossible de modifier la configuration de Claude Desktop : " + ex.Message + "\nClique sur « Diagnostic » pour voir le détail.";
        }
    }

    private void Uninstall()
    {
        try
        {
            foreach (var path in ClaudeDesktopConfig.TargetPaths().Where(File.Exists))
                File.WriteAllText(path, ClaudeDesktopConfig.Remove(File.ReadAllText(path)), new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex) { AppState.LogError(ex); }
        AppState.Store.Library.Ai.ClaudeDesktopEnabled = false;
        AppState.Store.SaveLibrary();
        ClaudeBridge.Stop();
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _status.Text = "StudyDesk est débranché de Claude Desktop. Redémarre Claude Desktop pour que ce soit pris en compte.";
    }

    /// <summary>Claude Desktop ne relit sa configuration qu'au démarrage, et il reste ouvert près de l'horloge quand on ferme sa fenêtre.</summary>
    private void QuitClaude()
    {
        var procs = Process.GetProcesses().Where(p =>
        {
            try { return p.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase); } catch { return false; }
        }).ToList();
        if (procs.Count == 0)
        {
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            _status.Text = "Claude Desktop n'est pas ouvert. Ouvre-le maintenant : il lira la nouvelle configuration.";
            return;
        }
        if (!Confirm("Fermer Claude Desktop", "Claude Desktop va être fermé complètement pour qu'il relise sa configuration. Tes conversations sont gardées. Continuer ?", "Fermer Claude")) return;
        foreach (var p in procs) try { p.Kill(); } catch { /* déjà fermé */ }
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Good");
        _status.Text = "Claude Desktop est fermé. Rouvre-le depuis le menu Démarrer : StudyDesk devrait apparaître dans Paramètres › Développeur.";
    }

    private async Task RunDiagnostic(TextBox report, Button button)
    {
        button.IsEnabled = false;
        report.Visibility = Visibility.Visible;
        report.Text = "Vérification en cours…";
        var exe = Environment.ProcessPath ?? "";
        string probe;
        try { probe = await ClaudeBridge.ProbeAsync(); }
        catch (Exception ex) { probe = "⚠ Le connecteur ne fonctionne pas : " + ex.Message; }
        var diag = await Task.Run(() => ClaudeDesktopConfig.Diagnose(exe));
        var claudeOpen = Process.GetProcesses().Any(p => { try { return p.ProcessName.Equals("claude", StringComparison.OrdinalIgnoreCase); } catch { return false; } });
        report.Text = probe + "\nClaude Desktop " + (claudeOpen ? "est ouvert en ce moment." : "n'est pas ouvert.") + "\n\n" + diag;
        button.IsEnabled = true;
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { /* pas de navigateur */ }
    }
}

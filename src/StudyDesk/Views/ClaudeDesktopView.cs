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
        var utf8 = new System.Text.UTF8Encoding(false);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        await using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
        await McpServer.RunAsync(input, output, new BridgeOrLocalToolHost(Environment.GetEnvironmentVariable("STUDYDESK_DATA") is { Length: > 0 } root ? root : null), version, CancellationToken.None);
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
            var path = ClaudeDesktopConfig.CandidatePaths().FirstOrDefault(File.Exists)
                       ?? ClaudeDesktopConfig.CandidatePaths().FirstOrDefault(p => Directory.Exists(Path.GetDirectoryName(p)))
                       ?? ClaudeDesktopConfig.CandidatePaths().Last();
            var existing = File.Exists(path) ? File.ReadAllText(path) : null;
            var merged = ClaudeDesktopConfig.Merge(existing, exe);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (existing != null) File.Copy(path, path + ".avant-studydesk", true);
            File.WriteAllText(path, merged);
            AppState.Store.Library.Ai.ClaudeDesktopEnabled = true;
            AppState.Store.SaveLibrary();
            ClaudeBridge.Start();
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Good");
            _status.Text = "C'est branché ✓ Quitte complètement Claude Desktop puis rouvre-le : StudyDesk apparaît dans ses connecteurs (bouton « + » › Connecteurs).";
            if (exe.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase) || exe.Contains(@"\Téléchargements\", StringComparison.OrdinalIgnoreCase))
                _status.Text += "\nAttention : StudyDesk est dans Téléchargements. Si tu le déplaces, clique à nouveau sur « Brancher ».";
        }
        catch (Exception ex)
        {
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            _status.Text = "Impossible de modifier la configuration de Claude Desktop : " + ex.Message + "\nUtilise la configuration manuelle ci-dessous.";
        }
    }

    private void Uninstall()
    {
        try
        {
            foreach (var path in ClaudeDesktopConfig.CandidatePaths().Where(File.Exists))
                File.WriteAllText(path, ClaudeDesktopConfig.Remove(File.ReadAllText(path)));
        }
        catch (Exception ex) { AppState.LogError(ex); }
        AppState.Store.Library.Ai.ClaudeDesktopEnabled = false;
        AppState.Store.SaveLibrary();
        ClaudeBridge.Stop();
        _status.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _status.Text = "StudyDesk est débranché de Claude Desktop. Redémarre Claude Desktop pour que ce soit pris en compte.";
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { /* pas de navigateur */ }
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using StudyDesk.Core.Ai;
using StudyDesk.Core.Models;
using StudyDesk.Dialogs;
using StudyDesk.Helpers;
using StudyDesk.Services;

namespace StudyDesk.Views;

/// <summary>Clé API stockée chiffrée avec le compte Windows de l'utilisateur (DPAPI).</summary>
public static class AiKeyStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("StudyDesk.Ai.v1");

    public static string Protect(string key) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));

    public static string Unprotect(string? protectedKey)
    {
        if (string.IsNullOrEmpty(protectedKey)) return "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedKey), Entropy, DataProtectionScope.CurrentUser)); }
        catch { return ""; }
    }

    public static bool IsConfigured(AiSettings s) =>
        s.Enabled && (!AiProviders.Get(s.Provider).NeedsKey || Unprotect(s.ProtectedApiKey).Length > 0);
}

/// <summary>Actions de l'IA qui passent par l'interface : compléter un document mis en forme, ouvrir un élément.</summary>
public sealed class WpfStudyBridge : IStudyUiBridge
{
    public void AppendToDocument(LibraryItem item, string markup)
    {
        var store = AppState.Store;
        var doc = DocumentIO.Load(store, item);
        var extra = DocumentIO.NewDocument(store.Library.Settings);
        MarkupRenderer.Render(extra, markup, themed: false, store.Library.Settings.DefaultFontSize);
        foreach (var b in extra.Blocks.ToList())
        {
            extra.Blocks.Remove(b);
            doc.Blocks.Add(b);
        }
        DocumentIO.Save(store, item, doc);
    }

    public void Open(LibraryItem item) => Application.Current.Dispatcher.BeginInvoke(() => ItemActions.Open(item));
}

/// <summary>Page « Assistant IA » : une conversation avec l'IA choisie, qui peut lire et créer des contenus.</summary>
public sealed class AssistantView : UserControl, IPage
{
    public string NavKey => "assistant";

    // La conversation est gardée pendant que l'application est ouverte
    private static StudyAssistant? _assistant;
    private static string? _assistantKey;
    private static readonly List<(bool User, string Text, List<StudyToolEvent> Events, string? Notice)> History = new();

    private readonly StackPanel _messages = new() { Margin = new Thickness(0, 0, 0, 12) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 48, MaxHeight = 160, Padding = new Thickness(10, 8, 10, 8), FontSize = 15, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly Button _send;
    private readonly TextBlock _status = Ui.Text("", "Muted");
    private readonly TextBlock _providerLabel = Ui.Text("", "Muted");
    private CancellationTokenSource? _cts;
    private readonly Grid _root = new();

    public AssistantView(string? autoSend = null)
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition());
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var head = new DockPanel { Margin = new Thickness(32, 24, 32, 8) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(Ui.Button("Nouvelle conversation", (_, _) => NewConversation(), "SubtleButton", Icons.Add));
        actions.Children.Add(Ui.Button("Claude Desktop", (_, _) => new ClaudeDesktopDialog().ShowDialog(), "SubtleButton", Icons.Link, "Utiliser ton abonnement Claude, sans clé API"));
        actions.Children.Add(Ui.Button("Réglages de l'IA", (_, _) => Configure(), "SecondaryButton", Icons.Settings));
        DockPanel.SetDock(actions, Dock.Right);
        head.Children.Add(actions);
        var titles = new StackPanel();
        titles.Children.Add(Ui.Text("Assistant IA", "H1"));
        _providerLabel.Margin = new Thickness(0, 4, 0, 0);
        titles.Children.Add(_providerLabel);
        head.Children.Add(titles);
        _root.Children.Add(head);

        _scroll = new ScrollViewer { Content = new Border { Child = _messages, MaxWidth = 860, Margin = new Thickness(32, 8, 32, 8) }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(_scroll, 1);
        _root.Children.Add(_scroll);

        var bottom = new StackPanel { Margin = new Thickness(32, 0, 32, 20), MaxWidth = 860 };
        bottom.Children.Add(_status);
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _send = Ui.Button("Envoyer", (_, _) => _ = Send(), "AccentButton", Icons.Forward, "Entrée pour envoyer, Maj + Entrée pour aller à la ligne");
        _send.Margin = new Thickness(8, 0, 0, 0);
        _send.VerticalAlignment = VerticalAlignment.Bottom;
        _send.Padding = new Thickness(16, 12, 16, 12);
        DockPanel.SetDock(_send, Dock.Right);
        row.Children.Add(_send);
        row.Children.Add(_input);
        bottom.Children.Add(row);
        var privacy = Ui.Text("Quand l'assistant lit tes cours, leur texte est envoyé au service d'IA que tu as choisi. Vérifie toujours ce qu'il écrit : une IA peut se tromper.", "Muted");
        privacy.FontSize = 11;
        privacy.Margin = new Thickness(0, 6, 0, 0);
        bottom.Children.Add(privacy);
        Grid.SetRow(bottom, 2);
        _root.Children.Add(bottom);
        Content = _root;

        _input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { e.Handled = true; _ = Send(); }
        };
        Loaded += (_, _) =>
        {
            Render();
            _input.Focus();
            if (autoSend != null && AiKeyStore.IsConfigured(AppState.Store.Library.Ai)) { _input.Text = autoSend; _ = Send(); }
            else if (autoSend != null) _input.Text = autoSend;
        };
    }

    public void OnLeave() { }

    private static AiSettings Settings => AppState.Store.Library.Ai;

    private void Render()
    {
        var s = Settings;
        _providerLabel.Text = AiKeyStore.IsConfigured(s)
            ? $"{AiProviders.Get(s.Provider).Name} · {(string.IsNullOrWhiteSpace(s.Model) ? AiProviders.Get(s.Provider).DefaultModel : s.Model)}" + (s.AllowWrite ? "" : " · lecture seule")
            : "Connecte ton compte Claude, ChatGPT, Gemini, Mistral ou une IA locale.";
        _messages.Children.Clear();
        if (!AiKeyStore.IsConfigured(s))
        {
            _messages.Children.Add(SetupCard());
            _input.IsEnabled = _send.IsEnabled = false;
            return;
        }
        _input.IsEnabled = _send.IsEnabled = true;
        if (History.Count == 0) _messages.Children.Add(Welcome());
        foreach (var (user, text, events, notice) in History) _messages.Children.Add(Bubble(user, text, events, notice));
        _scroll.ScrollToEnd();
    }

    private Border SetupCard()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Text("Connecte une IA", "H2"));
        var t = Ui.Text("L'assistant peut lire tes cours, créer des fiches, des quiz, des documents et des diaporamas, t'expliquer une notion ou te dire quoi réviser. Il utilise ton propre compte : Claude, ChatGPT, Gemini, Mistral, ou une IA gratuite qui tourne sur ton PC (Ollama).", "Body");
        t.Margin = new Thickness(0, 6, 0, 14);
        sp.Children.Add(t);
        var row = new WrapPanel();
        row.Children.Add(Ui.Button("Connecter une IA (clé API)", (_, _) => Configure(), "AccentButton", Icons.Link));
        var cd = Ui.Button("Utiliser mon abonnement Claude (sans clé)", (_, _) => new ClaudeDesktopDialog().ShowDialog(), "SecondaryButton", Icons.Forward);
        cd.Margin = new Thickness(8, 0, 0, 0);
        row.Children.Add(cd);
        sp.Children.Add(row);
        var cdText = Ui.Text("Tu as Claude Pro ou Max ? Branche StudyDesk à l'application Claude Desktop : tu parles à Claude là-bas, et il lit et crée tes contenus ici.", "Muted");
        cdText.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(cdText);
        var opt = Ui.Text("C'est facultatif : tout le reste de StudyDesk fonctionne sans IA.", "Muted");
        opt.Margin = new Thickness(0, 12, 0, 0);
        sp.Children.Add(opt);
        return Ui.Card(sp, new Thickness(24));
    }

    private UIElement Welcome()
    {
        var sp = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        sp.Children.Add(Ui.Text("Que veux-tu faire ?", "H2"));
        var wrap = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var s in new[]
                 {
                     "Qu'est-ce que je devrais réviser aujourd'hui ?",
                     "Fais-moi un quiz varié sur mon dernier cours",
                     "Crée des fiches à partir de mon cours sur ",
                     "Explique-moi simplement ",
                     "Prépare le plan d'un exposé de 10 minutes sur ",
                     "Résume mes cours d'histoire en une fiche « À retenir »",
                     "Corrige les fiches qui contiennent des erreurs dans ",
                     "Fais-moi réciter mes verbes irréguliers",
                 })
        {
            var b = new Button { Style = Ui.Style("CardButton"), Content = new TextBlock { Text = s.Trim(), TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(0, 0, 8, 8), Width = 260, Padding = new Thickness(12, 10, 12, 10) };
            var prompt = s;
            b.Click += (_, _) =>
            {
                _input.Text = prompt;
                _input.Focus();
                _input.CaretIndex = _input.Text.Length;
                if (!prompt.EndsWith(' ')) _ = Send();
            };
            wrap.Children.Add(b);
        }
        sp.Children.Add(wrap);
        return sp;
    }

    private Border Bubble(bool user, string text, List<StudyToolEvent> events, string? notice)
    {
        var sp = new StackPanel();
        if (!user && events.Count > 0)
        {
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var e in events)
            {
                var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 6) };
                chip.SetResourceReference(Border.BackgroundProperty, e.IsError ? "BadSoft" : "Surface2");
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var icon = Ui.Icon(e.IsError ? Icons.Warning : e.CreatedItem != null ? Icons.Accept : Icons.Search, 11);
                icon.Margin = new Thickness(0, 0, 6, 0);
                row.Children.Add(icon);
                row.Children.Add(new TextBlock { Text = e.Summary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 });
                if (e.CreatedItem is { } created && AppState.Store.GetItem(created.Id) != null)
                {
                    var open = new Button { Style = Ui.Style("SubtleButton"), Content = "Ouvrir", FontSize = 12, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0) };
                    open.Click += (_, _) => ItemActions.Open(created);
                    row.Children.Add(open);
                }
                chip.Child = row;
                actions.Children.Add(chip);
            }
            sp.Children.Add(actions);
        }
        if (text.Length > 0)
        {
            if (user)
            {
                var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 15 };
                t.SetResourceReference(TextBlock.ForegroundProperty, "AccentFg");
                sp.Children.Add(t);
            }
            else
            {
                var doc = new FlowDocument { FontFamily = (FontFamily)FindResource("UiFont"), FontSize = 15, PagePadding = new Thickness(0), LineHeight = 23 };
                doc.SetResourceReference(FlowDocument.ForegroundProperty, "Fg");
                MarkupRenderer.Render(doc, text, themed: true, 15);
                foreach (var p in doc.Blocks.OfType<Paragraph>()) if (p.Margin.Bottom > 8) p.Margin = new Thickness(p.Margin.Left, p.Margin.Top, p.Margin.Right, 8);
                var viewer = new FlowDocumentScrollViewer { Document = doc, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, IsToolBarVisible = false, Focusable = true, IsSelectionEnabled = true };
                sp.Children.Add(viewer);
            }
        }
        if (notice != null)
        {
            var n = Ui.Text(notice, "Muted");
            n.SetResourceReference(TextBlock.ForegroundProperty, "Warn");
            n.Margin = new Thickness(0, 6, 0, 0);
            sp.Children.Add(n);
        }
        var b = new Border
        {
            Child = sp, CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(user ? 120 : 0, 0, user ? 0 : 60, 12),
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Stretch
        };
        b.SetResourceReference(Border.BackgroundProperty, user ? "Accent" : "Surface");
        if (!user)
        {
            b.SetResourceReference(Border.BorderBrushProperty, "Line");
            b.BorderThickness = new Thickness(1);
        }
        return b;
    }

    private StudyAssistant GetAssistant()
    {
        var s = Settings;
        var key = $"{AppState.Store.Profile.Id}|{s.Provider}|{s.Model}|{s.BaseUrl}|{s.Effort}|{s.AllowWrite}|{s.ProtectedApiKey}";
        if (_assistant != null && _assistantKey == key) return _assistant;
        var tools = new StudyTools(AppState.Store, new WpfStudyBridge(), s.AllowWrite);
        var conv = AiConversationFactory.Create(s, AiKeyStore.Unprotect(s.ProtectedApiKey), StudyAssistant.SystemPrompt(AppState.Store), tools.Definitions);
        _assistant = new StudyAssistant(conv, tools);
        _assistantKey = key;
        History.Clear();
        return _assistant;
    }

    private async Task Send()
    {
        if (_cts != null) { _cts.Cancel(); return; }
        var text = _input.Text.Trim();
        if (text.Length == 0) return;
        StudyAssistant assistant;
        try { assistant = GetAssistant(); }
        catch (AiException ex) { DialogWindow.Info("Assistant IA", ex.Message); return; }

        _input.Text = "";
        History.Add((true, text, new List<StudyToolEvent>(), null));
        var events = new List<StudyToolEvent>();
        void OnTool(StudyToolEvent e)
        {
            events.Add(e);
            _status.Text = e.Summary + "…";
        }
        assistant.ToolUsed += OnTool;
        _cts = new CancellationTokenSource();
        _send.Content = Ui.IconText(Icons.Stop, "Arrêter");
        _status.Text = "L'assistant réfléchit…";
        Render();
        try
        {
            var reply = await assistant.AskAsync(text, _cts.Token);
            History.Add((false, reply.Text, events, reply.Notice));
        }
        catch (OperationCanceledException)
        {
            History.Add((false, "", events, "Arrêté."));
            _assistant = null; // l'historique de la conversation peut être incomplet : on repart de zéro
        }
        catch (AiException ex)
        {
            History.Add((false, "", events, ex.Message));
        }
        catch (Exception ex)
        {
            AppState.LogError(ex);
            History.Add((false, "", events, "Erreur : " + ex.Message));
            _assistant = null;
        }
        finally
        {
            assistant.ToolUsed -= OnTool;
            _cts.Dispose();
            _cts = null;
            _send.Content = Ui.IconText(Icons.Forward, "Envoyer");
            _status.Text = "";
            Render();
            AppState.Main.RefreshBadges();
            _input.Focus();
        }
    }

    private void NewConversation()
    {
        _cts?.Cancel();
        _assistant = null;
        History.Clear();
        Render();
    }

    private void Configure()
    {
        var d = new AiSetupDialog(Settings);
        if (d.ShowDialog() != true) return;
        AppState.Store.SaveLibrary();
        _assistant = null;
        History.Clear();
        Render();
    }

    /// <summary>Ouvre l'assistant et envoie directement une demande (boutons IA des éditeurs).</summary>
    public static void Ask(string prompt)
    {
        if (!AiKeyStore.IsConfigured(AppState.Store.Library.Ai))
        {
            if (!DialogWindow.Confirm("Assistant IA", "Pour utiliser cette fonction, connecte d'abord une IA (Claude, ChatGPT, Gemini, Mistral ou Ollama). La connecter maintenant ?", "Connecter")) return;
            var d = new AiSetupDialog(AppState.Store.Library.Ai);
            if (d.ShowDialog() != true) return;
            AppState.Store.SaveLibrary();
        }
        AppState.Main.Navigate(new AssistantView(prompt));
    }
}

/// <summary>Réglages de l'assistant : fournisseur, modèle, clé API, adresse.</summary>
public sealed class AiSetupDialog : DialogWindow
{
    private readonly AiSettings _settings;
    private readonly ComboBox _provider = new() { DisplayMemberPath = "Name" };
    private readonly ComboBox _model = new() { IsEditable = true };
    private readonly PasswordBox _key = new() { Padding = new Thickness(6, 5, 6, 5) };
    private readonly TextBox _url = new() { Padding = new Thickness(6, 5, 6, 5) };
    private readonly ComboBox _effort = new();
    private readonly CheckBox _write = new() { Content = "Autoriser l'assistant à créer et compléter des contenus (sinon : lecture seule)", Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _help = Ui.Text("", "Muted");
    private readonly TextBox _keyUrl = new() { IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0) };
    private readonly TextBlock _test = Ui.Text("", "Body");
    private readonly StackPanel _keyPanel = new();
    private readonly StackPanel _urlPanel = new();
    private bool _keyChanged;

    public AiSetupDialog(AiSettings settings) : base("Connecter une IA", 560)
    {
        _settings = settings;
        Body.Children.Add(FieldLabel("Service d'IA"));
        _provider.ItemsSource = AiProviders.All;
        Body.Children.Add(_provider);
        _help.Margin = new Thickness(0, 6, 0, 0);
        Body.Children.Add(_help);
        _keyUrl.SetResourceReference(ForegroundProperty, "Accent");
        Body.Children.Add(_keyUrl);

        Body.Children.Add(FieldLabel("Modèle"));
        Body.Children.Add(_model);

        _keyPanel.Children.Add(FieldLabel("Clé API (gardée chiffrée sur ce PC)"));
        _keyPanel.Children.Add(_key);
        Body.Children.Add(_keyPanel);
        _key.PasswordChanged += (_, _) => _keyChanged = true;

        _urlPanel.Children.Add(FieldLabel("Adresse de l'API"));
        _urlPanel.Children.Add(_url);
        Body.Children.Add(_urlPanel);

        Body.Children.Add(FieldLabel("Réflexion"));
        foreach (var e in new[] { "Rapide (moins cher)", "Normale", "Approfondie (plus lent, plus cher)" }) _effort.Items.Add(e);
        _effort.SelectedIndex = (int)settings.Effort;
        Body.Children.Add(_effort);
        _write.IsChecked = settings.AllowWrite;
        Body.Children.Add(_write);

        var testRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        testRow.Children.Add(Ui.Button("Tester la connexion", (_, _) => _ = Test(), "SecondaryButton", Icons.Sync));
        _test.Margin = new Thickness(12, 0, 0, 0);
        _test.VerticalAlignment = VerticalAlignment.Center;
        _test.MaxWidth = 340;
        testRow.Children.Add(_test);
        Body.Children.Add(testRow);

        if (settings.Enabled)
        {
            var off = Ui.Button("Déconnecter l'IA", (_, _) =>
            {
                _settings.Enabled = false;
                _settings.ProtectedApiKey = null;
                DialogResult = true;
            }, "SubtleButton", Icons.Cancel);
            off.HorizontalAlignment = HorizontalAlignment.Left;
            off.Margin = new Thickness(0, 10, 0, 0);
            Body.Children.Add(off);
        }

        _provider.SelectionChanged += (_, _) => ProviderChanged(true);
        _provider.SelectedItem = AiProviders.Get(settings.Provider);
        ProviderChanged(false);
        if (!string.IsNullOrWhiteSpace(settings.Model)) _model.Text = settings.Model;
        if (!string.IsNullOrWhiteSpace(settings.BaseUrl)) _url.Text = settings.BaseUrl;
        if (!string.IsNullOrEmpty(settings.ProtectedApiKey)) { _key.Password = "••••••••••••"; _keyChanged = false; }
        AddOkCancel("Enregistrer");
    }

    private AiProviderInfo Info => (AiProviderInfo)_provider.SelectedItem;

    private void ProviderChanged(bool reset)
    {
        var info = Info;
        _help.Text = info.Help;
        _keyUrl.Text = info.KeyUrl;
        _keyUrl.Visibility = info.KeyUrl.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _model.ItemsSource = info.SuggestedModels;
        if (reset || string.IsNullOrWhiteSpace(_model.Text)) _model.Text = info.DefaultModel;
        _keyPanel.Visibility = info.NeedsKey ? Visibility.Visible : Visibility.Collapsed;
        _urlPanel.Visibility = info.Provider is AiProvider.Ollama or AiProvider.OpenAICompatible ? Visibility.Visible : Visibility.Collapsed;
        if (reset || string.IsNullOrWhiteSpace(_url.Text)) _url.Text = info.DefaultBaseUrl;
        if (reset && info.Provider != _settings.Provider) { _key.Password = ""; _keyChanged = true; }
    }

    private AiSettings Draft(out string key)
    {
        key = _keyChanged ? _key.Password.Trim() : AiKeyStore.Unprotect(_settings.ProtectedApiKey);
        var info = Info;
        return new AiSettings
        {
            Enabled = true, Provider = info.Provider, Model = _model.Text.Trim(),
            BaseUrl = info.Provider is AiProvider.Ollama or AiProvider.OpenAICompatible ? _url.Text.Trim() : "",
            Effort = (AiEffort)Math.Max(0, _effort.SelectedIndex), AllowWrite = _write.IsChecked == true
        };
    }

    private async Task Test()
    {
        _test.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
        _test.Text = "Test en cours…";
        try
        {
            var draft = Draft(out var key);
            var conv = AiConversationFactory.Create(draft, key, "Réponds en un seul mot.", Array.Empty<AiToolDef>());
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var reply = await conv.SendUserAsync("Réponds seulement : OK", cts.Token);
            _test.SetResourceReference(TextBlock.ForegroundProperty, "Good");
            _test.Text = "Connexion réussie ✓" + (reply.Text.Length > 0 && reply.Text.Length < 40 ? $" (réponse : {reply.Text.Trim()})" : "");
        }
        catch (Exception ex)
        {
            _test.SetResourceReference(TextBlock.ForegroundProperty, "Bad");
            _test.Text = ex is AiException ? ex.Message : "Échec : " + ex.Message;
        }
    }

    protected override string? Validate()
    {
        var draft = Draft(out var key);
        if (draft.Model.Length == 0) return "Indique le nom du modèle.";
        if (Info.NeedsKey && key.Length == 0) return "Colle ta clé API.";
        if (_urlPanel.Visibility == Visibility.Visible && !Uri.TryCreate(draft.BaseUrl, UriKind.Absolute, out _)) return "L'adresse de l'API n'est pas valide.";
        _settings.Enabled = true;
        _settings.Provider = draft.Provider;
        _settings.Model = draft.Model;
        _settings.BaseUrl = draft.BaseUrl;
        _settings.Effort = draft.Effort;
        _settings.AllowWrite = draft.AllowWrite;
        _settings.ProtectedApiKey = Info.NeedsKey ? AiKeyStore.Protect(key) : null;
        return null;
    }
}

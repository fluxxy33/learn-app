using System.Globalization;
using System.Text;
using System.Text.Json;
using StudyDesk.Core.Models;
using StudyDesk.Core.Services;

namespace StudyDesk.Core.Ai;

/// <summary>Actions qui demandent l'application Windows (documents mis en forme, ouverture d'un élément).</summary>
public interface IStudyUiBridge
{
    /// <summary>Ajoute du texte simple (format des modèles) à la fin d'un document existant.</summary>
    void AppendToDocument(LibraryItem item, string markup);
    /// <summary>Ouvre l'élément dans l'application.</summary>
    void Open(LibraryItem item);
}

/// <summary>Ce que l'IA a fait pendant un tour (affiché dans la conversation).</summary>
public sealed record StudyToolEvent(string ToolName, string Summary, bool IsError, LibraryItem? CreatedItem);

/// <summary>Les outils que l'assistant IA peut utiliser pour lire et modifier la bibliothèque de l'élève.</summary>
public sealed class StudyTools
{
    private readonly ProfileStore _store;
    private readonly IStudyUiBridge? _ui;
    private readonly bool _allowWrite;
    public List<StudyToolEvent> Events { get; } = new();

    public StudyTools(ProfileStore store, IStudyUiBridge? ui, bool allowWrite)
    {
        _store = store;
        _ui = ui;
        _allowWrite = allowWrite;
    }

    private static readonly string[] WriteTools =
        { "create_subject", "create_document", "append_to_document", "create_flashcards", "update_flashcard", "create_quiz", "create_slideshow" };

    public IReadOnlyList<AiToolDef> Definitions => _allowWrite
        ? AllDefinitions
        : AllDefinitions.Where(d => !WriteTools.Contains(d.Name)).ToList();

    private static AiToolDef Def(string name, string description, string schema) => new(name, description, JsonHelpers.Parse(schema));

    private const string QuestionSchema = """
    {
      "type": "object",
      "properties": {
        "type": { "type": "string", "enum": ["MultipleChoice", "TrueFalse", "FillBlanks", "ShortAnswer", "Matching", "Ordering", "Categorize", "Numeric", "WordOrder"],
                  "description": "MultipleChoice = QCM ; TrueFalse = vrai/faux ; FillBlanks = texte à trous ; ShortAnswer = réponse courte ; Matching = relier ; Ordering = remettre dans l'ordre ; Categorize = classer ; Numeric = calcul ; WordOrder = phrase à reconstituer" },
        "prompt": { "type": "string", "description": "Énoncé de la question" },
        "choices": { "type": "array", "description": "MultipleChoice : 3 à 5 choix", "items": { "type": "object", "properties": { "text": { "type": "string" }, "correct": { "type": "boolean" } }, "required": ["text", "correct"] } },
        "correct_bool": { "type": "boolean", "description": "TrueFalse : la bonne réponse" },
        "accepted_answers": { "type": "array", "items": { "type": "string" }, "description": "ShortAnswer : réponses acceptées (accents et majuscules ignorés)" },
        "cloze_text": { "type": "string", "description": "FillBlanks : phrase avec les mots à trouver entre crochets, ex. « La capitale est [Paris]. » ; plusieurs réponses : [Louis XVI|Louis 16]" },
        "pairs": { "type": "array", "description": "Matching : paires gauche/droite. Categorize : left = élément, right = nom de sa catégorie (au moins 2 catégories)", "items": { "type": "object", "properties": { "left": { "type": "string" }, "right": { "type": "string" } }, "required": ["left", "right"] } },
        "items": { "type": "array", "items": { "type": "string" }, "description": "Ordering : éléments dans le BON ordre (ils seront mélangés)" },
        "numeric_answer": { "type": "number", "description": "Numeric : la bonne réponse" },
        "tolerance": { "type": "number", "description": "Numeric : marge acceptée (0 = exact)" },
        "unit": { "type": "string", "description": "Numeric : unité affichée (cm², km/h…)" },
        "sentence": { "type": "string", "description": "WordOrder : la phrase correcte (ses mots seront mélangés)" },
        "explanation": { "type": "string", "description": "Explication affichée après la réponse" }
      },
      "required": ["type"]
    }
    """;

    private static readonly IReadOnlyList<AiToolDef> AllDefinitions = new[]
    {
        Def("list_library", "Liste les matières, leurs chapitres et tous les contenus de l'élève (documents, diaporamas, paquets de fiches, quiz) avec leur identifiant. À appeler en premier pour savoir ce qui existe.", """
            { "type": "object", "properties": { "subject": { "type": "string", "description": "Nom de matière pour filtrer (facultatif)" } } }
            """),
        Def("read_item", "Lit le contenu complet d'un élément : texte d'un document, diapositives et notes d'un diaporama, fiches d'un paquet (avec leur difficulté), questions d'un quiz.", """
            { "type": "object", "properties": { "item_id": { "type": "string" } }, "required": ["item_id"] }
            """),
        Def("search", "Cherche un mot ou une expression dans les titres et le contenu de toute la bibliothèque.", """
            { "type": "object", "properties": { "query": { "type": "string" } }, "required": ["query"] }
            """),
        Def("get_progress", "Donne les statistiques de l'élève : fiches à réviser aujourd'hui, jours de travail d'affilée, maîtrise par matière, fiches les plus difficiles, derniers résultats de quiz, examens à venir. Utile pour conseiller quoi réviser.", """
            { "type": "object", "properties": {} }
            """),
        Def("create_subject", "Crée une nouvelle matière (et éventuellement ses chapitres). Si la matière existe déjà, ajoute seulement les chapitres manquants.", """
            { "type": "object", "properties": { "name": { "type": "string" }, "chapters": { "type": "array", "items": { "type": "string" } } }, "required": ["name"] }
            """),
        Def("create_document", "Crée un document de cours. Le contenu s'écrit en texte simple : « # Titre 1 », « ## Titre 2 », « ### Titre 3 », « - puce », « 1. liste », « > encadré À retenir », **gras**, *italique*, « --- » pour une ligne. Une ligne vide sépare les paragraphes. Les titres et les lignes « mot : définition » serviront à créer des fiches, les mots en gras des textes à trous.", """
            { "type": "object", "properties": {
                "title": { "type": "string" }, "subject": { "type": "string", "description": "Nom de la matière (créée si besoin)" },
                "chapter": { "type": "string", "description": "Nom du chapitre (créé si besoin, facultatif)" },
                "content": { "type": "string", "description": "Contenu en texte simple" } },
              "required": ["title", "subject", "content"] }
            """),
        Def("append_to_document", "Ajoute du contenu (même format texte simple que create_document) à la fin d'un document existant, par exemple un résumé ou des exercices.", """
            { "type": "object", "properties": { "item_id": { "type": "string" }, "content": { "type": "string" } }, "required": ["item_id", "content"] }
            """),
        Def("create_flashcards", "Crée un paquet de fiches de révision (question au recto, réponse courte au verso), ou ajoute des fiches à un paquet existant si deck_id est donné. Une idée par fiche, réponses courtes.", """
            { "type": "object", "properties": {
                "title": { "type": "string", "description": "Titre du nouveau paquet (si pas de deck_id)" },
                "subject": { "type": "string" }, "chapter": { "type": "string" },
                "deck_id": { "type": "string", "description": "Identifiant d'un paquet existant pour y ajouter les fiches (facultatif)" },
                "cards": { "type": "array", "items": { "type": "object", "properties": { "front": { "type": "string" }, "back": { "type": "string" } }, "required": ["front", "back"] } } },
              "required": ["cards"] }
            """),
        Def("update_flashcard", "Corrige le recto et/ou le verso d'une fiche existante.", """
            { "type": "object", "properties": { "deck_id": { "type": "string" }, "card_id": { "type": "string" }, "front": { "type": "string" }, "back": { "type": "string" } }, "required": ["deck_id", "card_id"] }
            """),
        Def("create_quiz", "Crée un quiz. Varie les types de questions. Chaque type a ses propres champs (voir la description de chaque champ).", $$"""
            { "type": "object", "properties": {
                "title": { "type": "string" }, "subject": { "type": "string" }, "chapter": { "type": "string" },
                "seconds_per_question": { "type": "integer", "description": "Chrono par question (0 = aucun)" },
                "exam_mode": { "type": "boolean", "description": "Correction seulement à la fin" },
                "questions": { "type": "array", "items": {{QuestionSchema}} } },
              "required": ["title", "subject", "questions"] }
            """),
        Def("create_slideshow", "Crée un diaporama (exposé). Une diapositive = un titre et quelques puces courtes ; le détail va dans les notes de l'orateur. Thèmes : " + string.Join(", ", SlideThemes.All.Select(t => t.Id)) + ".", """
            { "type": "object", "properties": {
                "title": { "type": "string" }, "subject": { "type": "string" }, "chapter": { "type": "string" },
                "theme": { "type": "string" },
                "slides": { "type": "array", "items": { "type": "object", "properties": {
                    "title": { "type": "string" },
                    "bullets": { "type": "array", "items": { "type": "string" } },
                    "notes": { "type": "string", "description": "Ce que l'élève dit à l'oral" },
                    "section": { "type": "boolean", "description": "Vrai pour une diapositive de titre de partie" } },
                  "required": ["title"] } } },
              "required": ["title", "subject", "slides"] }
            """),
        Def("open_item", "Ouvre un élément dans l'application pour que l'élève le voie.", """
            { "type": "object", "properties": { "item_id": { "type": "string" } }, "required": ["item_id"] }
            """),
    };

    // ------------------------------------------------------------------ Exécution

    public string Execute(AiToolCall call, out bool isError)
    {
        isError = false;
        try
        {
            if (!_allowWrite && WriteTools.Contains(call.Name))
                throw new ToolException("L'élève a désactivé les modifications par l'IA : tu peux seulement lire.");
            var input = call.Input.ValueKind == JsonValueKind.Object ? call.Input : JsonHelpers.EmptyObject();
            return call.Name switch
            {
                "list_library" => ListLibrary(Str(input, "subject")),
                "read_item" => ReadItem(Item(input)),
                "search" => Search(Req(input, "query")),
                "get_progress" => Progress(),
                "create_subject" => CreateSubject(input),
                "create_document" => CreateDocument(input),
                "append_to_document" => AppendToDocument(input),
                "create_flashcards" => CreateFlashcards(input),
                "update_flashcard" => UpdateFlashcard(input),
                "create_quiz" => CreateQuiz(input),
                "create_slideshow" => CreateSlideshow(input),
                "open_item" => OpenItem(Item(input)),
                _ => throw new ToolException($"Outil inconnu : {call.Name}.")
            };
        }
        catch (ToolException ex)
        {
            isError = true;
            Events.Add(new StudyToolEvent(call.Name, ex.Message, true, null));
            return ex.Message;
        }
        catch (Exception ex)
        {
            isError = true;
            Events.Add(new StudyToolEvent(call.Name, "Erreur : " + ex.Message, true, null));
            return "Erreur pendant l'exécution de l'outil : " + ex.Message;
        }
    }

    private sealed class ToolException : Exception
    {
        public ToolException(string m) : base(m) { }
    }

    private static string? Str(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length > 0 ? v.GetString()!.Trim() : null;

    private static string Req(JsonElement o, string name) =>
        Str(o, name) ?? throw new ToolException($"Le paramètre « {name} » est obligatoire.");

    private static bool? Bool(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    private static double? Num(JsonElement o, string name)
    {
        if (!o.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && QuizGrader.TryParseNumber(v.GetString()!, out var d)) return d;
        return null;
    }

    private static List<string> StrList(JsonElement o, string name)
    {
        var list = new List<string>();
        if (o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var x in v.EnumerateArray())
                if (x.ValueKind == JsonValueKind.String && x.GetString()!.Trim().Length > 0) list.Add(x.GetString()!.Trim());
        return list;
    }

    private static IEnumerable<JsonElement> Arr(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().ToList() : Enumerable.Empty<JsonElement>();

    private LibraryItem Item(JsonElement input)
    {
        var id = Req(input, "item_id");
        return _store.GetItem(id) ?? _store.Library.Items.FirstOrDefault(i => string.Equals(i.Title, id, StringComparison.OrdinalIgnoreCase))
               ?? throw new ToolException($"Aucun élément avec l'identifiant « {id} ». Appelle list_library pour voir les identifiants.");
    }

    private (Subject Subject, string? ChapterId) Place(JsonElement input)
    {
        var name = Str(input, "subject") ?? "Divers";
        var subject = _store.Library.Subjects.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (subject == null)
        {
            var color = SubjectIcons.Colors[_store.Library.Subjects.Count % SubjectIcons.Colors.Count];
            subject = _store.AddSubject(name, color, SubjectIcons.All[0].Glyph);
        }
        string? chapterId = null;
        if (Str(input, "chapter") is { } ch)
            chapterId = (subject.Chapters.FirstOrDefault(c => string.Equals(c.Name, ch, StringComparison.OrdinalIgnoreCase)) ?? _store.AddChapter(subject, ch)).Id;
        return (subject, chapterId);
    }

    private static string KindName(ItemKind k) => k switch
    {
        ItemKind.Document => "document", ItemKind.Slideshow => "diaporama", ItemKind.Deck => "fiches", ItemKind.Quiz => "quiz", _ => ""
    };

    // ------------------------------------------------------------------ Lecture

    private string ListLibrary(string? subjectFilter)
    {
        var sb = new StringBuilder();
        foreach (var s in _store.Library.Subjects.OrderBy(s => s.Order))
        {
            if (subjectFilter != null && !s.Name.Contains(subjectFilter, StringComparison.OrdinalIgnoreCase)) continue;
            sb.AppendLine($"## {s.Name}" + (s.Chapters.Count > 0 ? " — chapitres : " + string.Join(", ", s.Chapters.OrderBy(c => c.Order).Select(c => c.Name)) : ""));
            var items = _store.Library.Items.Where(i => i.SubjectId == s.Id).OrderBy(i => i.Kind).ThenBy(i => i.Title).ToList();
            if (items.Count == 0) sb.AppendLine("(vide)");
            foreach (var i in items)
            {
                var chapter = s.Chapters.FirstOrDefault(c => c.Id == i.ChapterId)?.Name;
                var extra = i.Kind switch
                {
                    ItemKind.Deck => $", {_store.LoadDeck(i.Id).Cards.Count} fiches",
                    ItemKind.Quiz => $", {_store.LoadQuiz(i.Id).Questions.Count} questions",
                    ItemKind.Slideshow => $", {_store.LoadSlideshow(i.Id).Slides.Count} diapositives",
                    _ => ""
                };
                sb.AppendLine($"- [{i.Id}] {KindName(i.Kind)} « {i.Title} »" + (chapter != null ? $" (chapitre {chapter})" : "") + extra);
            }
            sb.AppendLine();
        }
        Events.Add(new StudyToolEvent("list_library", "A consulté la bibliothèque", false, null));
        return sb.Length == 0 ? "La bibliothèque est vide." : sb.ToString();
    }

    public string ItemText(LibraryItem item, int maxChars = 60000)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{KindName(item.Kind)} « {item.Title} » (id {item.Id})");
        switch (item.Kind)
        {
            case ItemKind.Document:
                var txt = _store.DocumentTextPath(item.Id);
                var seed = DefaultContent.SeedPath(_store, item.Id);
                if (File.Exists(txt)) sb.AppendLine(File.ReadAllText(txt));
                else if (File.Exists(seed)) sb.AppendLine(File.ReadAllText(seed));
                else sb.AppendLine("(document vide)");
                break;
            case ItemKind.Deck:
                foreach (var c in _store.LoadDeck(item.Id).Cards)
                {
                    var level = c.IsNew ? "nouvelle" : Srs.IsMastered(c) ? "maîtrisée" : c.Lapses >= 2 ? $"difficile ({c.Lapses} oublis)" : "en cours";
                    sb.AppendLine($"- [{c.Id}] {c.Front} → {c.Back} ({level})");
                }
                break;
            case ItemKind.Quiz:
                int n = 1;
                foreach (var q in _store.LoadQuiz(item.Id).Questions)
                    sb.AppendLine($"{n++}. [{q.Type}] {(q.Type == QuestionType.FillBlanks ? q.ClozeText : q.Prompt)} — réponse : {QuizGrader.CorrectAnswerText(q)}");
                break;
            case ItemKind.Slideshow:
                int k = 1;
                foreach (var s in _store.LoadSlideshow(item.Id).Slides)
                {
                    sb.AppendLine($"Diapositive {k++} :");
                    foreach (var e in s.Elements.Where(e => e.Type == SlideElementType.Text && e.Text.Trim().Length > 0))
                        sb.AppendLine((e.IsTitle ? "  Titre : " : "  ") + e.Text.Replace("\n", " / "));
                    if (!string.IsNullOrWhiteSpace(s.Notes)) sb.AppendLine("  Notes : " + s.Notes);
                }
                break;
        }
        var text = sb.ToString();
        return text.Length > maxChars ? text[..maxChars] + "\n[… contenu tronqué, trop long]" : text;
    }

    private string ReadItem(LibraryItem item)
    {
        Events.Add(new StudyToolEvent("read_item", $"A lu « {item.Title} »", false, null));
        return ItemText(item);
    }

    private string Search(string query)
    {
        var q = QuizGrader.Normalize(query);
        var hits = new List<string>();
        foreach (var item in _store.Library.Items)
        {
            var content = QuizGrader.Normalize(ItemText(item, 200000));
            var idx = content.IndexOf(q, StringComparison.Ordinal);
            if (idx < 0) continue;
            var start = Math.Max(0, idx - 80);
            var excerpt = content.Substring(start, Math.Min(200, content.Length - start)).Replace('\n', ' ');
            hits.Add($"- [{item.Id}] {KindName(item.Kind)} « {item.Title} » : …{excerpt}…");
            if (hits.Count >= 25) break;
        }
        Events.Add(new StudyToolEvent("search", $"A cherché « {query} » ({hits.Count} résultat(s))", false, null));
        return hits.Count == 0 ? "Aucun résultat." : string.Join("\n", hits);
    }

    private string Progress()
    {
        var s = new StatsCalculator(_store);
        var sb = new StringBuilder();
        sb.AppendLine($"Aujourd'hui : {s.DueToday} fiches à revoir, {s.NewAvailableToday} nouvelles possibles, {s.ReviewsToday} révisions déjà faites.");
        sb.AppendLine($"Jours de travail d'affilée : {s.StreakDays}. Pomodoro cette semaine : {s.MinutesThisWeek} min.");
        if (s.Retention30Days is { } r) sb.AppendLine($"Bonnes réponses sur 30 jours : {r:0} %.");
        if (s.QuizAverage() is { } qa) sb.AppendLine($"Moyenne aux quiz : {qa:0} %.");
        sb.AppendLine("Maîtrise par matière :");
        foreach (var m in s.MasteryBySubject().Where(m => m.TotalCards > 0))
            sb.AppendLine($"- {m.Subject.Name} : {m.Percent:0} % ({m.Mastered}/{m.TotalCards} fiches maîtrisées, {m.Due} à revoir)");
        var hard = _store.AllDecks().SelectMany(d => d.Deck.Cards.Select(c => (d.Item, c))).Where(x => x.c.Lapses > 0)
            .OrderByDescending(x => x.c.Lapses).Take(15).ToList();
        if (hard.Count > 0)
        {
            sb.AppendLine("Fiches les plus souvent oubliées :");
            foreach (var (item, c) in hard) sb.AppendLine($"- « {c.Front} » → {c.Back} ({c.Lapses} oublis, paquet « {item.Title} »)");
        }
        var recent = s.RecentQuizzes(8);
        if (recent.Count > 0)
        {
            sb.AppendLine("Derniers quiz :");
            foreach (var (res, title) in recent) sb.AppendLine($"- {title} : {(res.Max == 0 ? 0 : res.Score / res.Max * 100):0} % le {res.Time:dd/MM}");
        }
        var exams = _store.Library.Exams.Where(e => e.Date >= DateTime.Today).OrderBy(e => e.Date).ToList();
        if (exams.Count > 0)
            sb.AppendLine("Examens : " + string.Join(" ; ", exams.Select(e => $"{e.Name} dans {(e.Date - DateTime.Today).Days} jours ({e.Date:dd/MM/yyyy})")));
        Events.Add(new StudyToolEvent("get_progress", "A consulté tes statistiques", false, null));
        return sb.ToString();
    }

    // ------------------------------------------------------------------ Écriture

    private string CreateSubject(JsonElement input)
    {
        var name = Req(input, "name");
        var existing = _store.Library.Subjects.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        var subject = existing ?? _store.AddSubject(name, SubjectIcons.Colors[_store.Library.Subjects.Count % SubjectIcons.Colors.Count], SubjectIcons.All[0].Glyph);
        var added = new List<string>();
        foreach (var ch in StrList(input, "chapters"))
            if (!subject.Chapters.Any(c => string.Equals(c.Name, ch, StringComparison.OrdinalIgnoreCase)))
            {
                _store.AddChapter(subject, ch);
                added.Add(ch);
            }
        Events.Add(new StudyToolEvent("create_subject", existing == null ? $"A créé la matière « {name} »" : $"A complété la matière « {name} »", false, null));
        return (existing == null ? $"Matière « {name} » créée." : $"La matière « {name} » existait déjà.") +
               (added.Count > 0 ? " Chapitres ajoutés : " + string.Join(", ", added) + "." : "");
    }

    private string CreateDocument(JsonElement input)
    {
        var title = Req(input, "title");
        var content = Req(input, "content");
        var (subject, chapterId) = Place(input);
        var item = _store.CreateItem(ItemKind.Document, title, subject.Id, chapterId);
        File.WriteAllText(DefaultContent.SeedPath(_store, item.Id), content);
        // Texte brut pour la recherche et la lecture par l'IA (remplacé à la première ouverture)
        File.WriteAllText(_store.DocumentTextPath(item.Id), content);
        Events.Add(new StudyToolEvent("create_document", $"A créé le document « {title} » ({subject.Name})", false, item));
        return $"Document créé : [{item.Id}] « {title} » dans {subject.Name}.";
    }

    private string AppendToDocument(JsonElement input)
    {
        var item = Item(input);
        if (item.Kind != ItemKind.Document) throw new ToolException("Cet élément n'est pas un document.");
        var content = Req(input, "content");
        var seed = DefaultContent.SeedPath(_store, item.Id);
        if (!File.Exists(_store.ContentPath(item)))
        {
            File.AppendAllText(seed, "\n\n" + content);
            File.AppendAllText(_store.DocumentTextPath(item.Id), "\n\n" + content);
        }
        else if (_ui != null) _ui.AppendToDocument(item, content);
        else throw new ToolException("Impossible de modifier ce document ici.");
        _store.Touch(item);
        Events.Add(new StudyToolEvent("append_to_document", $"A complété le document « {item.Title} »", false, item));
        return $"Contenu ajouté à la fin de « {item.Title} ».";
    }

    private string CreateFlashcards(JsonElement input)
    {
        var cards = Arr(input, "cards")
            .Select(c => new Flashcard { Front = Str(c, "front") ?? "", Back = Str(c, "back") ?? "" })
            .Where(c => c.Front.Length > 0 && c.Back.Length > 0).ToList();
        if (cards.Count == 0) throw new ToolException("Aucune fiche valide : chaque fiche a besoin d'un recto (front) et d'un verso (back).");
        LibraryItem item;
        if (Str(input, "deck_id") is { } deckId)
        {
            item = _store.GetItem(deckId) is { Kind: ItemKind.Deck } d ? d : throw new ToolException($"Aucun paquet de fiches avec l'identifiant « {deckId} ».");
        }
        else
        {
            var title = Str(input, "title") ?? "Fiches de révision";
            var (subject, chapterId) = Place(input);
            item = _store.CreateItem(ItemKind.Deck, title, subject.Id, chapterId);
        }
        var deck = _store.LoadDeck(item.Id);
        deck.Cards.AddRange(cards);
        _store.SaveDeck(deck);
        _store.Touch(item);
        Events.Add(new StudyToolEvent("create_flashcards", $"A ajouté {cards.Count} fiches dans « {item.Title} »", false, item));
        return $"{cards.Count} fiches ajoutées dans [{item.Id}] « {item.Title} » (total : {deck.Cards.Count}).";
    }

    private string UpdateFlashcard(JsonElement input)
    {
        var deckId = Req(input, "deck_id");
        var item = _store.GetItem(deckId) is { Kind: ItemKind.Deck } d ? d : throw new ToolException($"Aucun paquet avec l'identifiant « {deckId} ».");
        var deck = _store.LoadDeck(item.Id);
        var cardId = Req(input, "card_id");
        var card = deck.Cards.FirstOrDefault(c => c.Id == cardId) ?? throw new ToolException($"Aucune fiche « {cardId} » dans ce paquet. Appelle read_item pour voir les identifiants.");
        if (Str(input, "front") is { } f) card.Front = f;
        if (Str(input, "back") is { } b) card.Back = b;
        _store.SaveDeck(deck);
        Events.Add(new StudyToolEvent("update_flashcard", $"A corrigé une fiche de « {item.Title} »", false, item));
        return "Fiche corrigée.";
    }

    public static QuizQuestion ParseQuestion(JsonElement q)
    {
        var typeText = Str(q, "type") ?? "MultipleChoice";
        if (!Enum.TryParse<QuestionType>(typeText, true, out var type)) type = QuestionType.MultipleChoice;
        var question = new QuizQuestion
        {
            Type = type,
            Prompt = Str(q, "prompt") ?? (type == QuestionType.FillBlanks ? "Complète la phrase." : ""),
            Explanation = Str(q, "explanation") ?? "",
            CorrectBool = Bool(q, "correct_bool") ?? true,
            AcceptedAnswers = StrList(q, "accepted_answers"),
            ClozeText = Str(q, "cloze_text") ?? "",
            Items = StrList(q, "items"),
            NumericAnswer = Num(q, "numeric_answer") ?? 0,
            Tolerance = Math.Abs(Num(q, "tolerance") ?? 0),
            Unit = Str(q, "unit") ?? "",
            Sentence = Str(q, "sentence") ?? "",
        };
        foreach (var c in Arr(q, "choices"))
            if (Str(c, "text") is { } t) question.Choices.Add(new QuizChoice { Text = t, IsCorrect = Bool(c, "correct") ?? false });
        foreach (var p in Arr(q, "pairs"))
            if (Str(p, "left") is { } l && Str(p, "right") is { } r) question.Pairs.Add(new MatchPair { Left = l, Right = r });
        return question;
    }

    private string CreateQuiz(JsonElement input)
    {
        var title = Req(input, "title");
        var parsed = Arr(input, "questions").Select(ParseQuestion).ToList();
        var valid = parsed.Where(q => QuizGrader.Validate(q) == null).ToList();
        var rejected = parsed.Select((q, i) => (q, i)).Where(x => QuizGrader.Validate(x.q) != null)
            .Select(x => $"question {x.i + 1} ({x.q.Type}) : {QuizGrader.Validate(x.q)}").ToList();
        if (valid.Count == 0)
            throw new ToolException("Aucune question valide. " + string.Join(" ; ", rejected));
        var (subject, chapterId) = Place(input);
        var item = _store.CreateItem(ItemKind.Quiz, title, subject.Id, chapterId);
        var quiz = _store.LoadQuiz(item.Id);
        quiz.Questions.AddRange(valid);
        quiz.SecondsPerQuestion = (int)Math.Clamp(Num(input, "seconds_per_question") ?? 0, 0, 600);
        quiz.ExamMode = Bool(input, "exam_mode") ?? false;
        _store.SaveQuiz(quiz);
        Events.Add(new StudyToolEvent("create_quiz", $"A créé le quiz « {title} » ({valid.Count} questions)", false, item));
        return $"Quiz créé : [{item.Id}] « {title} » avec {valid.Count} questions." +
               (rejected.Count > 0 ? " Questions ignorées car incomplètes : " + string.Join(" ; ", rejected) : "");
    }

    private string CreateSlideshow(JsonElement input)
    {
        var title = Req(input, "title");
        var slides = Arr(input, "slides").ToList();
        if (slides.Count == 0) throw new ToolException("Il faut au moins une diapositive.");
        var (subject, chapterId) = Place(input);
        var item = _store.CreateItem(ItemKind.Slideshow, title, subject.Id, chapterId);
        var show = new Slideshow { Id = item.Id, Transition = SlideTransition.Fade };
        var themeId = Str(input, "theme");
        show.ThemeId = themeId != null && SlideThemes.All.Any(t => t.Id == themeId) ? themeId : "ocean";
        show.Slides.Add(SlideshowFactory.CreateSlide(SlideLayout.TitleSlide, title, subject.Name));
        foreach (var s in slides)
        {
            var bullets = StrList(s, "bullets");
            var layout = Bool(s, "section") == true ? SlideLayout.SectionHeader : bullets.Count == 0 ? SlideLayout.SectionHeader : SlideLayout.TitleAndContent;
            var slide = SlideshowFactory.CreateSlide(layout, Str(s, "title") ?? "", layout == SlideLayout.SectionHeader ? (bullets.FirstOrDefault() ?? "") : string.Join("\n", bullets));
            slide.Notes = Str(s, "notes") ?? "";
            show.Slides.Add(slide);
        }
        _store.SaveSlideshow(show);
        Events.Add(new StudyToolEvent("create_slideshow", $"A créé le diaporama « {title} » ({show.Slides.Count} diapositives)", false, item));
        return $"Diaporama créé : [{item.Id}] « {title} » avec {show.Slides.Count} diapositives (thème {show.ThemeId}).";
    }

    private string OpenItem(LibraryItem item)
    {
        _ui?.Open(item);
        Events.Add(new StudyToolEvent("open_item", $"A ouvert « {item.Title} »", false, item));
        return $"« {item.Title} » est ouvert à l'écran.";
    }
}

/// <summary>L'assistant : envoie les messages à l'IA et exécute les outils qu'elle demande, jusqu'à la réponse finale.</summary>
public sealed class StudyAssistant
{
    public const int MaxToolRounds = 20;
    private readonly IAiConversation _conversation;
    private readonly StudyTools _tools;

    public event Action<StudyToolEvent>? ToolUsed;

    public StudyAssistant(IAiConversation conversation, StudyTools tools)
    {
        _conversation = conversation;
        _tools = tools;
    }

    public static string SystemPrompt(ProfileStore store) =>
        $"""
        Tu es l'assistant d'apprentissage intégré à StudyDesk, une application qui aide des collégiens, des lycéens et des étudiants à apprendre.
        Tu parles à {store.Profile.Name}. Réponds en français, avec des phrases simples et claires, adaptées à un élève. Tutoie-le.
        Nous sommes le {DateTime.Now.ToString("dddd d MMMM yyyy", new CultureInfo("fr-FR"))}.

        Tu as accès à sa bibliothèque grâce à des outils : tu peux lire ses cours, ses fiches, ses quiz et ses diaporamas, voir sa progression, et créer ou compléter des contenus.
        - Avant de parler de ses cours, lis-les avec les outils plutôt que de deviner. Commence par list_library si tu ne connais pas les identifiants.
        - Quand l'élève demande de créer quelque chose (fiches, quiz, document, diaporama), crée-le vraiment avec l'outil, puis dis en une phrase ce que tu as créé et où.
        - Base-toi sur ses cours quand ils existent. Si tu ajoutes des connaissances générales, elles doivent être exactes et du niveau de l'élève.
        - Pour un quiz, varie les types de questions et ajoute une courte explication aux questions difficiles.
        - Pour des fiches : une idée par fiche, une question précise au recto, une réponse courte au verso.
        - Aide l'élève à comprendre plutôt que de faire ses devoirs à sa place : explique, donne des exemples, pose-lui des questions.
        - Ne dis jamais qu'un contenu a été créé si l'outil a renvoyé une erreur.
        """;

    /// <summary>Envoie un message de l'élève et renvoie la réponse finale de l'IA (après les outils).</summary>
    public async Task<AiReply> AskAsync(string message, CancellationToken ct)
    {
        var reply = await _conversation.SendUserAsync(message, ct);
        var text = new StringBuilder(reply.Text);
        string? notice = reply.Notice;
        for (int round = 0; round < MaxToolRounds && reply.ToolCalls.Count > 0; round++)
        {
            ct.ThrowIfCancellationRequested();
            var results = new List<AiToolResult>();
            foreach (var call in reply.ToolCalls)
            {
                var before = _tools.Events.Count;
                var output = _tools.Execute(call, out var isError);
                foreach (var e in _tools.Events.Skip(before)) ToolUsed?.Invoke(e);
                results.Add(new AiToolResult(call, output, isError));
            }
            reply = await _conversation.SendToolResultsAsync(results, ct);
            if (reply.Text.Length > 0)
            {
                if (text.Length > 0) text.Append("\n\n");
                text.Append(reply.Text);
            }
            notice = reply.Notice ?? notice;
        }
        if (reply.ToolCalls.Count > 0) notice = "L'assistant a fait beaucoup d'actions d'un coup et s'est arrêté. Demande-lui de continuer si besoin.";
        var final = new AiReply { Text = text.ToString().Trim(), Notice = notice };
        return final;
    }
}

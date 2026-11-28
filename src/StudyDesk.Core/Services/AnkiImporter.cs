using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using StudyDesk.Core.Models;

namespace StudyDesk.Core.Services;

/// <summary>Résultat de la lecture d'un paquet Anki.</summary>
public sealed class AnkiDeckData
{
    public string Title { get; set; } = "";
    public List<(string Front, string Back, string? FrontImage, string? BackImage)> Cards { get; } = new();
    public List<string> Clozes { get; } = new();
    public Dictionary<string, byte[]> Media { get; } = new();
    public int Skipped { get; set; }
}

/// <summary>
/// Importe les paquets Anki (.apkg / .colpkg), le format des milliers de paquets de fiches gratuits partagés sur Internet
/// (par exemple sur ankiweb.net/shared/decks). Gère l'ancien format (collection.anki2 / anki21) et le nouveau (anki21b, compressé zstd).
/// </summary>
public static class AnkiImporter
{
    private static readonly Regex Tag = new("<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Br = new(@"<\s*(br|/div|/p|/li)\s*/?>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Img = new("<img[^>]*src=[\"']?([^\"' >]+)[\"']?[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Sound = new(@"\[sound:[^\]]+\]", RegexOptions.Compiled);
    private static readonly Regex ClozeRx = new(@"\{\{c\d+::(.*?)(::(.*?))?\}\}", RegexOptions.Compiled | RegexOptions.Singleline);

    public static AnkiDeckData Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var data = new AnkiDeckData { Title = Path.GetFileNameWithoutExtension(path).Replace('_', ' ') };

        // Choisir la collection la plus récente présente dans le paquet
        var entry = zip.GetEntry("collection.anki21b") ?? zip.GetEntry("collection.anki21") ?? zip.GetEntry("collection.anki2")
                    ?? throw new InvalidDataException("Ce fichier n'est pas un paquet Anki valide.");
        var tmp = Path.Combine(Path.GetTempPath(), "studydesk-anki-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var src = entry.Open())
            using (var dst = File.Create(tmp))
            {
                if (entry.Name.EndsWith("anki21b"))
                {
                    using var z = new ZstdSharp.DecompressionStream(src);
                    z.CopyTo(dst);
                }
                else src.CopyTo(dst);
            }

            var mediaMap = ReadMediaMap(zip);
            using (var con = new SqliteConnection($"Data Source={tmp};Mode=ReadOnly;Pooling=False"))
            {
                con.Open();
                data.Title = DeckName(con) ?? data.Title;
                var clozeModels = ClozeModels(con);
                using var cmd = con.CreateCommand();
                cmd.CommandText = "SELECT mid, flds FROM notes";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var mid = r.GetInt64(0);
                    var fields = r.GetString(1).Split('\x1f');
                    if (fields.Any(f => f.Contains("Please update to the latest Anki version", StringComparison.OrdinalIgnoreCase))) { data.Skipped++; continue; }
                    if (clozeModels.Contains(mid) || ClozeRx.IsMatch(fields[0]))
                    {
                        var c = ToText(fields[0], out _);
                        if (ClozeRx.IsMatch(c)) data.Clozes.Add(c);
                        else data.Skipped++;
                        continue;
                    }
                    if (fields.Length < 2) { data.Skipped++; continue; }
                    var front = ToText(fields[0], out var frontImg);
                    var back = ToText(fields[1], out var backImg);
                    if (front.Length == 0 && frontImg == null || back.Length == 0 && backImg == null) { data.Skipped++; continue; }
                    data.Cards.Add((front, back, frontImg, backImg));
                }
            }

            // Images utilisées par les fiches
            foreach (var name in data.Cards.SelectMany(c => new[] { c.FrontImage, c.BackImage }).Where(n => n != null).Distinct())
            {
                var key = mediaMap.FirstOrDefault(kv => kv.Value == name).Key;
                var e = key == null ? null : zip.GetEntry(key);
                if (e == null) continue;
                using var s = e.Open();
                using var ms = new MemoryStream();
                if (IsZstd(e)) { using var z = new ZstdSharp.DecompressionStream(s); z.CopyTo(ms); }
                else s.CopyTo(ms);
                if (ms.Length > 0) data.Media[name!] = ms.ToArray();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(tmp); } catch { /* fichier temporaire */ }
        }
        return data;
    }

    private static bool IsZstd(ZipArchiveEntry e)
    {
        using var s = e.Open();
        var b = new byte[4];
        return s.Read(b, 0, 4) == 4 && b[0] == 0x28 && b[1] == 0xB5 && b[2] == 0x2F && b[3] == 0xFD;
    }

    /// <summary>Le fichier « media » associe les numéros des fichiers du zip à leur vrai nom (JSON dans l'ancien format).</summary>
    private static Dictionary<string, string> ReadMediaMap(ZipArchive zip)
    {
        var map = new Dictionary<string, string>();
        var e = zip.GetEntry("media");
        if (e == null) return map;
        try
        {
            using var s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var bytes = ms.ToArray();
            if (bytes.Length > 0 && bytes[0] == '{')
            {
                foreach (var p in JsonDocument.Parse(bytes).RootElement.EnumerateObject()) map[p.Name] = p.Value.GetString() ?? "";
                return map;
            }
            // Nouveau format : liste protobuf compressée (zstd) ; on lit les noms dans l'ordre
            byte[] raw = bytes;
            if (bytes.Length > 4 && bytes[0] == 0x28 && bytes[1] == 0xB5)
            {
                using var z = new ZstdSharp.DecompressionStream(new MemoryStream(bytes));
                using var outMs = new MemoryStream();
                z.CopyTo(outMs);
                raw = outMs.ToArray();
            }
            int index = 0, pos = 0;
            while (pos < raw.Length)
            {
                var key = raw[pos++];
                if (key != 0x0A) break; // champ 1, longueur variable : une entrée
                var len = (int)ReadVarint(raw, ref pos);
                var end = pos + len;
                while (pos < end)
                {
                    var k = raw[pos++];
                    if ((k & 7) == 2)
                    {
                        var l = (int)ReadVarint(raw, ref pos);
                        if (k >> 3 == 1) map[index.ToString()] = System.Text.Encoding.UTF8.GetString(raw, pos, l);
                        pos += l;
                    }
                    else if ((k & 7) == 0) ReadVarint(raw, ref pos);
                    else break;
                }
                pos = end;
                index++;
            }
        }
        catch { /* pas d'images */ }
        return map;
    }

    private static ulong ReadVarint(byte[] b, ref int pos)
    {
        ulong v = 0;
        int shift = 0;
        while (pos < b.Length)
        {
            var x = b[pos++];
            v |= (ulong)(x & 0x7F) << shift;
            if ((x & 0x80) == 0) break;
            shift += 7;
        }
        return v;
    }

    private static string? DeckName(SqliteConnection con)
    {
        try
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT name FROM decks WHERE id <> 1 ORDER BY id LIMIT 1";
            if (cmd.ExecuteScalar() is string n && n.Length > 0) return n.Replace("\u001f", " › ");
        }
        catch { /* ancien format */ }
        try
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT decks FROM col LIMIT 1";
            if (cmd.ExecuteScalar() is string json && json.Length > 2)
                foreach (var d in JsonDocument.Parse(json).RootElement.EnumerateObject())
                    if (d.Name != "1" && d.Value.TryGetProperty("name", out var name)) return name.GetString()?.Replace("::", " › ");
        }
        catch { /* pas de nom */ }
        return null;
    }

    private static HashSet<long> ClozeModels(SqliteConnection con)
    {
        var set = new HashSet<long>();
        try
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT models FROM col LIMIT 1";
            if (cmd.ExecuteScalar() is string json && json.Length > 2)
                foreach (var m in JsonDocument.Parse(json).RootElement.EnumerateObject())
                    if (m.Value.TryGetProperty("type", out var t) && t.GetInt32() == 1 && long.TryParse(m.Name, out var id)) set.Add(id);
        }
        catch { /* nouveau format : détection par le texte {{c1::…}} */ }
        return set;
    }

    /// <summary>Convertit un champ Anki (HTML) en texte, et repère la première image.</summary>
    public static string ToText(string html, out string? image)
    {
        image = null;
        var m = Img.Match(html);
        if (m.Success) image = WebUtility.HtmlDecode(m.Groups[1].Value);
        var t = Br.Replace(html, "\n");
        t = Sound.Replace(t, "");
        t = Tag.Replace(t, "");
        t = WebUtility.HtmlDecode(t).Replace(' ', ' ');
        t = Regex.Replace(t, @"[ \t]+", " ");
        t = Regex.Replace(t, @"\n\s*\n+", "\n");
        return t.Trim();
    }

    /// <summary>« Le roi {{c1::Louis XVI}} meurt en {{c2::1793}}. » → texte à trous StudyDesk.</summary>
    public static string ClozeToStudyDesk(string cloze) =>
        ClozeRx.Replace(cloze, m => "[" + m.Groups[1].Value.Replace("[", "(").Replace("]", ")") + "]");

    /// <summary>Ajoute le paquet dans la bibliothèque : un paquet de fiches, et un quiz pour les textes à trous.</summary>
    public static (LibraryItem? Deck, LibraryItem? Quiz, int Cards, int Clozes) Import(ProfileStore store, string path, string subjectId, string? chapterId)
    {
        var data = Read(path);
        LibraryItem? deckItem = null, quizItem = null;
        var cards = new List<Flashcard>();
        foreach (var (front, back, fi, bi) in data.Cards)
        {
            var c = new Flashcard { Front = front, Back = back };
            if (fi != null && data.Media.TryGetValue(fi, out var fb)) c.FrontImage = store.ImportMedia(fb, Path.GetExtension(fi));
            if (bi != null && data.Media.TryGetValue(bi, out var bb)) c.BackImage = store.ImportMedia(bb, Path.GetExtension(bi));
            cards.Add(c);
        }
        // Les textes à trous deviennent aussi des fiches (phrase à trous → phrase complète)
        foreach (var cz in data.Clozes)
            cards.Add(new Flashcard { Front = ClozeRx.Replace(cz, m => "[…" + (m.Groups[3].Success ? " " + m.Groups[3].Value : "") + "]"), Back = ClozeRx.Replace(cz, m => m.Groups[1].Value) });

        if (cards.Count > 0)
        {
            deckItem = store.CreateItem(ItemKind.Deck, data.Title, subjectId, chapterId);
            var deck = store.LoadDeck(deckItem.Id);
            deck.Cards.AddRange(cards);
            store.SaveDeck(deck);
        }
        if (data.Clozes.Count > 0)
        {
            quizItem = store.CreateItem(ItemKind.Quiz, data.Title + " — textes à trous", subjectId, chapterId);
            var quiz = store.LoadQuiz(quizItem.Id);
            foreach (var cz in data.Clozes.Take(200))
            {
                var q = new QuizQuestion { Type = QuestionType.FillBlanks, Prompt = "Complète.", ClozeText = ClozeToStudyDesk(cz) };
                if (QuizGrader.Validate(q) == null) quiz.Questions.Add(q);
            }
            store.SaveQuiz(quiz);
        }
        return (deckItem, quizItem, cards.Count, data.Clozes.Count);
    }
}

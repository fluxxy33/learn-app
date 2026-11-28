<div align="center">

<img src="docs/logo.png" width="96" alt="Logo StudyDesk">

# StudyDesk

**Écris tes cours, prépare tes exposés, crée tes fiches et tes quiz, et révise au bon moment, sur PC comme sur téléphone.**

Pour les collégiens, les lycéens et les étudiants · 100 % gratuit · Fonctionne sans Internet

[![Compilation](https://github.com/fluxxy33/learn-app/actions/workflows/build.yml/badge.svg)](https://github.com/fluxxy33/learn-app/actions/workflows/build.yml)
![Windows 10 et 11](https://img.shields.io/badge/Windows-10%20%7C%2011-2F62D9)
![Langue : français](https://img.shields.io/badge/langue-fran%C3%A7ais-2F62D9)

### [⬇️ Télécharger StudyDesk pour Windows](https://github.com/fluxxy33/learn-app/releases/latest/download/StudyDesk.exe)

<sub>Un seul fichier de 65 Mo, rien à installer</sub>

<br>

<img src="docs/screenshots/accueil.jpg" width="860" alt="Écran d'accueil de StudyDesk">

</div>

---

## Installation en 1 minute

| | |
|:-:|---|
| **1** | **[Télécharge StudyDesk.exe](https://github.com/fluxxy33/learn-app/releases/latest/download/StudyDesk.exe)**. Tu peux le ranger où tu veux, par exemple sur le Bureau. |
| **2** | **Double-clique dessus.** La première fois, Windows peut afficher « Windows a protégé votre ordinateur » : clique sur **Informations complémentaires**, puis sur **Exécuter quand même**. Ce message apparaît pour toutes les applications qui ne sont pas vendues dans le Microsoft Store. |
| **3** | **Écris ton prénom.** C'est prêt : des matières et quelques exemples sont déjà créés pour te montrer comment tout fonctionne. |

> [!TIP]
> Pour retrouver StudyDesk facilement, fais un clic droit sur `StudyDesk.exe` puis **Épingler à la barre des tâches** (ou **Afficher d'autres options › Envoyer vers › Bureau**).

**Configuration :** Windows 10 ou Windows 11, 64 bits. Pas besoin d'installer .NET ni quoi que ce soit d'autre.

**Mettre à jour :** télécharge la nouvelle version et remplace l'ancien fichier. Tes cours et tes fiches ne sont pas touchés.

**Désinstaller :** supprime `StudyDesk.exe`. Pour effacer aussi tes données, supprime le dossier `%APPDATA%\StudyDesk` (colle ce chemin dans la barre d'adresse de l'Explorateur de fichiers).

---

## Ce que tu peux faire

### 📚 Tout ranger par matière
Crée tes matières avec leur couleur et leur icône, puis des chapitres. La recherche trouve un mot même à l'intérieur de tes cours.

<img src="docs/screenshots/bibliotheque.jpg" width="860" alt="Bibliothèque par matières">

### ✏️ Écrire ses cours
Un éditeur de texte complet : titres, gras, couleurs, surlignage, listes, tableaux, encadrés « À retenir », images, dessins et schémas, correcteur orthographique, enregistrement automatique. Des modèles sont prêts à l'emploi : fiche de cours, prise de notes Cornell, dissertation, commentaire de texte, compte rendu de TP.

<img src="docs/screenshots/document.jpg" width="860" alt="Éditeur de documents">

### 🖼️ Préparer un exposé
24 thèmes décorés (cahier d'écolier, tableau noir, parchemin, néon…), des mises en page toutes faites, des images, des formes et des flèches, le dessin à main levée, des notes pour l'oral et des transitions. Le modèle **Exposé** crée directement le plan attendu (introduction, parties, conclusion, sources), avec des conseils.

<img src="docs/screenshots/diaporama.jpg" width="860" alt="Éditeur de diaporamas">

En **mode présentation** (touche F5) : flèches pour avancer, **N** pour voir tes notes, **B** pour un écran noir.

<img src="docs/screenshots/presentation.jpg" width="860" alt="Présentation en plein écran">

### 🃏 Réviser avec des fiches
Une question au recto, la réponse au verso, avec des images si tu veux. StudyDesk utilise la **répétition espacée** : chaque fiche revient juste avant que tu l'oublies. Tu révises moins longtemps et tu retiens beaucoup mieux.

<table>
<tr>
<td><img src="docs/screenshots/fiches.jpg" alt="Éditeur de fiches"></td>
<td><img src="docs/screenshots/revision.jpg" alt="Séance de révision"></td>
</tr>
</table>

Pour t'entraîner, tu peux aussi **écrire la réponse au clavier** : StudyDesk vérifie en ignorant les accents et les petites fautes.

### ❓ Se tester avec des quiz
Neuf types de questions :
- **QCM** et **vrai / faux** ;
- **texte à trous** et **réponse courte** (les accents et les petites fautes de frappe ne comptent pas) ;
- **relier**, **remettre dans l'ordre** (dates, étapes) et **classer** dans des catégories ;
- **calcul** avec une marge et une unité ;
- **phrase à reconstituer**, idéal pour les langues.

Ajoute un **chrono** par question ou passe en **mode examen**, avec la correction seulement à la fin. Tu vois ensuite ton score et ce qu'il faut retravailler.

<img src="docs/screenshots/quiz.jpg" width="860" alt="Quiz">

### 🤖 Assistant IA (facultatif)
Connecte ton propre compte **Claude**, **ChatGPT**, **Gemini** ou **Mistral**, ou une IA gratuite qui tourne sur ton PC avec **Ollama**. L'assistant a accès à ta bibliothèque. Il peut :
- **lire tes cours**, tes fiches et tes quiz, et voir ta progression ;
- **créer** des fiches, des quiz variés, des documents et des diaporamas, directement dans la bonne matière ;
- **compléter** un document, **corriger** des fiches et te dire **quoi réviser** ;
- **t'expliquer** une notion avec des exemples, puis te poser des questions.

Dans chaque éditeur, l'onglet **IA** propose des actions en un clic : *Expliquer*, *Fiches IA*, *Quiz IA*, *Résumé*, *Relire*, *Exposé IA*… Ta clé API reste chiffrée sur ton PC, et tu peux mettre l'assistant en **lecture seule**.

<img src="docs/screenshots/assistant.jpg" width="860" alt="Assistant IA">

#### Avec ton abonnement Claude, sans clé API
Tu as **Claude** (gratuit, Pro ou Max) ? Branche StudyDesk à l'application officielle **Claude Desktop** : tu discutes avec Claude là-bas, et il lit et crée tes fiches, quiz, documents et diaporamas dans StudyDesk. C'est ton abonnement qui est utilisé, sans clé API ni frais en plus.

1. Installe [Claude Desktop pour Windows](https://claude.ai/download) et connecte-toi.
2. Range `StudyDesk.exe` dans un dossier fixe (par exemple `Documents\StudyDesk`).
3. Dans StudyDesk : **Assistant IA › Claude Desktop › Brancher à Claude Desktop**.
4. Quitte complètement Claude Desktop (icône près de l'horloge › *Quitter*), puis rouvre-le.
5. Demande à Claude : *« Regarde mes cours StudyDesk et fais-moi 10 fiches sur la Révolution française »*.

Si StudyDesk est ouvert, ce que Claude crée apparaît tout de suite. S'il est fermé, Claude travaille quand même sur tes fichiers.

### 📦 Catalogue de contenus prêts à l'emploi
19 contenus à ajouter en un clic, chacun avec ses fiches et son quiz :
- capitales d'Europe et du monde, régions de France, grandes dates de l'histoire ;
- tables de multiplication, formules de géométrie et d'algèbre ;
- 100 verbes irréguliers anglais, vocabulaire anglais et espagnol ;
- figures de style, grammaire, connecteurs logiques ;
- tableau périodique, unités de physique, cellule, système solaire ;
- philosophes et notions de terminale.

<img src="docs/screenshots/catalogue.jpg" width="860" alt="Catalogue">

**Et des milliers de paquets gratuits sur Internet :** StudyDesk importe les paquets **Anki** (`.apkg`), le format de fiches le plus partagé au monde. Télécharge un paquet gratuit sur [AnkiWeb](https://ankiweb.net/shared/decks) (langues, médecine, droit, histoire…), puis va dans **Catalogue › Importer un paquet Anki**. Les images et les textes à trous sont repris.

### ✨ Transformer ses cours en fiches et en quiz, automatiquement
Dans un document, l'onglet **Réviser** crée les fiches pour toi :
- chaque **titre** devient une question, et le texte qui suit en devient la réponse ;
- chaque ligne **« mot : définition »** devient une fiche ;
- chaque mot **en gras** devient un texte à trous dans un quiz.

Ça marche aussi avec les diaporamas, et un paquet de fiches peut devenir un QCM. Tout se fait sur ton PC, sans IA ni connexion.

### 📱 Réviser sur son téléphone Android
Ouvre la page **Téléphone**, clique sur **Activer** et scanne le QR code avec l'appareil photo. Tu peux réviser tes fiches, faire tes quiz et lire tes cours dans le bus. Ta progression revient sur le PC. Il n'y a ni compte ni cloud : le téléphone parle directement au PC, sur ton Wi-Fi.

Pas de Wi-Fi ? **Créer le fichier hors ligne** te donne une page à ouvrir sur le téléphone, qui marche sans connexion.

<table>
<tr>
<td width="48%"><img src="docs/screenshots/telephone.jpg" alt="Connexion du téléphone par QR code"></td>
<td><img src="docs/screenshots/mobile-accueil.png" alt="Accueil sur le téléphone"></td>
<td><img src="docs/screenshots/mobile-revision.png" alt="Révision sur le téléphone"></td>
<td><img src="docs/screenshots/mobile-quiz.png" alt="Quiz sur le téléphone"></td>
</tr>
</table>

### 📈 Suivre ses progrès
Le nombre de révisions par jour, les fiches à revoir les prochains jours, les jours de travail d'affilée, le temps passé, la maîtrise de chaque matière et les résultats des quiz.

<img src="docs/screenshots/statistiques.jpg" width="860" alt="Statistiques">

### 🎓 Apprendre à apprendre
Des tutoriels courts, avec un bouton pour essayer tout de suite : la répétition espacée, écrire de bonnes fiches, mémoriser du vocabulaire, prendre des notes, faire une carte mentale, réussir un exposé, structurer une dissertation, réussir un contrôle de maths, la méthode Pomodoro, gérer le stress des examens… Et 13 modèles de documents : fiche de lecture, carte mentale, fiche méthode, planning de révisions, grand oral…

<img src="docs/screenshots/tutoriel.jpg" width="860" alt="Tutoriel">

### Et aussi
- ⏱️ **Minuteur Pomodoro** toujours visible : 25 minutes de travail, 5 minutes de pause.
- 📅 **Compte à rebours** jusqu'au brevet, au bac ou aux partiels.
- 👥 **Plusieurs profils** sur le même PC, pour les frères et sœurs.
- 🌙 **Thème clair ou sombre**, ou automatique comme Windows.
- 🔗 **Partage** : envoie un cours, des fiches ou une matière entière à un ami (fichier `.studydesk`).
- 🌍 **Images et Wikipédia** (facultatif) : cherche des images libres de droits et des résumés Wikipédia ; la source est ajoutée automatiquement.

<img src="docs/screenshots/sombre.jpg" width="860" alt="Thème sombre">

---

## Questions fréquentes

<details>
<summary><b>Faut-il Internet ?</b></summary>

Non. Tout fonctionne hors ligne. Internet sert seulement à chercher des images et des résumés Wikipédia, et tu peux désactiver ces fonctions dans les **Réglages**.
</details>

<details>
<summary><b>Où sont enregistrés mes cours ?</b></summary>

Sur ton ordinateur, dans `%APPDATA%\StudyDesk`. Rien n'est envoyé sur Internet. **Réglages › Sauvegarder** crée une copie complète dans un seul fichier `.zip`, à garder par exemple sur une clé USB.
</details>

<details>
<summary><b>Comment connecter l'assistant IA ? Est-ce payant ?</b></summary>

Ouvre **Assistant IA › Réglages de l'IA**, choisis le service, colle ta clé API, puis clique sur **Tester la connexion**. L'assistant est facultatif, et le reste de l'application fonctionne sans lui.

| Service | Où trouver la clé | Coût |
|---|---|---|
| Claude (Anthropic) | [console.anthropic.com](https://console.anthropic.com/settings/keys) | Payant à l'usage |
| ChatGPT (OpenAI) | [platform.openai.com](https://platform.openai.com/api-keys) | Payant à l'usage (l'abonnement ChatGPT Plus ne suffit pas) |
| Gemini (Google) | [aistudio.google.com](https://aistudio.google.com/apikey) | Offre gratuite limitée |
| Mistral AI | [console.mistral.ai](https://console.mistral.ai/api-keys) | Offre gratuite limitée |
| Ollama (sur ton PC) | Pas de clé : [installe Ollama](https://ollama.com/download), puis `ollama pull llama3.1` | Gratuit, rien ne sort de ton PC |
| OpenRouter, Groq, DeepSeek… | Sur le site du service | Selon le service |

**Sans clé API :** avec un compte Claude, utilise plutôt **Assistant IA › Claude Desktop** (voir [Avec ton abonnement Claude](#avec-ton-abonnement-claude-sans-clé-api)).

Quand l'assistant lit un cours, son texte est envoyé au service choisi, sauf avec Ollama. Ta clé API est chiffrée avec ton compte Windows.
</details>

<details>
<summary><b>Le téléphone ne trouve pas le PC</b></summary>

1. Vérifie que le téléphone et le PC sont sur le **même Wi-Fi** (pas en 4G ou 5G).
2. Au premier lancement, Windows demande d'autoriser StudyDesk sur le réseau : coche **Réseaux privés**. Si tu as refusé, va dans **Pare-feu Windows › Autoriser une application** et coche StudyDesk.
3. Sur les Wi-Fi publics ou ceux des établissements scolaires, les appareils ne peuvent souvent pas se voir. Utilise alors le **fichier hors ligne**.
4. Si ton PC a plusieurs adresses, choisis-en une autre dans la liste sous le QR code.
</details>

<details>
<summary><b>Et sur iPhone ?</b></summary>

La page s'ouvre aussi dans Safari, mais l'application est conçue et testée pour Android.
</details>

<details>
<summary><b>Windows dit que l'application n'est pas reconnue</b></summary>

C'est normal : SmartScreen se méfie des programmes qui ne sont pas signés par un éditeur payant. Clique sur **Informations complémentaires**, puis sur **Exécuter quand même**. StudyDesk est compilé automatiquement à partir du code de ce dépôt par GitHub Actions : tu peux vérifier chaque version dans l'onglet [Actions](https://github.com/fluxxy33/learn-app/actions).
</details>

---

## Pour les développeurs

| Dossier | Contenu |
|---|---|
| `src/StudyDesk.Core` | Données, répétition espacée, correction des quiz, conversions automatiques, catalogue, serveur local et app téléphone (`Web/phone.html`), assistant IA (`Ai/` : Claude avec le SDK officiel `Anthropic`, API Chat Completions pour OpenAI, Mistral, Ollama et les services compatibles, API Gemini). Bibliothèque .NET 10 indépendante de Windows. |
| `src/StudyDesk` | Application WPF (.NET 10) avec le thème Fluent de Windows 11. |
| `tests/StudyDesk.Tests` | Tests unitaires. |

```bash
dotnet test                              # tests
dotnet run --project src/StudyDesk       # lancer l'application (Windows)
```

À chaque envoi de code, GitHub Actions lance les tests, crée `StudyDesk.exe` et exécute `StudyDesk.exe --selftest`, qui ouvre chaque écran, fait des captures et vérifie l'enregistrement des documents ainsi que le serveur du téléphone. Pour publier une nouvelle version : onglet **Actions › Compiler StudyDesk › Run workflow**, puis indique un numéro de version (par exemple `v1.1.0`). Pousser un tag `vX.Y.Z` fonctionne aussi. L'exécutable est alors ajouté automatiquement aux [Releases](https://github.com/fluxxy33/learn-app/releases).

<div align="center">

<img src="docs/assets/banner.svg" alt="WenexaShell : un bureau façon Caelestia / Hyprland pour Windows 11" width="100%" />

<br/>

[![Dernière version](https://img.shields.io/github/v/release/Dexsirko/WenexaShell?style=for-the-badge&label=version&color=cbbaf5&labelColor=1b1624)](https://github.com/Dexsirko/WenexaShell/releases/latest)
[![Téléchargements](https://img.shields.io/github/downloads/Dexsirko/WenexaShell/total?style=for-the-badge&label=t%C3%A9l%C3%A9chargements&color=f3b8d6&labelColor=1b1624)](https://github.com/Dexsirko/WenexaShell/releases)
[![Compilation](https://img.shields.io/github/actions/workflow/status/Dexsirko/WenexaShell/build.yml?style=for-the-badge&label=compilation&color=9ad0c2&labelColor=1b1624)](https://github.com/Dexsirko/WenexaShell/actions)
[![Windows 11](https://img.shields.io/badge/Windows-10%20%2F%2011-a7c0ff?style=for-the-badge&labelColor=1b1624)](#installer)
[![Licence MIT](https://img.shields.io/badge/licence-MIT-e6e0f0?style=for-the-badge&labelColor=1b1624)](LICENSE)

**Fenêtres en tuiles, barre latérale, cadre arrondi, lanceur, tableau de bord et couleurs tirées de ton fond d'écran.**<br/>
L'esprit de [Caelestia Shell](https://github.com/caelestia-dots/shell) sur Windows, dans un seul programme léger écrit en C#.

[**Installer**](#installer) · [Fonctionnalités](#fonctionnalités) · [Raccourcis](#raccourcis) · [Configuration](#configuration) · [FAQ](#faq--dépannage) · [Compiler](#compiler-soi-même)

</div>

---

## Pourquoi WenexaShell ?

- **Un vrai bureau « rice » sans Linux.** Les tuiles de Hyprland, le cadre et les panneaux de Caelestia, les couleurs Material You, sur ton Windows de tous les jours.
- **Tout au même endroit.** Barre, lanceur, notifications, tableau de bord, Alt + Tab, gestionnaire de fichiers, thème de Spotify, Discord, VS Code et du Terminal, sans empiler cinq outils.
- **Sans risque.** Installation progressive, aucun droit administrateur, tout est réversible. Si quelque chose se passe mal, tes fenêtres et ta barre des tâches reviennent.
- **Toujours à jour.** Un bouton dans les Paramètres installe la nouvelle version en un clic.

## Installer

> Windows 10 (2004) ou Windows 11. Pas besoin d'être administrateur : WenexaShell s'installe pour ton compte.

**En une ligne** : ouvre **PowerShell** (touche Windows, tape `powershell`, Entrée) et colle :

```powershell
powershell -ExecutionPolicy Bypass -c "& ([scriptblock]::Create((irm https://raw.githubusercontent.com/Dexsirko/WenexaShell/main/scripts/install.ps1)))"
```

**Ou à la main** : télécharge le dépôt (**Code → Download ZIP**), décompresse-le, ouvre PowerShell dans le dossier `scripts` et lance :

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Le script te demande jusqu'où aller. Chaque niveau inclut les précédents :

| Niveau | Ce qui change |
|---|---|
| **1 · Thème** | Mode sombre, transparence Windows, dossier `Images\Wallpapers`, thème du Terminal Windows |
| **2 · Shell** | Barre, cadre, lanceur, tableau de bord, lancement au démarrage (tes fenêtres restent libres) |
| **3 · Tuiles** | Fenêtres en tuiles, 10 bureaux, barre des tâches Windows cachée ← *l'expérience complète* |
| **4 · Optimiser** | Réglages de performance de ton compte : mode jeu, menus plus rapides, pubs coupées… |

Il télécharge la dernière version depuis les [Releases](https://github.com/Dexsirko/WenexaShell/releases) et vérifie son empreinte SHA-256.
Pour choisir directement : `.\install.ps1 -Level 3`.

### Mettre à jour

**Paramètres → À propos → Mettre à jour** (`Win + Alt + S`). WenexaShell vérifie aussi tout seul au démarrage puis toutes les 6 heures, et te prévient par une notification. Rien n'est installé sans ton clic.
La nouvelle version est vérifiée (SHA-256) avant l'installation, tes réglages sont gardés, et l'ancienne version revient d'elle-même si quelque chose échoue.

### Désinstaller

Tout revient comme avant : fenêtres, barre des tâches, thème, notifications de Windows, Spotify, Discord, optimisations.

```powershell
powershell -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\WenexaShell\scripts\uninstall.ps1"
```

## Fonctionnalités

### Fenêtres et bureaux

| | |
|---|---|
| **Tuiles façon Hyprland** | Disposition *dwindle* : une nouvelle fenêtre coupe en deux celle qui est sous la souris, du côté de la souris. Ou disposition *master*. `Win` + clic pour déplacer, `Win` + clic droit pour redimensionner, le focus suit la souris. |
| **Animations Material 3** | Les fenêtres apparaissent en grandissant, les bureaux glissent, les couleurs passent en douceur d'un thème à l'autre. |
| **10 bureaux** | `Win + 1…0`. Chaque fenêtre retrouve son bureau quand le shell redémarre. Un jeu en plein écran reste sur le sien. |
| **Bureaux spéciaux** | Musique (`Win + M`), Discord (`Win + D`), terminal déroulant (`Win + ²`) qui descendent par-dessus l'écran avec un voile sombre. |
| **Alt + Tab** | Fenêtres de tous les bureaux avec aperçu en direct ; relâcher Alt t'emmène sur son bureau. |
| **Agrandir sans tout couvrir** | `Win + Alt + F` agrandit la fenêtre dans le bureau : la barre et le cadre restent visibles. |

### Barre et panneaux

| | |
|---|---|
| **Barre latérale** | Bureaux avec les icônes de leurs applis, bureaux spéciaux ouverts, favoris, applis ouvertes (un point par fenêtre), fenêtre active, zone de notification, visualiseur audio, son, réseau, batterie, horloge. |
| **Lanceur** | Touche Windows : applis (classiques et Store), calculatrice, actions avec `>`, fonds d'écran en carrousel (`>fond`), thèmes (`>scheme`). |
| **Tableau de bord** | `Win + N` ou souris en haut : profil, calendrier, **Média** (pochette qui tourne, visualiseur circulaire, volume de l'appli), **Performances** (graphiques en direct : processeur, carte graphique, mémoire, réseau, disque), **Météo** (heure par heure, 7 jours, vent, UV). |
| **Barre du haut** | Musique en cours avec pochette, date, météo, processeur, mémoire, réseau. |
| **Réglages rapides** | `Win + A` ou souris à droite : volume, micro, sortie audio, Wi-Fi, Bluetooth, mode sombre, capture, rester éveillé. |
| **Notifications** | Elles remplacent celles de Windows : cartes en haut à droite, groupées par appli, glisser pour fermer, historique (`Win + Alt + N`), ne pas déranger. |
| **Alimentation** | `Win + Échap` : verrouiller, veille, déconnexion, redémarrer, éteindre. |

### Le thème partout

| | |
|---|---|
| **Couleurs dynamiques** | Tirées de ton fond d'écran (7 styles Material You), même d'un fond animé Wallpaper Engine, ou un des 23 thèmes. |
| **Fonds d'écran** | Carrousel de grandes vignettes : tes images et tous tes fonds Wallpaper Engine (Workshop compris). |
| **Applis** | Barres de titre, accent de Windows, Terminal, **Spotify** et **Discord** (sans Spicetify ni Vencord), **VS Code**, **IntelliJ** et les autres IDE JetBrains. |
| **Icônes** | Papirus en un clic (environ 190 applis Windows reconnues, jeux Steam compris) ou n'importe quel thème d'icônes Linux. |
| **Terminal Wenexa** | En un clic : JetBrains Mono Nerd Font, fond transparent, invite Starship, fastfetch encadré, suggestions PowerShell. |
| **Fichiers Wenexa** | Gestionnaire de fichiers aux couleurs du shell (`Win + E`) : onglets, miniatures, glisser-déposer, corbeille, annuler, recherche. Peut remplacer l'Explorateur pour ouvrir les dossiers. |

### Confort et sécurité

- **Paramètres complets** (`Win + Alt + S`) : apparence, barre, fenêtres, raccourcis modifiables en un clic, favoris, intégrations, mises à jour. Plus besoin d'ouvrir un fichier de configuration.
- **Filet de sécurité** : si le shell s'arrête mal, les fenêtres cachées sont rendues au prochain lancement, ou avec `WenexaShell.exe --recover`.
- **Pilotable** : `WenexaShell.exe msg <commande>` pour tes scripts, AutoHotkey, Stream Deck…

## Raccourcis

Préréglage **Hyprland** par défaut (le préréglage **Wenexa** se choisit dans les Paramètres).

| Raccourci | Action | | Raccourci | Action |
|---|---|---|---|---|
| `Win` | Lanceur | | `Win + Q` / `Win + Entrée` | Terminal |
| `Win + N` | Tableau de bord | | `Win + E` | Fichiers |
| `Win + A` | Réglages rapides | | `Win + C` | Fermer la fenêtre |
| `Win + Alt + S` | Paramètres | | `Win + V` | Fenêtre flottante |
| `Win + 1…0` | Aller au bureau | | `Win + F` | Plein écran |
| `Win + Maj + 1…0` | Envoyer la fenêtre sur un bureau | | `Win + Alt + F` | Agrandir dans le bureau |
| `Win + ← ↑ → ↓` | Changer de fenêtre | | `Alt + Tab` | Fenêtres de tous les bureaux |
| `Win + Maj + ← ↑ → ↓` | Déplacer la fenêtre | | `Win + M` / `D` / `²` | Musique / Discord / terminal |
| `Win + Échap` | Alimentation | | `Win` + clic gauche / droit | Déplacer / redimensionner |

Liste complète et personnalisation : [docs/RACCOURCIS.md](docs/RACCOURCIS.md).

## Configuration

Le plus simple : **Paramètres** (`Win + Alt + S`, ou clic droit sur le logo de la barre).
Tout est aussi dans `%APPDATA%\WenexaShell\shell.json`, relu dès que tu l'enregistres. Toutes les options : [docs/CONFIGURATION.md](docs/CONFIGURATION.md).

```json
{
  "appearance": { "scheme": "dynamic", "mode": "dark", "rounding": 20 },
  "bar": { "position": "left", "size": 44, "workspaces": 5 },
  "windowManager": { "layout": "dwindle", "gapsIn": 6, "gapsOut": 10 },
  "dashboard": { "weatherLocation": "Bruxelles" }
}
```

<details>
<summary><b>Ligne de commande</b></summary>

```powershell
WenexaShell.exe msg workspace.go 3        # envoie une commande au shell qui tourne
WenexaShell.exe msg dashboard.open media  # ouvre le tableau de bord sur l'onglet Média
WenexaShell.exe msg files.open C:\Jeux    # ouvre un dossier dans Fichiers
WenexaShell.exe msg update.install        # installe la dernière version
WenexaShell.exe --recover                 # rend toutes les fenêtres et la barre des tâches
```

</details>

## FAQ / dépannage

<details>
<summary><b>Mes fenêtres ont disparu / la barre des tâches ne revient pas</b></summary>

Lance `"%LOCALAPPDATA%\Programs\WenexaShell\WenexaShell.exe" --recover` (Win + R, colle, Entrée) : toutes les fenêtres cachées et la barre des tâches reviennent.
</details>

<details>
<summary><b>Windows SmartScreen ou mon antivirus bloque l'installation</b></summary>

Le programme n'est pas signé par un certificat payant. Le paquet est compilé par GitHub Actions à partir de ce code, et l'installeur vérifie son empreinte SHA-256. Tu peux aussi [le compiler toi-même](#compiler-soi-même).
</details>

<details>
<summary><b>Un jeu se comporte mal</b></summary>

Les jeux en plein écran sont reconnus : ils ne sont pas rangés en tuile, restent sur leur bureau et se réduisent quand tu en changes. Si un jeu pose quand même problème, ajoute `"process:NomDuJeu"` à `windowManager.ignore` dans `shell.json`.
</details>

<details>
<summary><b>Discord, Spotify et conditions d'utilisation</b></summary>

Les couleurs de Spotify et Discord sont optionnelles (Paramètres → Intégrations). Modifier le client Discord est contraire à ses conditions d'utilisation, comme Vencord ou BetterDiscord : c'est désactivé par défaut et à tes risques.
</details>

<details>
<summary><b>Limites connues</b></summary>

- `Win + L` et `Ctrl + Alt + Suppr` sont réservés par Windows.
- Les fenêtres lancées en administrateur ne peuvent pas être rangées (Windows l'interdit) : elles restent flottantes.
- Les applis du Store (Paramètres, Photos…) ne sont pas rendues transparentes : Windows les dessine mal sinon.
- L'intérieur de l'Explorateur ne peut pas être recoloré : utilise Fichiers Wenexa, ou l'option ExplorerBlurMica des Paramètres.
</details>

## Compiler soi-même

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download).

```powershell
.\scripts\build.ps1                                            # crée dist\WenexaShell-win-x64.zip
.\scripts\install.ps1 -Zip .\dist\WenexaShell-win-x64.zip -Level 3
```

Organisation du code : [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) · idées et suite : [docs/FEUILLE-DE-ROUTE.md](docs/FEUILLE-DE-ROUTE.md).
Une idée, un bug ? Ouvre une [issue](https://github.com/Dexsirko/WenexaShell/issues).

## Crédits

Inspiré par [Caelestia Shell](https://github.com/caelestia-dots/shell) (Linux / Hyprland) : aucun code n'en est repris.
Polices, icônes et bibliothèques : [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Licence [MIT](LICENSE).

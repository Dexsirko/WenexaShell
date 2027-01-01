<div align="center">

<img src="src/WenexaShell/Assets/wenexa.ico" width="96" alt="WenexaShell" />

# WenexaShell

**Un bureau façon Caelestia / Hyprland pour Windows 11.**
Fenêtres en tuiles, barre latérale, cadre arrondi, lanceur, tableau de bord, couleurs tirées du fond d'écran.
Un seul programme, léger, réécrit de zéro en C# pour Windows.

</div>

---

## Ce que ça fait

| | |
|---|---|
| **Fenêtres en tuiles** | Vraie disposition *dwindle* de Hyprland (arbre : la nouvelle fenêtre coupe en deux celle qui est sous la souris, du côté de la souris) ou *master*. Animations aux courbes Material 3 : les fenêtres apparaissent en grandissant, les bureaux glissent, la fenêtre sous la souris prend le focus. `Win` + clic pour déplacer, `Win` + clic droit pour redimensionner. |
| **10 bureaux + bureaux spéciaux** | `Win + 1…0` pour changer. Bureaux spéciaux qui descendent par-dessus l'écran avec un voile sombre, comme sur Hyprland : musique (`Win + M`), Discord (`Win + D`), terminal déroulant (`Win + ²`). |
| **Paramètres** | Une vraie fenêtre de réglages (`Win + Alt + S`) : préréglages d'apparence, barre, fenêtres, raccourcis modifiables en un clic, favoris, intégrations. Plus besoin d'ouvrir `shell.json`. |
| **Barre du haut** | Musique en cours avec pochette et boutons (molette = volume de l'appli qui joue), date, météo, processeur, mémoire, réseau. |
| **Réglages rapides** | Panneau à droite (`Win + A` ou souris contre le bord droit) : volume, micro, sortie audio, Wi-Fi, Bluetooth, rester éveillé, mode sombre, capture, musique. |
| **Raccourcis Hyprland** | Préréglage *Hyprland* par défaut (`Win + Q` terminal, `Win + C` fermer, `Win + V` flottante…) ou *Wenexa*. |
| **Barre** | Logo, bureaux avec les icônes de leurs applis (comme Caelestia) et bureaux spéciaux ouverts, **favoris**, **applis ouvertes** (un point par fenêtre, clic pour y aller même sur un autre bureau), fenêtre active, **zone de notification** (Discord, Steam…), visualiseur audio, son, réseau, batterie, horloge. |
| **Alt + Tab** | Fenêtres de tous les bureaux avec aperçu en direct, de la plus récente à la plus ancienne ; relâcher Alt va sur son bureau. |
| **Fichiers Wenexa** | Gestionnaire de fichiers aux couleurs du shell (`Win + E`) : onglets, miniatures, glisser-déposer, corbeille, annuler, recherche ; peut ouvrir tous les dossiers à la place de l'Explorateur. |
| **Favoris** | Épingle tes applis (`Ctrl + P` dans le lanceur) : elles s'affichent dans la barre et en tête du lanceur. Clic = retrouver la fenêtre ouverte ou lancer l'appli. |
| **Son** | Clic sur l'icône du son : volume et choix de la sortie (haut-parleurs, casque…). Visualiseur façon *cava* dans la barre et le tableau de bord. |
| **Thème partout** | Les couleurs du shell s'appliquent aux barres de titre, à l'accent de Windows (menu Démarrer, Paramètres), au Terminal, à Spotify et Discord (sans Spicetify ni Vencord), à VS Code, à IntelliJ (et autres IDE JetBrains) et à l'Explorateur (mode sombre, fond Mica). |
| **Notifications** | Remplacent celles de Windows, façon Caelestia : cartes en haut à droite, groupées par appli, glisser pour fermer, centre de notifications avec historique (`Win + Alt + N`), ne pas déranger. |
| **Packs d'icônes** | Papirus en un clic (environ 190 applis Windows reconnues, jeux Steam compris), ou n'importe quel thème d'icônes Linux / dossier d'images. |
| **Jeux** | Un jeu en plein écran reste sur son bureau : il se réduit quand tu en changes et revient quand tu y retournes. |
| **Fonds d'écran** | `>fond` dans le lanceur : carrousel de grandes vignettes façon Caelestia, avec tes images et tous tes fonds Wallpaper Engine (Workshop compris). Les couleurs suivent ton fond, même animé. |
| **Terminal Wenexa** | En un clic, comme le terminal de Caelestia : JetBrains Mono Nerd Font, fond transparent, marges, invite Starship sur deux lignes, fastfetch encadré, suggestions PowerShell. |
| **Cadre arrondi** | Le contour de l'écran signature de Caelestia ; les panneaux en sortent avec des raccords arrondis. |
| **Lanceur** | Touche Windows : favoris, applications (classiques et Store), calculatrice, actions avec `>`, fonds d'écran avec `>wallpaper`, thèmes avec `>scheme`. |
| **Tableau de bord** | `Win + N` ou souris contre le bord haut, avec des onglets comme Caelestia : *Tableau de bord* (profil, heure, calendrier, météo, musique), *Média* (pochette ronde qui tourne, visualiseur circulaire, barre de position cliquable, volume de l'appli), *Performances* (jauges et graphiques en direct : processeur, carte graphique, mémoire, réseau, disque), *Météo* (heure par heure, 7 jours, vent, UV, lever et coucher du soleil). |
| **Couleurs dynamiques** | Les couleurs suivent ton fond d'écran (7 styles façon Material You) ou un des 23 thèmes. Changement de fond en fondu enchaîné, couleurs qui glissent vers le nouveau thème. |
| **Volume** | Indicateur sur le bord droit quand le son change. |
| **Alimentation** | `Win + Échap` : verrouiller, veille, déconnexion, redémarrer, éteindre, **rester éveillé** (tasse dans la barre). |
| **Sécurité** | Si le shell s'arrête mal, toutes les fenêtres cachées sont rendues au prochain lancement (ou avec `WenexaShell.exe --recover`). |

## Installation (progressive)

Tu choisis jusqu'où aller ; chaque niveau inclut les précédents, et tout est réversible.

| Niveau | Ce qui change |
|---|---|
| **1 · Thème** | Mode sombre, transparence Windows, dossier `Images\Wallpapers`, thème du Terminal Windows |
| **2 · Shell** | Barre, cadre, lanceur, tableau de bord, lancement au démarrage (tes fenêtres restent libres) |
| **3 · Tuiles** | Gestion des fenêtres en tuiles, 10 bureaux, barre des tâches Windows cachée |
| **4 · Optimiser** | Réglages de performance de ton compte : mode jeu, menus plus rapides, pubs coupées… |

1. Télécharge le dépôt : bouton vert **Code → Download ZIP**, puis décompresse-le.
2. Ouvre **PowerShell** (pas en administrateur) dans le dossier `scripts` et lance :

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

Le script te demande le niveau. Tu peux aussi le donner directement : `.\install.ps1 -Level 3`.
Il télécharge la dernière version depuis les *Releases* et vérifie son empreinte SHA-256.

**Désinstaller** (remet tout comme avant, fenêtres, barre des tâches, thème, optimisations) :

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

## Raccourcis principaux

| Raccourci | Action |
|---|---|
| `Win` | Lanceur |
| `Win + N` | Tableau de bord |
| `Win + Échap` | Menu d'alimentation |
| `Win + Alt + S` | Paramètres |
| `Win + A` | Réglages rapides |
| `Win + 1…0` | Aller au bureau 1…10 |
| `Win + Maj + 1…0` / `Win + Alt + 1…0` | Envoyer la fenêtre sur un bureau (en la suivant / sans la suivre) |
| `Win + ← ↑ → ↓` | Changer de fenêtre |
| `Win + Maj + ← ↑ → ↓` | Déplacer la fenêtre |
| `Win + Q` / `Win + Entrée` | Terminal |
| `Win + C` | Fermer la fenêtre |
| `Win + V` | Fenêtre flottante |
| `Win + F` | Plein écran |
| `Win + M` / `Win + D` / `Win + ²` | Musique / Discord / terminal déroulant (bureaux spéciaux) |
| `Win` + clic gauche / droit | Déplacer / redimensionner une fenêtre |

C'est le préréglage **Hyprland** ; le préréglage **Wenexa** (celui de la v0.1) se choisit dans les paramètres.
Liste complète et personnalisation : [docs/RACCOURCIS.md](docs/RACCOURCIS.md).

## Configuration

Le plus simple : **Paramètres** (`Win + Alt + S`, clic droit sur le logo de la barre, ou l'icône de notification).
Tout est aussi dans `%APPDATA%\WenexaShell\shell.json`, relu dès que tu l'enregistres. Toutes les options : [docs/CONFIGURATION.md](docs/CONFIGURATION.md).

```json
{
  "appearance": { "scheme": "dynamic", "mode": "dark", "rounding": 20 },
  "bar": { "position": "left", "size": 44, "workspaces": 5 },
  "windowManager": { "layout": "dwindle", "gapsIn": 6, "gapsOut": 10 },
  "dashboard": { "weatherLocation": "Bruxelles" }
}
```

## Ligne de commande

```powershell
WenexaShell.exe msg workspace.go 3      # envoie une commande au shell qui tourne
WenexaShell.exe msg launcher.toggle
WenexaShell.exe --recover               # rend toutes les fenêtres et la barre des tâches
```

Pratique pour tes propres scripts, AutoHotkey, Stream Deck, etc.

## Compiler soi-même

Il faut le [SDK .NET 10](https://dotnet.microsoft.com/download).

```powershell
.\scripts\build.ps1                     # crée dist\WenexaShell-win-x64.zip
.\scripts\install.ps1 -Zip .\dist\WenexaShell-win-x64.zip -Level 3
```

Organisation du code : [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Limites connues

- `Win + L` et `Ctrl + Alt + Suppr` sont réservés par Windows et ne peuvent pas être changés.
- Les fenêtres lancées en administrateur ne peuvent pas être rangées (Windows l'interdit) : elles restent flottantes.
- Les notifications de Windows ne sont pas encore reprises dans le shell (voir la [feuille de route](docs/FEUILLE-DE-ROUTE.md)).
- Discord n'accepte un thème qu'avec un mod (Vencord ou BetterDiscord) ; Spotify a besoin de Spicetify.
- Les applis du Store (Paramètres, Photos…) ne sont jamais rendues transparentes : Windows les dessine mal sinon.
- Windows affiche aussi son propre indicateur de volume.

## Crédits

Inspiré par [Caelestia Shell](https://github.com/caelestia-dots/shell) (Linux/Hyprland). Aucun code n'en est repris.
Polices et bibliothèques : [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Licence MIT.

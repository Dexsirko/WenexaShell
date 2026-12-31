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
| **Fenêtres en tuiles** | Disposition *dwindle* (comme Hyprland) ou *master*, espaces réglables, animations, glisser une fenêtre sur une autre pour les échanger. |
| **10 bureaux** | `Win + 1…0` pour changer, `Win + Alt + 1…0` pour y envoyer la fenêtre. |
| **Barre** | Logo, bureaux, fenêtre active, son, réseau, batterie, horloge, alimentation. À gauche par défaut (ou en haut, à droite, en bas). |
| **Cadre arrondi** | Le contour de l'écran signature de Caelestia ; les panneaux en sortent avec des raccords arrondis. |
| **Lanceur** | Touche Windows : applications (classiques et Store), calculatrice, actions avec `>`, fonds d'écran avec `>wallpaper`, thèmes avec `>scheme`. |
| **Tableau de bord** | `Win + N` : heure, calendrier, météo, musique en cours (Spotify, navigateur…), processeur, mémoire, disque, réseau. |
| **Couleurs dynamiques** | Les couleurs du shell et la bordure de la fenêtre active suivent ton fond d'écran (ou un thème fixe : mocha, nord, gruvbox, rosepine, tokyonight). |
| **Volume** | Indicateur sur le bord droit quand le son change. |
| **Alimentation** | `Win + Échap` : verrouiller, veille, déconnexion, redémarrer, éteindre. |
| **Sécurité** | Si le shell s'arrête mal, toutes les fenêtres cachées sont rendues au prochain lancement (ou avec `WenexaShell.exe --recover`). |

## Installation (progressive)

Tu choisis jusqu'où aller ; chaque niveau inclut les précédents, et tout est réversible.

| Niveau | Ce qui change |
|---|---|
| **1 · Thème** | Mode sombre, transparence Windows, dossier `Images\Wallpapers`, thème du Terminal Windows |
| **2 · Shell** | Barre, cadre, lanceur, tableau de bord, lancement au démarrage (tes fenêtres restent libres) |
| **3 · Tuiles** | Gestion des fenêtres en tuiles, 10 bureaux, barre des tâches masquée |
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
| `Win + 1…0` | Aller au bureau 1…10 |
| `Win + Alt + 1…0` / `Win + Maj + 1…0` | Envoyer la fenêtre sur un bureau (en la suivant / sans la suivre) |
| `Win + ← ↑ → ↓` | Changer de fenêtre |
| `Win + Maj + ← ↑ → ↓` | Déplacer la fenêtre |
| `Win + Q` | Fermer la fenêtre |
| `Win + F` | Plein écran |
| `Win + Alt + Espace` | Fenêtre flottante |
| `Win + T` / `W` / `E` / `C` | Terminal / navigateur / explorateur / éditeur |

Liste complète et personnalisation : [docs/RACCOURCIS.md](docs/RACCOURCIS.md).

## Configuration

Tout se règle dans `%APPDATA%\WenexaShell\shell.json` (lanceur → `>config`).
Le fichier est relu dès que tu l'enregistres. Toutes les options : [docs/CONFIGURATION.md](docs/CONFIGURATION.md).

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
- Windows affiche aussi son propre indicateur de volume.

## Crédits

Inspiré par [Caelestia Shell](https://github.com/caelestia-dots/shell) (Linux/Hyprland). Aucun code n'en est repris.
Polices et bibliothèques : [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Licence MIT.

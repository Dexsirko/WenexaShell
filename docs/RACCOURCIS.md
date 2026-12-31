# Raccourcis

`Win` = touche Windows. Sur un clavier AZERTY, les chiffres sont ceux de la rangée du haut (sans Maj).

## Shell

| Raccourci | Commande | Action |
|---|---|---|
| `Win` (appui seul) | `launcher.toggle` | Lanceur |
| `Win + N` | `dashboard.toggle` | Tableau de bord |
| `Win + Échap` | `session.toggle` | Menu d'alimentation |
| `Ctrl + Win + Alt + R` | `shell.reload` | Recharger le shell |
| `Ctrl + Win + Maj + R` | `shell.quit` | Quitter le shell (Windows redevient normal) |

## Fenêtres

| Raccourci | Commande | Action |
|---|---|---|
| `Win + Q` | `window.close` | Fermer |
| `Win + F` | `window.fullscreen` | Plein écran (activer / désactiver) |
| `Win + Alt + Espace` | `window.float` | Flottante (activer / désactiver) |
| `Win + ← → ↑ ↓` | `window.focus left/right/up/down` | Aller à la fenêtre voisine |
| `Win + Maj + ← → ↑ ↓` | `window.move left/right/up/down` | Échanger avec la voisine |
| `Win + Alt + ← →` | `layout.ratio -0.05 / +0.05` | Agrandir / réduire la première fenêtre |
| `Win + Maj + Espace` | `layout.toggle` | Basculer dwindle / master |
| Glisser une fenêtre sur une autre | | Les échanger |

## Bureaux

| Raccourci | Commande | Action |
|---|---|---|
| `Win + 1…9, 0` | `workspace.go N` | Aller au bureau N (0 = 10) |
| `Win + Alt + 1…0` | `window.toWorkspace N` | Envoyer la fenêtre et la suivre |
| `Win + Maj + 1…0` | `window.toWorkspaceSilent N` | Envoyer la fenêtre sans la suivre |
| `Win + Ctrl + ← →` | `workspace.prev / next` | Bureau précédent / suivant |
| Molette sur les bureaux de la barre | | Bureau précédent / suivant |

## Applications et médias

| Raccourci | Commande | Action |
|---|---|---|
| `Win + T` | `app terminal` | Terminal |
| `Win + W` | `app browser` | Navigateur par défaut |
| `Win + E` | `app explorer` | Explorateur |
| `Win + C` | `app editor` | VS Code (ou Bloc-notes) |
| `Ctrl + Win + Espace` | `media playpause` | Lecture / pause |
| `Ctrl + Win + =` / `-` | `media next / prev` | Morceau suivant / précédent |
| `Win + Maj + M` | `volume mute` | Couper le son |

Les raccourcis Windows utiles restent intacts : `Win + V` (presse-papiers), `Win + .` (emojis), `Win + Maj + S` (capture), `Win + L` (verrouiller), `Win + Tab`.

## Personnaliser

Dans `shell.json`, la section `keybinds` ajoute ou remplace des raccourcis. Une valeur vide en désactive un.

```json
{
  "keybinds": {
    "Win+Return": "app terminal",
    "Win+B": "exec spotify.exe",
    "Win+E": "",
    "Ctrl+Alt+W": "wallpaper.random"
  }
}
```

Touches reconnues : lettres, chiffres, `Left`, `Right`, `Up`, `Down`, `Space`, `Return`/`Enter`, `Escape`/`Esc`,
`Tab`, `Back`, `Delete`, `F1`…`F24`, `OemPlus`, `OemMinus`, `OemPeriod`, `OemComma`, et les noms de touches WPF.
Modificateurs : `Win`, `Ctrl`, `Shift`, `Alt`.

## Toutes les commandes

Utilisables dans `keybinds` ou en ligne de commande avec `WenexaShell.exe msg <commande>` :

`launcher.toggle`, `launcher.open [texte]`, `dashboard.toggle`, `session.toggle`,
`window.close`, `window.float`, `window.fullscreen`, `window.focus <dir>`, `window.move <dir>`,
`window.toWorkspace N`, `window.toWorkspaceSilent N`, `workspace.go N`, `workspace.next`, `workspace.prev`,
`layout.toggle`, `layout.ratio <delta>`, `app terminal|browser|explorer|editor`, `exec <commande>`,
`media playpause|next|prev`, `volume up|down|mute`, `power lock|sleep|logout|reboot|shutdown`,
`wallpaper.set <chemin>`, `wallpaper.random`, `scheme.set <nom>`, `scheme.mode dark|light`,
`config.open`, `shell.reload`, `shell.recover`, `shell.quit`.

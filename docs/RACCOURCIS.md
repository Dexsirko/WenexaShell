# Raccourcis

`Win` = touche Windows. Sur un clavier AZERTY, les chiffres sont ceux de la rangée du haut (sans Maj), et `²` est la touche à gauche du 1.

Deux préréglages au choix (Paramètres → Raccourcis, ou `"keybindPreset"` dans `shell.json`) :

- **Hyprland** (par défaut) : les raccourcis de la configuration Hyprland de Caelestia.
- **Wenexa** : ceux de la v0.1, plus proches des habitudes Windows (`Win + Q` ferme, `Win + T` ouvre le terminal).

Chaque raccourci se change en un clic dans **Paramètres → Raccourcis** (`Win + Alt + S`).

## Communs aux deux préréglages

### Shell

| Raccourci | Commande | Action |
|---|---|---|
| `Win` (appui seul) | `launcher.toggle` | Lanceur |
| `Win + N` | `dashboard.toggle` | Tableau de bord |
| `Win + A` | `controlcenter.toggle` | Réglages rapides (son, micro, Wi-Fi, mode sombre…) ; aussi en poussant la souris contre le bord droit |
| `Win + Alt + N` | `notifications.toggle` | Centre de notifications (historique, ne pas déranger, tout effacer) |
| `Win + Échap` | `session.toggle` | Menu d'alimentation |
| `Win + Alt + S` | `settings.open` | Paramètres de WenexaShell |
| `Ctrl + Win + Alt + R` | `shell.reload` | Recharger le shell |
| `Ctrl + Win + Maj + R` | `shell.quit` | Quitter le shell (Windows redevient normal) |

### Fenêtres

| Raccourci | Commande | Action |
|---|---|---|
| `Win + F` | `window.fullscreen` | Plein écran |
| `Win + Alt + F` | `window.maximize` | Agrandir dans le bureau (la barre et le cadre restent) |
| `Alt + Tab` / `Alt + Maj + Tab` | `switcher.next` / `switcher.prev` | Fenêtres de tous les bureaux avec aperçu ; relâcher Alt va sur son bureau (`windowManager.altTab`) |
| `Win + ← → ↑ ↓` | `window.focus <dir>` | Aller à la fenêtre voisine |
| `Win + Maj + ← → ↑ ↓` | `window.move <dir>` | Échanger avec la voisine |
| `Win + J` | `layout.toggle` | Basculer dwindle / master |
| `Win` + clic gauche (glisser) | | Déplacer la fenêtre (elle devient flottante, ou s'échange avec une tuile) |
| `Win` + clic droit (glisser) | | Redimensionner la fenêtre |
| Glisser une fenêtre sur une autre | | Les échanger |

### Bureaux

| Raccourci | Commande | Action |
|---|---|---|
| `Win + 1…9, 0` | `workspace.go N` | Aller au bureau N (0 = 10) |
| `Win + Ctrl + ← →` | `workspace.prev / next` | Bureau précédent / suivant |
| `Win` + molette | | Bureau précédent / suivant |
| Molette sur les bureaux de la barre | | Bureau précédent / suivant |

### Bureaux spéciaux

Comme les *special workspaces* de Hyprland : ils s'affichent **par-dessus** le bureau courant, un peu plus petits, et se rangent d'un raccourci.
Si le bureau est vide, l'appli correspondante est lancée.

| Raccourci | Commande | Bureau |
|---|---|---|
| `Win + M` | `special.toggle music` | Musique (Spotify) |
| `Win + D` | `special.toggle chat` | Discussion (Discord, Vesktop) |
| `Win + ²` / `Win + ù` | `special.toggle term` | Terminal déroulant |
| `Win + S` | `special.toggle magic` | Bureau libre |
| `Win + Ctrl + S` | `window.toSpecial magic` | Y envoyer la fenêtre active |

### Médias

| Raccourci | Commande | Action |
|---|---|---|
| `Ctrl + Win + Espace` | `media playpause` | Lecture / pause |
| `Ctrl + Win + =` / `-` | `media next / prev` | Morceau suivant / précédent |
| `Win + Maj + M` | `volume mute` | Couper le son |

## Préréglage Hyprland

| Raccourci | Commande | Action |
|---|---|---|
| `Win + Q` / `Win + Entrée` | `app terminal` | Terminal |
| `Win + C` | `window.close` | Fermer la fenêtre |
| `Win + V` | `window.float` | Fenêtre flottante |
| `Win + P` | `window.center` | Centrer la fenêtre |
| `Win + R` | `launcher.toggle` | Lanceur |
| `Win + E` | `app explorer` | Explorateur |
| `Win + B` | `app browser` | Navigateur |
| `Win + Ctrl + ↑ ↓` | `layout.ratio ±0.05` | Agrandir / réduire la première fenêtre |
| `Win + Maj + 1…0` | `window.toWorkspace N` | Envoyer la fenêtre et la suivre |
| `Win + Alt + 1…0` | `window.toWorkspaceSilent N` | Envoyer sans suivre |

## Préréglage Wenexa

| Raccourci | Commande | Action |
|---|---|---|
| `Win + Q` | `window.close` | Fermer la fenêtre |
| `Win + T` / `W` / `E` / `C` | `app terminal / browser / explorer / editor` | Applications |
| `Win + Alt + Espace` | `window.float` | Fenêtre flottante |
| `Win + Alt + ← →` | `layout.ratio ±0.05` | Agrandir / réduire la première fenêtre |
| `Win + Maj + Espace` | `layout.toggle` | Basculer dwindle / master |
| `Win + Alt + 1…0` | `window.toWorkspace N` | Envoyer la fenêtre et la suivre |
| `Win + Maj + 1…0` | `window.toWorkspaceSilent N` | Envoyer sans suivre |

Raccourcis Windows qui restent intacts : `Win + Maj + S` (capture), `Win + .` (emojis), `Win + L` (verrouiller), `Win + Tab`.
En préréglage Hyprland, `Win + V` (historique du presse-papiers) et `Win + D` (bureau) sont repris par le shell ; change-les dans les paramètres si tu en as besoin.

## Personnaliser à la main

Dans `shell.json`, la section `keybinds` ajoute ou remplace des raccourcis du préréglage. Une valeur vide en désactive un.

```json
{
  "keybindPreset": "hyprland",
  "keybinds": {
    "Win+Shift+B": "exec spotify.exe",
    "Win+V": "",
    "Ctrl+Alt+W": "wallpaper.random"
  }
}
```

Touches reconnues : lettres, chiffres, `Left`, `Right`, `Up`, `Down`, `Space`, `Return`/`Enter`, `Escape`/`Esc`,
`Tab`, `Back`, `Delete`, `F1`…`F24`, `OemPlus`, `OemMinus`, `OemPeriod`, `OemComma`, `Oem3`, `Oem7`, et les noms de touches WPF.
Modificateurs : `Win`, `Ctrl`, `Shift`, `Alt`.

## Toutes les commandes

Utilisables dans `keybinds` ou en ligne de commande avec `WenexaShell.exe msg <commande>` :

`launcher.toggle`, `launcher.open [texte]`, `dashboard.toggle`, `controlcenter.toggle`, `notifications.toggle`, `notifications.clear`, `notifications.dnd`, `taskbar.peek`, `session.toggle`, `settings.open [page]`,
`window.close`, `window.float`, `window.fullscreen`, `window.center`, `window.focus <dir>`, `window.move <dir>`,
`window.toWorkspace N`, `window.toWorkspaceSilent N`, `window.toSpecial <nom>`, `special.toggle <nom>`,
`workspace.go N`, `workspace.next`, `workspace.prev`, `layout.toggle`, `layout.ratio <delta>`,
`app terminal|browser|explorer|editor`, `exec <commande>`, `favorite.open <appli>`, `favorite.toggle <appli>`,
`media playpause|next|prev`, `volume up|down|mute`, `audio.popup`, `awake.toggle`,
`power lock|sleep|logout|reboot|shutdown`, `wallpaper.set <chemin>`, `wallpaper.random`, `wallpaper.engine <project.json>`,
`scheme.set <nom>`, `scheme.mode dark|light`, `terminal.setup [uninstall]`,
`config.open`, `shell.reload`, `shell.recover`, `shell.quit`.

Pages de `settings.open` : `appearance`, `bar`, `windows`, `keys`, `favorites`, `integrations`, `system`, `about`.

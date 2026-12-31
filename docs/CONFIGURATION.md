# Configuration

Fichier : `%APPDATA%\WenexaShell\shell.json` (créé au premier lancement avec toutes les valeurs par défaut).
Il est relu automatiquement à chaque enregistrement. Les commentaires `//` sont acceptés.
Une clé absente garde sa valeur par défaut.

## appearance

| Clé | Défaut | Description |
|---|---|---|
| `scheme` | `"dynamic"` | `dynamic` (couleurs du fond d'écran), `mocha`, `nord`, `gruvbox`, `rosepine`, `tokyonight` |
| `mode` | `"dark"` | `dark` ou `light` |
| `rounding` | `20` | Arrondi des panneaux |
| `transparency` | `1.0` | Opacité de la barre et des panneaux (0.5 à 1) |
| `animationScale` | `1.0` | Vitesse des animations (0 = aucune, 2 = deux fois plus lentes) |

## bar

| Clé | Défaut | Description |
|---|---|---|
| `enabled` | `true` | Afficher la barre |
| `position` | `"left"` | `left`, `right`, `top`, `bottom` |
| `size` | `44` | Épaisseur |
| `workspaces` | `5` | Nombre de bureaux affichés (1 à 10) |
| `showActiveWindow` | `true` | Titre de la fenêtre active |
| `clock24h` | `true` | Horloge sur 24 h |

## border

| Clé | Défaut | Description |
|---|---|---|
| `enabled` | `true` | Cadre arrondi autour de l'écran |
| `thickness` | `8` | Épaisseur |
| `rounding` | `22` | Arrondi des coins intérieurs |

## windowManager

| Clé | Défaut | Description |
|---|---|---|
| `enabled` | `true` | Fenêtres en tuiles (changer cette valeur relance le shell) |
| `layout` | `"dwindle"` | `dwindle` ou `master` |
| `gapsIn` / `gapsOut` | `6` / `10` | Espace entre les fenêtres / autour |
| `splitRatio` | `0.5` | Taille de la première fenêtre |
| `animations` / `animationMs` | `true` / `160` | Animation des déplacements |
| `focusedBorder` | `true` | Bordure colorée sur la fenêtre active (Windows 11) |
| `roundedCorners` | `true` | Coins arrondis forcés |
| `opacity.enabled` | `true` | Transparence des fenêtres |
| `opacity.focused` / `opacity.unfocused` | `0.97` / `0.88` | Opacité de la fenêtre active / des autres |
| `opacity.exclude` | lecteurs vidéo, OBS… | Fenêtres jamais transparentes |
| `ignore` | `[]` | Fenêtres jamais gérées |
| `float` | Calculatrice, Gestionnaire des tâches, boîtes de dialogue | Fenêtres laissées flottantes |

Les règles s'écrivent `"process:nom"`, `"class:Classe"` ou `"title:texte"` :

```json
"float": ["process:Spotify", "title:Picture-in-Picture"],
"ignore": ["process:steamwebhelper"]
```

## Autres sections

| Clé | Défaut | Description |
|---|---|---|
| `taskbar` | `"autohide"` | `keep` (garder), `autohide` (cachée, revient en bas de l'écran), `hide` (toujours cachée) |
| `launcher.winKeyOpens` | `true` | La touche Windows seule ouvre le lanceur |
| `launcher.maxShown` | `7` | Nombre de résultats |
| `launcher.wallpapersDir` | `""` | Dossier des fonds d'écran (vide = `Images\Wallpapers`) |
| `launcher.hidden` | `[]` | Noms d'applis à cacher |
| `dashboard.weatherLocation` | `""` | Ville pour la météo (via open-meteo.com) |
| `osd` | `true` | Indicateur de volume |
| `apps.terminal` / `browser` / `explorer` / `editor` | `wt.exe`, défaut, `explorer.exe`, VS Code | Applis des raccourcis |
| `keybinds` | `{}` | Voir [RACCOURCIS.md](RACCOURCIS.md) |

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
| `workspaceStyle` | `"dots"` | `dots` (points) ou `numbers` (numéros) |
| `showActiveWindow` | `true` | Titre de la fenêtre active |
| `showFavorites` | `true` | Favoris dans la barre |
| `showVisualizer` | `true` | Visualiseur audio pendant la lecture |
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
| `mouseBinds` | `true` | `Win` + clic gauche : déplacer, `Win` + clic droit : redimensionner, `Win` + molette : bureaux |
| `specials` | music, chat, term, magic | Bureaux spéciaux : `rules` (fenêtres qui y vont d'office) et `exec` (lancé si le bureau est vide) |
| `ignore` | `[]` | Fenêtres jamais gérées |
| `float` | Calculatrice, Gestionnaire des tâches, boîtes de dialogue | Fenêtres laissées flottantes |

Les règles s'écrivent `"process:nom"`, `"class:Classe"` ou `"title:texte"` :

```json
"float": ["process:Spotify", "title:Picture-in-Picture"],
"ignore": ["process:steamwebhelper"]
```

Exemple de bureau spécial personnalisé :

```json
"specials": {
  "notes": { "rules": ["process:Obsidian"], "exec": "obsidian://" }
}
```

puis un raccourci : `"keybinds": { "Win+O": "special.toggle notes" }`.

## integrations

| Clé | Défaut | Description |
|---|---|---|
| `windowsAccent` | `true` | Couleur d'accent de Windows aux couleurs du thème (tes réglages sont sauvegardés et remis quand tu désactives) |
| `titleBars` | `true` | Barres de titre colorées (Windows 11) |
| `terminal` | `true` | Palette « Wenexa » du Terminal Windows |
| `spotify` | `false` | Thème Spicetify « Wenexa » |
| `discord` | `false` | Thème `wenexa.theme.css` pour Vencord, Equicord, BetterDiscord, Vesktop |
| `wallpaperEngine` | `true` | Couleurs tirées du fond Wallpaper Engine quand il tourne |
| `explorer` | `true` | Explorateur de fichiers en mode sombre / clair du thème, avec fond Mica |
| `vsCode` | `true` | Thème « Wenexa » pour VS Code (installé et choisi automatiquement, mis à jour avec tes couleurs) |
| `jetBrains` | `true` | Jeu de couleurs « Wenexa » pour IntelliJ, PyCharm, Rider… (choisi par défaut) |

## topBar

La barre d'informations en haut de l'écran (quand la barre principale est sur le côté).

| Clé | Défaut | Description |
|---|---|---|
| `enabled` | `true` | Afficher la barre du haut |
| `size` | `34` | Hauteur (24 à 64) |
| `showMedia` | `true` | Musique en cours, avec les boutons de lecture |
| `showWeather` | `true` | Météo à côté de l'heure |
| `showStats` | `true` | Processeur, mémoire, réseau |

## Autres sections

| Clé | Défaut | Description |
|---|---|---|
| `edgeHover` | `true` | Souris contre le bord droit : réglages rapides. Contre le haut, au centre : tableau de bord |
| `taskbar` | `"hide"` | `hide` (toujours cachée ; tuile « Barre Windows » des réglages rapides pour la montrer), `autohide` (revient en bas de l'écran), `keep` (garder) |
| `launcher.winKeyOpens` | `true` | La touche Windows seule ouvre le lanceur |
| `launcher.maxShown` | `7` | Nombre de résultats |
| `launcher.wallpapersDir` | `""` | Dossier des fonds d'écran (vide = `Images\Wallpapers`) |
| `launcher.hidden` | `[]` | Noms d'applis à cacher |
| `launcher.favorites` | `[]` | Applis épinglées (identifiants), dans l'ordre |
| `dashboard.weatherLocation` | `"auto"` | Ville pour la météo (open-meteo.com) ; `auto` = position approximative par l'adresse IP (ipwho.is) ; vide = pas de météo |
| `dashboard.showVisualizer` | `true` | Visualiseur sous la musique |
| `keybindPreset` | `"hyprland"` | `hyprland` ou `wenexa` |
| `osd` | `true` | Indicateur de volume |
| `apps.terminal` / `browser` / `explorer` / `editor` | `wt.exe`, défaut, `explorer.exe`, VS Code | Applis des raccourcis |
| `keybinds` | `{}` | Remplacements du préréglage, voir [RACCOURCIS.md](RACCOURCIS.md) |

Photo du tableau de bord : celle de ton compte Windows, ou `profile.png` placé à côté de `shell.json`.

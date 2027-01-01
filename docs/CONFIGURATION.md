# Configuration

Fichier : `%APPDATA%\WenexaShell\shell.json` (créé au premier lancement avec toutes les valeurs par défaut).
Il est relu automatiquement à chaque enregistrement. Les commentaires `//` sont acceptés.
Une clé absente garde sa valeur par défaut.

## appearance

| Clé | Défaut | Description |
|---|---|---|
| `scheme` | `"dynamic"` | `dynamic` (couleurs du fond d'écran) ou un des 23 thèmes : `caelestia`, `mocha`, `macchiato`, `frappe`, `latte`, `nord`, `gruvbox`, `gruvbox-light`, `rosepine`, `rosepine-moon`, `rosepine-dawn`, `tokyonight`, `tokyonight-storm`, `dracula`, `everforest`, `kanagawa`, `onedark`, `solarized`, `solarized-light`, `ayu`, `oxocarbon`, `material`, `monochrome` |
| `variant` | `"tonalspot"` | Style des couleurs dynamiques (comme Material You) : `tonalspot`, `vibrant`, `expressive`, `fidelity`, `rainbow`, `neutral`, `monochrome` |
| `iconPack` | `""` | Pack d'icônes des applis (dossier dans `%APPDATA%\WenexaShell\icons`) ; vide = icônes de Windows |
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
| `showOpenApps` | `true` | Applis ouvertes non épinglées après les favoris |
| `showTray` | `true` | Zone de notification (icônes des applis en arrière-plan) en bas de la barre |
| `workspaceIcons` | `true` | Icônes des applis dans les pastilles des bureaux |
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
| `layout` | `"dwindle"` | `dwindle` (comme Hyprland : la nouvelle fenêtre coupe en deux celle qui est sous la souris, du côté de la souris) ou `master` |
| `gapsIn` / `gapsOut` | `5` / `10` | Espace entre les fenêtres / autour (valeurs de Caelestia) |
| `splitRatio` | `0.5` | Taille de la première fenêtre |
| `animations` / `animationMs` | `true` / `320` | Animations des fenêtres (courbes Material 3 comme Hyprland/Caelestia) : apparition, glissement entre bureaux, bureaux spéciaux qui descendent en fondu |
| `focusFollowsMouse` | `true` | La fenêtre sous la souris devient active (comme `follow_mouse` de Hyprland) |
| `dimSpecial` | `true` | Voile sombre derrière les bureaux spéciaux ; un clic dessus les range |
| `focusedBorder` | `true` | Bordure colorée sur la fenêtre active (Windows 11) |
| `roundedCorners` | `true` | Coins arrondis forcés |
| `opacity.enabled` | `true` | Transparence des fenêtres |
| `opacity.focused` / `opacity.unfocused` | `0.95` / `0.85` | Opacité de la fenêtre active / des autres |
| `opacity.exclude` | lecteurs vidéo, OBS… | Fenêtres jamais transparentes |
| `mouseBinds` | `true` | `Win` + clic gauche : déplacer, `Win` + clic droit : redimensionner, `Win` + molette : bureaux |
| `specials` | music, chat, term, magic | Bureaux spéciaux : `rules` (fenêtres qui y vont d'office) et `exec` (lancé si le bureau est vide ; `app:Nom` lance l'appli du menu Démarrer de ce nom, ex. `app:Discord`) |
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
| `terminal` | `true` | Palette « Wenexa » du Terminal Windows et config fastfetch aux couleurs du thème |
| `terminalLogo` | `"wenexa"` | Logo de fastfetch dans le terminal : `wenexa`, `windows`, `none` ou le chemin d'une image (dessinée en blocs de couleur) |
| `spotify` | `false` | Couleurs du thème dans Spotify, **sans outil externe** (WenexaShell ajoute sa feuille de style ; remise d'origine quand tu désactives, réappliquée après les mises à jour de Spotify). Pas possible avec la version du Microsoft Store |
| `discord` | `false` | Couleurs du thème dans Discord, **sans Vencord** (redémarrer Discord une fois, ensuite en direct). Modifier le client Discord est contraire à ses conditions d'utilisation, comme Vencord : à activer en connaissance de cause. Le thème pour Vencord / BetterDiscord est aussi écrit s'ils sont installés |
| `wallpaperEngine` | `true` | Couleurs tirées du fond Wallpaper Engine quand il tourne |
| `explorer` | `true` | Explorateur de fichiers en mode sombre / clair du thème, avec fond Mica. Pour teinter aussi le contenu : Paramètres → Intégrations → *Contenu de l'Explorateur* (installe ExplorerBlurMica, outil open source, avec les droits administrateur) |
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
| `replaceWindowsNotifications` | `true` | Cache les bannières de Windows : seules les notifications du shell s'affichent |
| `checkUpdates` | `true` | Cherche une nouvelle version sur GitHub au démarrage puis toutes les 6 h et prévient par une notification (rien ne s'installe sans clic) |
| `apps.terminal` / `browser` / `explorer` / `editor` | `wt.exe`, défaut, `explorer.exe`, VS Code | Applis des raccourcis |
| `keybinds` | `{}` | Remplacements du préréglage, voir [RACCOURCIS.md](RACCOURCIS.md) |

Photo du tableau de bord : celle de ton compte Windows, ou `profile.png` placé à côté de `shell.json`.

## Packs d'icônes

Paramètres → Apparence → *Icônes des applis*. Un pack est un dossier dans `%APPDATA%\WenexaShell\icons\` :

- un thème d'icônes Linux (Papirus, Tela, WhiteSur… avec ses dossiers `apps/`, en SVG ou PNG) ;
- ou de simples images nommées comme l'appli : `spotify.png`, `discord.svg`, `code.png`…

Le bouton *Télécharger Papirus* installe le pack Papirus tout seul. Une appli absente du pack garde son icône Windows.

## Notifications

Les notifications de Windows s'affichent façon Caelestia (en haut à droite, groupées par appli, glisser pour fermer)
et restent dans le centre de notifications (`Win + Alt + N`, ou la cloche des réglages rapides).
Par défaut, les bannières de Windows sont cachées pour chaque appli (réglage *Afficher les bannières* de Windows) : seules celles du shell apparaissent.
Paramètres → Système : *Ne pas déranger* et *Remplacer les notifications de Windows* (désactiver, ou désinstaller le shell, remet les bannières).

## Bureaux

- Une nouvelle fenêtre coupe en deux la tuile sous la souris. Si l'appli refuse d'être aussi petite (Discord, Steam…), la séparation se déplace pour lui laisser la place ; elle ne flotte au centre qu'en dernier recours.
- Quand le shell redémarre (réglage, mise à jour), chaque fenêtre retrouve son bureau.
- Un bureau spécial qui se vide (appli rangée dans la zone de notification) se referme tout seul.

## Jeux et fenêtres agrandies

- Un jeu en plein écran sans bordure (Garry's Mod, etc.) appartient au bureau où il a été lancé : il est réduit quand tu changes de bureau et revient quand tu y retournes.
- Le bouton *Agrandir* d'une fenêtre (ou `Win + Alt + F`) l'agrandit dans la zone du bureau, par-dessus les autres tuiles, sans couvrir la barre ni le cadre (comme `fullscreen 1` de Hyprland). `Win + F` reste le vrai plein écran.

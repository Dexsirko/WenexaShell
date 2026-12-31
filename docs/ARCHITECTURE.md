# Architecture

Un seul programme WPF (.NET 10), publié en un `.exe` autonome.

```
src/WenexaShell/
├── App.xaml(.cs)        Démarrage, instance unique, --recover, msg <commande>
├── ShellHost.cs         Relie tout : écrans, barre, panneaux, gestionnaire, raccourcis, icône, commandes
├── Core/
│   ├── Native.cs        Appels Win32 (fenêtres, DWM, clavier, barre des tâches)
│   ├── Config.cs        shell.json, valeurs par défaut, journal
│   ├── Keybinds.cs      Crochet clavier sur son propre fil, gestion de la touche Windows
│   ├── Theme.cs         Palettes fixes et couleurs tirées du fond d'écran
│   ├── SafetyState.cs   Ce qu'il faut remettre en ordre en cas de plantage
│   └── Icons.cs         Glyphes Material Icons
├── Wm/
│   ├── WindowManager.cs Suivi des fenêtres (WinEvent), bureaux, focus, décorations
│   ├── Model.cs         Fenêtres, bureaux, écrans, règles, dispositions dwindle/master
│   └── WindowAnimator.cs Déplacements animés
├── Services/            Son (NAudio), médias (contrôles Windows), météo, statistiques,
│                        liste des applis, icônes, calculatrice, barre des tâches
└── Ui/                  Barre, cadre, lanceur, tableau de bord, alimentation, volume
scripts/                 build, install (progressif), optimize, uninstall — en ASCII pur
```

## Principes

- **Ne jamais perdre une fenêtre.** Les fenêtres cachées par les bureaux sont notées dans
  `%LOCALAPPDATA%\WenexaShell\state.json` ; au démarrage suivant, ou avec `--recover`, elles sont rendues.
- **Ne jamais bloquer le clavier.** Le crochet clavier tourne sur son propre fil et ne fait que poster les actions.
- **Ne jamais bloquer sur une appli figée.** Les déplacements utilisent `SWP_ASYNCWINDOWPOS` et `ShowWindowAsync`.
- **Léger.** Les statistiques ne sont lues que quand le tableau de bord est ouvert ; la barre se met à jour une fois par seconde.
- **Scripts en ASCII.** PowerShell 5.1 lit un fichier sans BOM dans la page de code du système : les accents cassent tout.

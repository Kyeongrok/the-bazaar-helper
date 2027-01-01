# Bazaar Advisor

[![English](https://img.shields.io/badge/lang-English-blue.svg)](README.md)
[![한국어](https://img.shields.io/badge/lang-한국어-lightgrey.svg)](README.ko.md)

A Windows WPF desktop app that suggests **what to pick right now** while you play The Bazaar.
A BepInEx plugin inside the game exports the current run, and the app scores your options based on Kripparrian's build guides on Mobalytics.
It includes five **Mak** builds (Magnus' Femur, Self-Poison, Magic Carpet, Potion, Freeze) and five **Karnok** builds (Self-Slow, Max Health, Karst Enrage, Poison, Burn).

## Features

- **Shop items**: ranks the items in the current shop against your target build (Suggested/Good/Okay/Low/Pass), with reasons and a warning when you can't afford one
- **Level-up skills**: ranks skill choices the same way
- **Events and merchants**: estimated from build keywords in the name (for example, a "Potion" merchant ranks higher for the Potion build) and marked as a guess
- **Target build**: works out how likely each build is (%) and how many core items you have. Once a guide's commit point passes (day 6 for Femur, for example), suggestions lean toward the top build
- **Core items still needed**, **items to sell** (not used by any likely build), and guide tips
- **Build guide page**: the core and per-stage items, synergies, suggested enchants and tips behind the suggestions
- **Card pictures**: the plugin reads them the way the game does (ArtKey → Addressables) and saves them as PNG in `%LocalAppData%\BazaarAdvisor\images`. The app requests the cards in the build guides ahead of time, and they fill in one by one while the game is running
- **Languages**: English and Korean (Settings → General → Language; restart the app to apply). Korean card names come from the translation database the game downloads (`LocalLow\Tempo Storm\The Bazaar\prod\cache\translations\ko-KR.bytes`). Suggestions are calculated from the English originals, so they don't depend on the language
- **In-game hotkeys**: pick choices, reroll or take the top suggestion with one key press (you can turn hotkeys off or rebind them in Settings)
- A **DB** button on each card searches bazaardb.gg (click the card itself for your own and guide cards)
- **Use it on top of the game**: pin the window with the title bar button and set the background opacity in Settings (20–100%, with live preview). Only the background turns transparent; text and buttons stay as they are

## Structure

| Project | Description |
| --- | --- |
| `BazaarAdvisor` | App entry point and DI container. Also builds the plugin into `Plugin\` if the game is installed |
| `BazaarAdvisor.Forms` | Views and view models (MVVM): suggestions, build guide, settings |
| `BazaarAdvisor.Main` | Watches the state file, loads build guides, **recommendation engine** (guide-based scoring), installs the plugin |
| `BazaarAdvisor.Support` | Shared controls for the custom window chrome (title bar buttons and so on) |
| `BazaarAdvisor.Plugin` | BepInEx 5 plugin: exports the game state to `%LocalAppData%\BazaarAdvisor\state.json` and runs the in-game overlay and hotkeys |
| `BazaarAdvisor.Main.Tests` | Tests for the recommendation engine and state parsing (no external packages) |

```
The Bazaar ── BepInEx plugin ──▶ state.json ──▶ WPF app (GameStateWatcher → RecommendationEngine → UI)
              TheBazaar.Data.Run / CurrentState / Entities
```

The app reads these directly from the game's cache: `cards.json` (name → ArtKey) and `translations\<language>.bytes` (SQLite, keyed by the MD5 of the English text).

The plugin reads `TheBazaar.Data.Run` (day/hour, wins and losses, hero, gold, level, health, board, stash, skills),
`Data.CurrentState` (phase such as Choice/Encounter/LevelUp, reroll cost, and `SelectionSet`, the cards you can pick now) and `Data.Entities` (card details).
It does not change game rules or save data. When you press a hotkey or an overlay button, the plugin picks, buys and moves cards for you.

## Download

Get it from the [latest release](https://github.com/Kyeongrok/the-bazaar-helper/releases/latest). You do not need to install .NET.

- **Installer**: `BazaarHelper-win-Setup.exe` — updates itself when a new version comes out
- **Single executable**: `BazaarAdvisor-v*-win-x64.exe` — runs without installing

Then follow steps 1, 3 and 4 below.

## Install and run

1. BepInEx 5 must be installed in the game folder (if you already use `BazaarWheelClickFunc`, you're set).
2. Build and run:
   ```powershell
   dotnet build BazaarAdvisor/BazaarAdvisor.csproj
   dotnet run --project BazaarAdvisor/BazaarAdvisor.csproj
   ```
3. With the game closed, click ⚙ at the top left of the app → **Install plugin**. You can change the game folder in the same window.
4. Start the game and begin a run. The right side of the title bar changes to `● Updated HH:mm:ss` and suggestions appear.

- .NET 8 SDK (`net8.0-windows`)
- MVVM: `CommunityToolkit.Mvvm`, page transitions: `LazyRegion.WPF`
- If the game is not in the default location (`C:\Program Files (x86)\Steam\steamapps\common\The Bazaar`), use `dotnet build BazaarAdvisor/BazaarAdvisor.csproj -p:BazaarDir="D:\...\The Bazaar"`

## How scoring works (guide-based rules)

`BazaarAdvisor.Main/Services/RecommendationEngine.cs`

1. **Build score** = role points of the cards you own (core 10, early/mid/late 6–7, support 4, filler 2, core skill 8, useful skill 4) × tier multiplier (Bronze 1 to Legendary 1.6) + 5 per completed synergy pair + 2 for a suggested enchant. Cards in the stash count at 0.7×.
2. **Build likelihood** = softmax of the build scores. The temperature is `max(4, 14 - day)`, so several builds stay open early and the top one takes over later.
3. **Choice score** = Σ (build likelihood × value in that build). Value = role points (adjusted for stage and day) + synergy with cards you own + upgrading an item you already have (+6 for priority upgrades) + suggested enchant.

Weights and item lists are in `mak_builds.json` and `karnok_builds.json` under `BazaarAdvisor.Main/Data/`.
To change them without touching the code, copy a file to `%AppData%\BazaarAdvisor\builds\`, edit it and click **Reload guide** in the app (your folder takes priority).
To add another hero, add a file such as `vanessa_builds.json` with `"hero": "Vanessa"`.

To plug in a model trained on play records later, replace `RecommendationEngine` with an implementation that has the same input and output (`GameSnapshot` → `AdvisorResult`).

## Tests

```powershell
dotnet run --project BazaarAdvisor.Main.Tests
```

## Credits

Build data: Kripparrian's Mak and Karnok build guides on Mobalytics
- https://mobalytics.gg/the-bazaar/mak-builds

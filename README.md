<div align="center">
  <img src="assets/branding/clara-logo.png" alt="CLARA Tactical Persona Shield Logo" width="210" />

  <h1>CLARA</h1>
  <p><strong>C</strong>lash <strong>L</strong>oot &amp; <strong>A</strong>utomated <strong>R</strong>esource <strong>A</strong>ssistant</p>
  <p>Windows CLI automation for Clash of Clans resource farming, wall dumping, and builder management on Google Play Games PC.</p>

  <p>
    <a href="https://github.com/GedeOke/CLARA/releases"><img src="https://img.shields.io/github/v/release/GedeOke/CLARA?color=F5B82E&label=release&style=flat-square" alt="Latest GitHub Release" /></a>
    <img src="https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square" alt=".NET 10.0" />
    <img src="https://img.shields.io/badge/OpenCV-OpenCvSharp4-D946EF?style=flat-square" alt="OpenCvSharp4" />
    <img src="https://img.shields.io/badge/platform-Windows%20x64%20(GPG%20PC)-1E293B?style=flat-square" alt="Windows x64 Google Play Games PC" />
  </p>
</div>

---

## Local tactical analysis

The bundled home detector ranks collector and wall controls during `run`. Use [the tactical guide](docs/tactical-ai.md) to inspect its predictions, prepare an optional combat model and replay captures. The `analyze` command never sends game input. Combat spell casting requires a combat model and `--cast-spells`.

## Why CLARA Exists

Clash of Clans removed troop training timers, spell brewing queues, and hero recovery cooldowns in the *Clash Anytime* update. Armies are ready instantaneously, which shifts unattended farming constraints from army timers to three new bottlenecks:

1. **Storage saturation:** back-to-back raids cap Gold and Elixir storages within an hour unless excess loot is routed into walls and upgrades automatically.
2. **Builder starvation:** assigning every free builder to multi-day upgrades leaves zero builders available to dump surplus resources into walls.
3. **Session pacing:** attacking 24 hours nonstop with zero cooldown creates an obvious machine signature.

CLARA addresses all three through an external Win32 pixel-inspection finite state machine. It reads game counters directly from the Google Play Games PC window, reserves one dedicated builder for wall upgrades, spends extra builders on suggested building upgrades, deploys perimeter collector-ring attacks with early surrender once outer loot stalls, and enforces randomized break windows.

## Architecture and Farming Loop

CLARA operates strictly outside the game process. It uses Win32 `PrintWindow` (`PW_RENDERFULLCONTENT`) with a desktop `BitBlt` fallback, normalizes frames to `1280x720`, classifies screens with `OpenCvSharp4`, and sends Gaussian-jittered mouse clicks with a dedicated global `F10` kill-switch thread.

```mermaid
stateDiagram-v2
    [*] --> DetectScreen
    DetectScreen --> PopupRecovery: Disconnect / Maintenance / Under Attack
    PopupRecovery --> DetectScreen

    DetectScreen --> HomeVillage: Attack button matched
    HomeVillage --> ScheduledBreak: Active session window elapsed
    ScheduledBreak --> DetectScreen: Cooldown finished

    HomeVillage --> BuilderMenu: Surplus Gold/Elixir (Wall Dump or FreeBuilders >= 2)
    BuilderMenu --> HomeVillage: Confirm upgrade or Escape

    HomeVillage --> AttackMenu: Storage below spend thresholds
    AttackMenu --> EnemyScout: Find a Match
    EnemyScout --> EnemyScout: Loot below filter (tap Next)
    EnemyScout --> HomeVillage: MaxNextCount reached (protect Gold)
    EnemyScout --> ActiveCombat: Target matched (zoom out + collector ring drop)

    ActiveCombat --> BattleSummary: Enemy loot stalled (early surrender) or timer ended
    BattleSummary --> DetectScreen: Return Home
```

## Quick Start

### Option 1: Standalone Windows Release

1. Download the latest `CLARA-v*-win-x64.zip` archive from the [Releases](https://github.com/GedeOke/CLARA/releases) page (or from your local `releases/` folder) and extract it.
2. Double-click `clara.exe` to open the interactive launcher menu, or run subcommands from PowerShell:

   ```powershell
   .\clara.exe version
   .\clara.exe simulate --steps 11
   ```

### Option 2: Build from Source

Requires Windows 10/11 (x64) and `.NET 10 SDK`:

```powershell
git clone https://github.com/GedeOke/CLARA.git
cd CLARA
dotnet build Clara.sln
dotnet test Clara.sln
dotnet run --project src/Clara.Cli -- simulate --steps 11
```

## Offline village planning

From the extracted Windows release, try the included fictional scenario. All planning commands print JSON and work without opening the game. For a source build replace `.\clara.exe` with `dotnet run --project src/Clara.Cli --`.

```powershell
.\clara.exe plan --scenario docs/examples/plan.json
```

The example compares saving with buying one wall immediately. Saving finishes the building at 18:00 UTC. Buying the wall first finishes at 22:00 UTC. The four-hour difference assumes 500,000 gold per hour. Edit a copy of the example to model your own village.

- Use whole Gold or Elixir units, UTC timestamps and integer seconds. Give the target a stable instance ID and the **destination** level. Confirm costs, builder availability, prerequisites and reserve yourself. A builder with `wallsOnly: true` cannot start a building.
- Use `null` for unknown income. Zero means no income. Optional `lowIncomePerHour` and `highIncomePerHour` run separate cases. If rankings disagree Clara withholds a winner. The default finish deadline is seven days. Set `horizonSeconds` to change it.
- A comparison is hypothetical. The following commands save the example locally, replay it and compare changes without rewriting the original.

```powershell
$f = .\clara.exe plan --scenario docs/examples/plan.json --save | ConvertFrom-Json
.\clara.exe history --village demo
.\clara.exe explain --forecast $f.id --replay
.\clara.exe explain --forecast $f.id --compare my-edited-plan.json
```

### Import and inspect

```powershell
.\clara.exe import --file village.json
.\clara.exe snapshot --village '#YOURTAG'
.\clara.exe inspect --image village.png --digits assets/digits
.\clara.exe inspect --image counter.png --crop
```

The supported [public export sample](https://gist.github.com/FireSquid6/17d56e08a5a7746ca1be5c215090420f) has a tag, Unix timestamp and Home Village buildings with data, lvl and optional cnt or timer. Other sections are ignored. Timers yield estimated finishes. Grouped rows do not identify individual buildings. If snapshots disagree at the same instant, use `snapshot --village '#YOURTAG' --select ID` with the chosen inventory hash. An optional scenario field `"evidenceIds": ["HASH"]` links a saved plan to that village's selected snapshot as of the scenario time.

Inspection reads a 16:9 game screenshot using default regions or a pre-cropped counter. Home Village readings stay separate from `enemyLoot`, which is populated only on recognized scout and combat screens. The bundled digit bank loads by default. Optional normalized masks such as `3.hud.png` supplement the original digit templates. Scores measure glyph overlap. Confirm candidates manually. Neither a screenshot nor an inventory automatically fills current balances or builder availability.

On a scout, `clara inspect --image <path>` reports `deployment.cardCounts` for the first ten card positions and candidate drop points in 1280 × 720 coordinates. The reader also accepts native-size scout crops with the End Battle and Next buttons visible. A null count means no reliable multiplier or supported siege template. Hero cards normally have no multiplier. Only configured troop slots are considered for troop drops.

After zooming out, Clara looks for diagonal red boundary segments on both sides of the base and chooses points outside their outer envelope. If the outline or all troop counts are missing, it stops the search. A card is selected once. A follow-up batch requires a smaller positive count consistent with the previous batch. Unknown or unchanged counts do not authorize more taps on that card. Hero ability activation is separate.

Smart Wall Upgrade uses the English 1280 × 720 layout. It compares the price in the Builder list with the confirmation dialog and requires a matching wall title, Confirm label and Gold or Elixir icon. A missing or conflicting payment signal stops the run. After a tap, Clara counts a wall only when the selected balance drops by the quoted price and the other balance stays unchanged. If verification fails, check the village before restarting. The payment may already have gone through.

Enemy digit variants live under `assets/digits/enemy`. Each digit PNG contains a horizontal strip of 20 by 28 binary samples. Keep these assets with the executable. After three scout checks, Clara can attack when visible loot alone meets the filter. If two counters are readable and at least one is positive but the target is unconfirmed, Clara can skip it within the configured Next budget. Otherwise unresolved partial or missing loot triggers End Battle and stops the CLI with exit code 3. Three missing village readings or three combat checks without deployment context also stop the run. After deployment, unreadable frames do not advance the stall counter. The configured battle deadline still applies. Session loot estimates use the last readable counters and may undercount later gains. Check the battle summary for the actual payout.

### Check a forecast against a result

Save a forecast **before** the observed start. After confirming what happened, write the following fields to a local file, replacing the example values. Use UTC whole seconds. The selected option is `save` or `wall`. Omit income if the interval is incomplete.

```json
{
  "forecastId": "saved forecast ID",
  "villageId": "demo",
  "targetId": "building-1",
  "level": 2,
  "option": "wall",
  "actualStartUtc": "2026-12-14T16:15:00Z",
  "income": {"fromBalance":7000000,"toBalance":9000000,"spent":0,"bonuses":0,"seconds":15300,"capped":false}
}
```

```powershell
.\clara.exe outcome --file result.json
.\clara.exe evaluate --village demo
```

Submitting a correction appends another observation. Evaluation uses the latest submission for each forecast. Set `changedPlan` to true if assumptions changed. If only completion bounds are known, provide `lastUnfinishedUtc` or `finishedByUtc` and leave the start null. These cases do not count toward start-time accuracy.

Coverage is the fraction with scored starts. Errors are absolute seconds. The comparison rate uses the median of earlier confirmed, uncapped income intervals in that village and currency. Each interval ends at the observed start and excludes bonuses while adding back spending. Compare the two errors on the same paired sample. No suggestion automatically changes the configuration.

History lives in `%LOCALAPPDATA%\CLARA\history.db`. Use `--db FILE` to isolate a test database. Keep database files and backups private. To permanently delete one village from the active database, repeat its ID with `forget --village ID --confirm ID`. Backups are separate.

## One-Time UI Template Calibration

Monitor DPI scaling and window borders vary slightly across Windows setups, so CLARA crops UI button templates directly from your own Google Play Games PC window once before running live raids:

1. Open Clash of Clans in **Google Play Games PC** in `16:9` windowed mode (`1280x720` or `1600x900` recommended), set your farming Army Recipe in-game, and capture a normalized `1280x720` frame:

   ```powershell
   .\clara.exe capture --out logs/home.png
   ```

2. Inspect the calibration checklist to see which PNG files in `assets/templates/` still need to be cropped:

   ```powershell
   .\clara.exe calibrate check
   ```

3. Crop each required button from your `1280x720` captures into `assets/templates/`:

   ```powershell
   .\clara.exe calibrate crop --image logs/home.png --name attack_btn.png --left 24 --top 592 --width 124 --height 102
   ```

4. Verify OCR accuracy on your village resources, builder counter (`Free/Total`), and enemy scout counters:

   ```powershell
   .\clara.exe test-ocr --image logs/home.png
   ```

   If you want custom glyph masks matched to your exact display rendering, append `--export-glyphs logs/glyphs` and place the exported `0.png` through `9.png` and `slash.png` masks in `assets/digits/`.

5. Start unattended farming once all `Required` templates show `Ready`:

   ```powershell
   .\clara.exe run --config config/appsettings.json
   ```

   Press **`F10`** at any moment to stop CLARA and release mouse control immediately.

## Background farming on Google Play Games PC

Open Clash of Clans in windowed mode and leave it unminimized. You can cover the window with other apps. Select **8. Background Farming** or run a bounded session from the release folder.

```powershell
.\clara.exe run --background --max-raids 2
```

For spell casting, [prepare a combat model](docs/tactical-ai.md) and add `--ai-model assets/village.onnx --cast-spells`.

The driver uses passive PrintWindow capture and posts messages directly to the Google Play Games CROSVM_1 surface. It never restores a minimized window, requests foreground focus, moves the desktop cursor or sends global input in this mode. The global F10 stop shortcut remains active. Direct background runs skip the startup update prompt.

A missing or replaced game window, black capture, rejected message or repeated unconfirmed menu action stops the run. Check that the game is open and responsive before restarting. Keep the desktop unlocked and avoid manually interacting with the game during a run. A successful message post alone cannot confirm a game action. CLARA checks the next screen, troop counts, spell counts and upgrade balances where available. Other Google Play Games builds may handle messages differently.

## CLI Commands

| Command | Purpose |
| :--- | :--- |
| `clara` (no arguments / double-click) | Open the interactive terminal launcher menu with error-pause protection so the console window stays open. |
| `clara version` (or `--version`) | Render the TrueColor CLARA emblem, acronym expansion, and active SemVer build in the terminal. |
| `clara update [--check-only] [-y]` | Check GitHub Releases for a newer version, prompt for confirmation, and install in place inside CLARA's directory while preserving user config and calibrated templates. |
| `clara run --background [--max-raids <n>]` | Farm through the Google Play Games window while other applications stay active. |
| `clara run [-c <path>] [--max-steps <n>]` | Check for updates, attach to Google Play Games PC, arm the `F10` kill-switch, and run the live telemetry farming loop. |
| `clara capture [-o <path>]` | Capture the Clash of Clans client area normalized to `1280x720`. |
| `clara calibrate check` | Display calibration status for all required and optional template PNGs. |
| `clara calibrate crop -i <png> -n <name> -x <px> -y <px> --width <px> --height <px>` | Slice a template directly from a `1280x720` capture into `assets/templates/`. |
| `clara test-ocr -i <png> [--export-glyphs <dir>]` | Read counters for the detected screen only. Preview decisions only for complete village or scouting readings. |
| `clara simulate [-s <steps>]` | Run an offline synthetic raid, wall-dump, and building-upgrade simulation. |

## Configuration Reference (`config/appsettings.json`)

| Key | Default | Behavior |
| :--- | :--- | :--- |
| `windowTitle` | `"Clash of Clans"` | Substring matched against visible Windows desktop titles. |
| `lootFilter.mode` | `"Any"` | `Any` attacks when combined Gold+Elixir, paired Gold & Elixir, or Dark Elixir meets threshold. `GoldAndElixir` requires both Gold and Elixir floors simultaneously. |
| `lootFilter.minCombinedGoldElixir` | `1300000` | Combined Gold + Elixir floor for `Any` mode. |
| `lootFilter.maxNextCount` | `40` | Maximum `Next` skips per search cycle before returning home to protect village Gold. |
| `economy.enableWallDump` | `true` | Use Gold or Elixir for verified wall upgrades from the Builder menu. |
| `economy.requireBothStoragesFullForWalls` | `true` | Wait for both full bars before starting a wall visit. This replaces the fixed triggers. CLARA checks the left edges of both bars and requires amounts in multiples of 100,000 because near-full bars can look identical. This is a visual estimate. |
| `economy.enableAutoBuildingUpgrade` | `false` | Save balances for walls. Older custom configs must opt into the full-bar rule explicitly. |
| `economy.enableWallDrainMode` | `true` | Recheck both balances and the wall price before each additional upgrade. |
| `economy.maxWallsPerDrainSession` | `12` | Stop upgrading at this many verified walls and resume farming. The budget resets after a completed raid. |
| `economy.wallDrainStopGold` / `wallDrainStopElixir` | `2000000` | Keep at least this much of each resource in drain mode, or its minimum reserve if higher. |
| `economy.reserveBuilderForWalls` | `true` | Keeps 1 free builder dedicated to wall upgrades; building upgrades require `FreeBuilders >= 2`. |
| `economy.minimumReserveGold` | `1000000` | Gold floor never spent on upgrades so matchmaking `Next` fees stay funded. |
| `combat.strategy` | `"CollectorRing"` | `CollectorRing` distributes drops around the isometric diamond perimeter; `FourSideSpam` groups drops per flank. |
| `combat.troopSlotCount` | `2` | Troop and siege slots before heroes. Match this to the army layout. |
| `combat.dropsPerRound` | `24` | Upper limit per batch, also capped by the visible count and available points. |
| `combat.maxDeployWaves` | `3` | Maximum batches per card, including the first. |
| `combat.earlyEndBattleIdleSeconds` | `10` | Seconds of unchanged enemy loot before CLARA surrenders early to maximize loot per hour. |
| `session.minActiveMinutes` / `maxActiveMinutes` | `42` / `68` | Randomized active farming window duration before entering a cooldown break. |
| `session.minBreakMinutes` / `maxBreakMinutes` | `15` / `28` | Randomized break window duration between active farming sessions. |
| `autoUpdate.enabled` | `true` | Checks GitHub Releases at `clara run` startup and displays an interactive install prompt when a newer version exists. |
| `autoUpdate.repository` | `"GedeOke/CLARA"` | Target `owner/repo` queried against the GitHub Releases REST API. |

## Diagnostic Logging (NLog)

CLARA writes structured diagnostic logs right beside `clara.exe` in the application directory so errors and vision mismatches are immediately traceable:

- `clara.log`: full action-by-action trace (`Bootstrap`, `Config`, `AutoUpdater`, `Win32GpgDriver`, `HotkeyMonitor`, `ScreenDetector` including nearest candidate score on `Unknown` frames, `CocDigitReader`, `EconomyPlanner`, `LootEvaluator`, `AutoFarmEngine`, and `Watchdog`), auto-archived at `10 MB` (up to 5 rolls).
- `clara.error.log`: filtered `WARN`, `ERROR`, and `FATAL` entries with full exception stack traces and visible window title samples when the Google Play Games PC window cannot be found.

## Versioning and Release Workflow

CLARA uses single-source Semantic Versioning (`MAJOR.MINOR.PATCH`) stored in [`VERSION`](VERSION) and injected at compile time via [`Directory.Build.props`](Directory.Build.props):

- New features (`[Add]::`) increment **MINOR** (`1.0.0` -> `1.1.0`).
- Updates and bug fixes (`[Update]::` / `[Hotfix]::`) increment **PATCH** (`1.1.0` -> `1.1.1`).
- Breaking configuration or CLI changes increment **MAJOR** (`1.x.y` -> `2.0.0`).

To bump the version and prepend a dated entry to [`CHANGELOG.md`](CHANGELOG.md):

```powershell
.\scripts\bump-version.ps1 -Type hotfix -Summary "tighten HSV threshold on bright snow village theme"
```

To verify all tests, publish a self-contained single-file `win-x64` release bundle under `releases/v<version>/` + `releases/CLARA-v<version>-win-x64.zip`, and optionally publish to GitHub Releases:

```powershell
.\scripts\publish-release.ps1
.\scripts\publish-release.ps1 -PublishGitHub
```

Packaging checks NuGet advisories for direct and transitive packages and checks PyPI advisories and SHA256 hashes for the Windows x64 Python 3.12 training environment. It requires network access. The ZIP checksum is written alongside the archive. Revalidate any replacement home model before updating its pinned hash. Use `-IncludeLocalCombatModel` only for private local builds.

Use `clara capture --background --out logs/check.png` to inspect an unminimized game window without moving the mouse or taking focus. CLARA skips an unavailable wall offer until the next raid if the Builder menu is still visible. A mismatched confirmation or uncertain debit stops the run. A troop card can reuse perimeter points after all previous batches on that card debit exactly and no red warning appears.

## Project Layout

```text
CLARA/
├── assets/
│   ├── branding/                 # Official CLARA PNG logos and multi-size Windows .ico
│   ├── digits/                   # Optional custom 0-9 and slash OCR glyph overrides
│   └── templates/                # 1280x720 UI button templates cropped from your client
├── config/
│   └── appsettings.json          # Loot filter, wall reserve, combat, and session settings
├── scripts/
│   ├── bump-version.ps1          # Automated SemVer bump + CHANGELOG updater
│   └── publish-release.ps1       # Local single-file win-x64 packager + GitHub Release publisher
├── src/
│   ├── Clara.Core/               # FSM engine, OpenCV vision/OCR, EconomyPlanner, Win32 driver
│   └── Clara.Cli/                # Spectre.Console CLI (clara.exe) with embedded terminal emblem
├── tests/
│   └── Clara.Tests/              # xUnit test suite covering economy, OCR, vision, and FSM
├── CHANGELOG.md
├── Directory.Build.props
└── VERSION
```

## Disclaimer

Third-party automation violates the Supercell Terms of Service. Although CLARA interacts exclusively through external desktop window pixels and standard mouse events without reading process memory or network traffic, using automation carries account suspension risk at your own discretion. Keep randomized session breaks enabled.

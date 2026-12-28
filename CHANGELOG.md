# Changelog

All notable changes to CLARA (Clash Loot & Automated Resource Assistant) are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.15.1] - 2026-12-28

### Fixed
- [Hotfix] Recognize checked Battle chests and alternate village buttons, verify the home HUD and limit repeated watchdog input.
- [Hotfix] Recover obscured Builder balances only when the second reading matches the known balance or exact debit.

## [1.15.0] - 2026-12-28

### Added
- [Add] Resume farming after unavailable wall offers and reuse deployment points only after verified troop debits.

- [Add] Capture passive screenshots with `clara capture --background`.
- [Add] Check the pinned home model, training wheels and dependency advisories before packaging.

### Fixed
- [Hotfix] Include lower-row wall payments and wait for the summary after sending surrender once.

### Changed
- [Update] Ship .NET 10.0.16, OpenCvSharp 4.14, ONNX Runtime 1.32 and Spectre.Console 0.57.2. Use row spans for image matching and OCR.
- [Update] Use PyTorch 2.16 with the Dynamo exporter, ONNX 1.24 and OpenCV for training data.

## [1.14.1] - 2026-12-28

### Fixed
- [Hotfix] distinguish 8 from 6 in background scout Gold counters

## [1.14.0] - 2026-12-28

### Added
- [Add] support background farming on Google Play Games PC and recognize event chest rewards

## [1.13.0] - 2026-12-25

### Added
- [Add] add adaptive village scouting, spell targeting, private review captures and raid analytics

## [1.12.1] - 2026-12-25

### Changed
- [Update] refresh home detector and verify predictions against grouped village captures

## [1.12.0] - 2026-12-21

### Added
- [Add] auto-load combat ONNX model (`assets/village.onnx`) and enable tactical spell casting by default via `CombatConfig` (`aiModelPath`, `castSpells`), bundling `models/village.onnx` in release builds
- [Add] ZapQuake Air Defense targeting: prioritize 1 Earthquake and up to 2 Lightning spells per Air Defense location before rotating to the next Air Defense

## [1.11.2] - 2026-12-21

### Fixed
- [Hotfix] prevent spell lockout on pre-cast abort, fix combat tracker staleness resets, filter out-of-bounds targets before DistinctBy, and guard pre-cast ONNX detection errors
- [Hotfix] skip enemy bases with unreadable deployment boundaries (up to 2 consecutive) instead of aborting, and recover obscured home HUD via watchdog Escape
- [Hotfix] align selected wall row price reads, relax StorageBars full check to 50k increments, gate HomeVision inference on multi-match ambiguity, allow auto building upgrades while saving for full-storage walls, and retry false-positive building rows
- [Hotfix] pad border crops in `train-home.py` via `home_data.crop_patch`

### Changed
- [Update] support 7 builders (Goblin Builder), register `wall_close.png` in `CoreTemplates`, and validate CLI `--max-steps` / `--cast-spells` flags early

## [1.11.1] - 2026-12-17

### Fixed
- [Hotfix] calibrate village gold and selected Lightning cards from live captures

## [1.11.0] - 2026-12-17

### Added
- [Add] add local YOLO home detection for wall rows, upgrade buttons and collectors

## [1.10.3] - 2026-12-17

### Fixed
- [Hotfix] gate wall upgrades on both full storage bars and retry uncertain farming reads

## [1.10.2] - 2026-12-16

### Fixed
- [Hotfix] fix builder slash detection, partial HUD farming and bonus loot OCR

## [1.10.1] - 2026-12-15

### Fixed
- [Hotfix] fix spell selection, deferred cast verification and village OCR in bounded farming sessions

## [1.10.0] - 2026-12-15

### Added
- [Add] add local tactical AI, battle replay, heatmaps and opt-in spell casting

## [1.9.2] - 2026-12-15

### Fixed
- [Hotfix] fix reward chest recovery, deployment boundaries and siege card recognition

## [1.9.1] - 2026-12-15

### Fixed
- [Hotfix] fix deployment boundaries and limit troop drops by visible card counts
## [1.9.0] - 2026-12-14

### Added
- [Add] add smart wall upgrades with price checks, verified debits and automatic farming resume
## [1.8.4] - 2026-12-14

### Fixed
- [Hotfix] fix partial scout skips, reward confirmation and farming HUD readings
## [1.8.3] - 2026-12-14

### Fixed
- [Hotfix] fix village and enemy HUD readings and resume farming with verified partial counters
## [1.8.2] - 2026-12-14

### Fixed
- [Hotfix] fix enemy loot OCR, bound unreadable HUD retries and recognize victory rewards
## [1.8.1] - 2026-12-14

### Fixed
- [Hotfix] fix village digit 3 and Dark Elixir glare, gate OCR by screen and defer actions on unreadable counters
## [1.8.0] - 2026-12-14

### Added
- [Add] add confirmed outcome scoring and historical income comparisons
## [1.7.0] - 2026-12-14

### Added
- [Add] add offline village export intake, snapshot reconciliation and OCR inspection
## [1.6.0] - 2026-12-14

### Added
- [Add] add local SQLite forecast history, frozen explanations and village deletion
## [1.5.0] - 2026-12-14

### Added
- [Add] add offline building and wall schedule comparisons
## [1.4.1] - 2026-12-14

### Fixed
- [Hotfix] Fix 360-degree active troop slot distribution, post-zoom fresh deploy frame for heroes, clouding EndBattle false-surrender, and red-cost Upgrade Confirm modal guard
## [1.4.0] - 2026-12-14

### Added
- [Add] Add card_gray loop-until-empty 100% troop deploy with red-line outer offset, Hero ability activation, and WallDrainMode farm-to-full drain-to-empty hysteresis
## [1.3.4] - 2026-12-14

### Fixed
- [Hotfix] Add Pick a Reward popup claim, Surrender active combat detection, smart affordable builder drawer with anti-loop cooldown, EnemyGold/digit-8 OCR fix, wider CollectorRing, and simulator glyph fix
## [1.3.3] - 2026-12-14

### Fixed
- [Hotfix] Tap Upgrade Wall/Building confirmation modal button and fallback from LiveDisplay when stdout is redirected
## [1.3.2] - 2026-12-14

### Fixed
- [Hotfix] Fix wall dump stale-frame capture, builder drawer close tap on Google Play Games PC, and Ctrl+C handler leak
## [1.3.1] - 2026-12-14

### Changed
- [Update] complete bundled 2026 UI templates (Next, End Battle, Return Home, Gold/Elixir upgrade) and move disconnect popup to optional
## [1.3.0] - 2026-12-14

### Added
- [Add] Google Play Games PC crosvm process lock, 2026 Clash UI ROIs, bundled native UI templates and Supercell font digits, plus guided calibration wizard
## [1.2.0] - 2026-12-14

### Added
- [Add] NLog structured logging next to clara.exe across every subsystem plus interactive zero-argument launcher
## [1.1.0] - 2026-12-14

### Added
- [Add] interactive GitHub Releases auto-updater with in-place executable swap and user config preservation
## [1.0.0] - 2026-12-14

### Added
- Rebranded solution, assemblies, namespaces, Windows executable (`clara.exe`), and multi-resolution application icon (`clara.ico`) under **CLARA** (*Clash Loot & Automated Resource Assistant*).
- Embedded TrueColor terminal emblem renderer (`ClaraBanner`) and `clara version` / `--version` CLI inspection powered by `OpenCvSharp4` and `Spectre.Console`.
- Single-source SemVer pipeline (`VERSION`, `Directory.Build.props`, `scripts/bump-version.ps1`, and `scripts/publish-release.ps1`) for local `win-x64` single-file distribution and GitHub Releases.
- Win32 Google Play Games PC capture (`PrintWindow` with desktop `BitBlt` fallback), Per-Monitor V2 DPI scaling, Gaussian-jittered mouse input, and dedicated `F10` global kill-switch monitor.
- `EconomyPlanner` enforcing `minimumReserveGold` protection, dedicated 1-builder wall reservation (`reserveBuilderForWalls`), wall dumping, and auto-suggested building upgrades.
- `CocDigitReader` HSV white-glyph resource and builder counter (`Free/Total`) OCR, `TemplateMatcher` with non-maximum suppression, and `ScreenDetector`.
- `AutoFarmEngine` finite state machine supporting `CollectorRing` perimeter deployment, early loot-stall surrender, randomized break scheduling, and stuck-screen watchdog captures.

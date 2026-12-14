# AutoFarmCoc (.NET 10) Design Specification

## Goal and Context

AutoFarmCoc is a Windows CLI automation tool for unattended Clash of Clans resource farming on Google Play Games PC. Following the Clash Anytime update (zero troop, spell, and hero training or recovery time), farming speed is no longer gated by army queues. The real constraints are storage caps, builder availability, and anti-bot session pacing.

The tool runs an unattended loop that collects village collectors, dumps excess Gold and Elixir into walls while keeping one builder reserved, upgrades suggested buildings when extra builders are free, searches matchmaking for high-loot bases, deploys collector-ring farming attacks with early surrender once outer loot stops flowing, and takes randomized breaks.

## Target Environment and Stack

- Platform: Windows 10/11 running Clash of Clans via Google Play Games PC (windowed mode, normalized internal frame `1280x720`).
- Runtime: `.NET 10` (`net10.0`) console application and class library.
- Computer Vision: `OpenCvSharp4` + `OpenCvSharp4.runtime.win` for template matching, HSV white-glyph isolation, and digit OCR on Clash of Clans resource counters.
- Win32 Integration: P/Invoke (`user32.dll`, `gdi32.dll`) with Per-Monitor V2 DPI awareness, `PrintWindow` (`PW_RENDERFULLCONTENT`) with desktop `BitBlt` fallback, humanized `SendInput` mouse events, and a dedicated `RegisterHotKey` (`F10`) global kill-switch thread.
- CLI: `Spectre.Console` live status view and diagnostic subcommands (`run`, `capture`, `calibrate`, `test-ocr`, `simulate`).
- Testing: `xUnit` across domain rules, synthetic OpenCV image matching, digit OCR parsing, and full FSM orchestration via `IDeviceDriver`.

## Non-Goals and Safety Boundaries

- No memory reading, packet tampering, APK patching, or anti-cheat hook injection. All observation uses external window pixels and standard desktop mouse input.
- No complex AI three-star war attacks. Combat focuses strictly on fast resource extraction per hour (`CollectorRing` and `FourSideSpam`) with early battle exit when loot stalls.
- No desktop GUI framework (WPF/WinForms). Configuration lives in `config/appsettings.json` and interaction happens through the CLI.

## Architecture Modules

1. `Configuration` (`BotConfig`): JSON-backed settings for window matching, loot filter thresholds, builder and wall-dump thresholds, combat drop parameters, ROI coordinates on a `1280x720` canvas, and active/break session windows.
2. `Humanizer` (`InputHumanizer`): Clamped Gaussian coordinate jitter within target rectangles, randomized action delays, and isometric diamond perimeter point generation for outer-ring troop drops.
3. `Scheduling` (`SessionScheduler`): Randomized active session timer (for example 42 to 68 minutes) paired with randomized cooldown breaks (15 to 28 minutes) so instant-army farming does not run continuously 24/7.
4. `Economy` (`EconomyPlanner`): Pure decision planner over `(Gold, Elixir, DarkElixir, FreeBuilders, TotalBuilders)`:
   - Protects `MinimumReserveGold` so matchmaking `Next` fees never starve.
   - Reserves 1 free builder exclusively for wall upgrades when `EnableWallDump` and `ReserveBuilderForWalls` are enabled.
   - Emits `DumpToWall` when Gold or Elixir crosses wall thresholds and `FreeBuilders >= 1`.
   - Emits `UpgradeSuggestedBuilding` only when `FreeBuilders >= RequiredBuildersForUpgrade` (2 when wall reserve is active, 1 otherwise) and resources cross building thresholds.
   - Emits `PauseStorageFull` when `FreeBuilders == 0` and both Gold and Elixir are full.
5. `Matchmaking` (`LootEvaluator`): Evaluates OCR-parsed enemy Gold, Elixir, and Dark Elixir against `Any` (OR across Gold+Elixir sum, individual floors, or Dark Elixir) or `GoldAndElixir` (strict AND) modes, enforcing `MaxNextCount` per search loop.
6. `Vision` (`TemplateMatcher`, `CocDigitReader`, `ScreenDetector`):
   - `TemplateMatcher`: Normalized cross-correlation (`CCoeffNormed`) with ROI support and non-maximum suppression for multi-target detection.
   - `CocDigitReader`: High-luminance white-text mask extraction, horizontal connected-blob segmentation, and `16x24` glyph matching for `0-9` digits and `Free/Total` builder counters. Supports custom user-calibrated digit PNGs in `assets/digits` with a built-in synthetic reference glyph set for offline tests and initial bootstrap.
   - `ScreenDetector`: Identifies `HomeVillage`, `BuilderSuggestionMenu`, `AttackMenu`, `CloudSearching`, `EnemyBaseScout`, `ActiveCombat`, `BattleEndSummary`, `DisconnectPopup`, `MaintenancePopup`, `UnderAttackPopup`, or `Unknown`.
7. `Automation` (`IDeviceDriver`, `Win32GpgDriver`, `Win32HotkeyMonitor`, `AutoFarmEngine`):
   - `IDeviceDriver`: Hardware boundary for `1280x720` frame capture, normalized tap, drag/swipe, scroll zoom-out, and key escape.
   - `AutoFarmEngine`: Deterministic finite state machine with stuck-screen watchdog, diagnostic frame logging, economy execution via the top-bar Builder Suggestion menu, matchmaking loop, ring troop drop, early battle surrender when remaining enemy loot plateaus, and `SessionStats` telemetry.

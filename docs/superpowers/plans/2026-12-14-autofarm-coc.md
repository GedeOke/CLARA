# AutoFarmCoc (.NET 10) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Build a testable `.NET 10` Windows CLI tool for unattended Clash of Clans resource farming, wall dumping, and auto-building upgrades on Google Play Games PC.

**Architecture:** A layered `.NET 10` solution separating `AutoFarmCoc.Core` (configuration, humanizer, session scheduler, economy planner, loot evaluator, OpenCvSharp4 template/digit OCR engine, Win32 Google Play Games PC driver, global F10 kill-switch, and FSM orchestrator) from `AutoFarmCoc.Cli` (`Spectre.Console` subcommands) and `AutoFarmCoc.Tests` (`xUnit` behavioral and OpenCV vision suite).

**Tech Stack:** `.NET 10` (`C# 13`), `OpenCvSharp4`, `OpenCvSharp4.runtime.win`, `Spectre.Console`, `xUnit`, Win32 P/Invoke (`user32.dll`, `gdi32.dll`).

**Spec:** `docs/superpowers/specs/2026-12-14-autofarm-coc-design.md`

## Global Constraints

- Target framework: `net10.0` across Core, CLI, and Tests.
- Canonical internal vision frame resolution: `1280x720`.
- Commit format: `<Prefix>::<commit message>` using `[Add]::`, `[Update]::`, `[Hotfix]::`, or `[Delete]::`.
- Copy and comments: obey `antislop` R-02 (zero em dashes in any text or comment), `antislop-code` (no decorative separators, no obvious restatements, concise 1-2 line constraint notes only), and `antislop-copywriting` (no marketing buzzwords or fabricated metrics).
- Strict TDD: write failing xUnit tests first, verify failure, implement minimal passing code, verify green suite.

## Review Focus

1. OCR misread or blank ROI returning negative or zero resources must never trigger a wall dump or building upgrade that drains `MinimumReserveGold`.
2. When `ReserveBuilderForWalls` is true and `FreeBuilders == 1`, `EconomyPlanner` must allow wall dumps when thresholds are exceeded but strictly block building upgrades so the last builder stays free.
3. Gaussian click jitter in `InputHumanizer` must always clamp coordinates inside the target rectangle bounds even at multi-sigma random draws.
4. `LootEvaluator` must stop nexting and return `AbortMaxNextReached` once `currentNextCount >= MaxNextCount` so a bad OCR crop cannot drain all village Gold infinitely.
5. `AutoFarmEngine` watchdog must recover from repeated `Unknown` screens by sending `Escape`, saving a diagnostic capture, and avoiding infinite tight-loop CPU spin.

---

### Task 1: Solution Scaffold and Configuration Models

**Files:**
- Create: `AutoFarmCoc.sln`
- Create: `src/AutoFarmCoc.Core/AutoFarmCoc.Core.csproj`
- Create: `src/AutoFarmCoc.Cli/AutoFarmCoc.Cli.csproj`
- Create: `tests/AutoFarmCoc.Tests/AutoFarmCoc.Tests.csproj`
- Create: `src/AutoFarmCoc.Core/Config/BotConfig.cs`
- Create: `config/appsettings.json`
- Test: `tests/AutoFarmCoc.Tests/Config/BotConfigTests.cs`

**Interfaces:**
- Produces: `BotConfig`, `LootFilterConfig`, `EconomyConfig`, `CombatConfig`, `SessionConfig`, `RoiLayoutConfig`, `BotConfigLoader.LoadOrCreateDefault(string path)`

- [ ] **Step 1: Scaffold solution and projects, then write failing `BotConfigTests` covering default loading, JSON deserialization, and invalid threshold validation.**
- [ ] **Step 2: Run `dotnet test` and confirm RED compilation/test failure.**
- [ ] **Step 3: Implement `BotConfig` records, validation, `BotConfigLoader`, and `config/appsettings.json`.**
- [ ] **Step 4: Run `dotnet test` and confirm GREEN.**
- [ ] **Step 5: Commit `[Add]::scaffold .NET 10 solution and configuration loader`.**

### Task 2: Input Humanizer and Session Break Scheduler

**Files:**
- Create: `src/AutoFarmCoc.Core/Primitives/Geometry.cs`
- Create: `src/AutoFarmCoc.Core/Humanizer/InputHumanizer.cs`
- Create: `src/AutoFarmCoc.Core/Scheduling/SessionScheduler.cs`
- Test: `tests/AutoFarmCoc.Tests/Humanizer/InputHumanizerTests.cs`
- Test: `tests/AutoFarmCoc.Tests/Scheduling/SessionSchedulerTests.cs`

**Interfaces:**
- Consumes: `SessionConfig`
- Produces: `Point2D`, `Rect2D`, `InputHumanizer.JitterInside(Rect2D bounds)`, `InputHumanizer.GenerateIsometricRingPoints(int count)`, `SessionScheduler`

- [ ] **Step 1: Write failing tests for clamped Gaussian jitter, isometric diamond perimeter points avoiding HUD zones, and randomized active-to-break transitions.**
- [ ] **Step 2: Run `dotnet test` and confirm RED.**
- [ ] **Step 3: Implement `Geometry`, `InputHumanizer`, and `SessionScheduler`.**
- [ ] **Step 4: Run `dotnet test` and confirm GREEN.**
- [ ] **Step 5: Commit `[Add]::input humanizer and anti-detect session break scheduler`.**

### Task 3: Economy Planner (Wall Dump + Builder Reserve) and Loot Evaluator

**Files:**
- Create: `src/AutoFarmCoc.Core/Economy/VillageResources.cs`
- Create: `src/AutoFarmCoc.Core/Economy/EconomyPlanner.cs`
- Create: `src/AutoFarmCoc.Core/Matchmaking/LootEvaluator.cs`
- Test: `tests/AutoFarmCoc.Tests/Economy/EconomyPlannerTests.cs`
- Test: `tests/AutoFarmCoc.Tests/Matchmaking/LootEvaluatorTests.cs`

**Interfaces:**
- Consumes: `EconomyConfig`, `LootFilterConfig`
- Produces: `VillageResources`, `EnemyLoot`, `EconomyDecision`, `EconomyPlanner.Decide(VillageResources, EconomyConfig)`, `MatchDecision`, `LootEvaluator.Evaluate(EnemyLoot, int nextCount, LootFilterConfig)`

- [ ] **Step 1: Write failing tests covering wall builder reservation (`FreeBuilders == 1` vs `>= 2`), `MinimumReserveGold` protection, storage-full pause when `FreeBuilders == 0`, and `Any` vs `GoldAndElixir` loot filter modes plus `MaxNextCount` abort.**
- [ ] **Step 2: Run `dotnet test` and confirm RED.**
- [ ] **Step 3: Implement `VillageResources`, `EconomyPlanner`, and `LootEvaluator`.**
- [ ] **Step 4: Run `dotnet test` and confirm GREEN.**
- [ ] **Step 5: Commit `[Add]::economy builder reserve planner and matchmaking loot evaluator`.**

### Task 4: OpenCV Template Matcher, CoC Digit OCR, and Screen Detector

**Files:**
- Create: `src/AutoFarmCoc.Core/Vision/TemplateMatcher.cs`
- Create: `src/AutoFarmCoc.Core/Vision/CocDigitReader.cs`
- Create: `src/AutoFarmCoc.Core/Vision/ScreenDetector.cs`
- Test: `tests/AutoFarmCoc.Tests/Vision/TemplateMatcherTests.cs`
- Test: `tests/AutoFarmCoc.Tests/Vision/CocDigitReaderTests.cs`
- Test: `tests/AutoFarmCoc.Tests/Vision/ScreenDetectorTests.cs`

**Interfaces:**
- Consumes: `Rect2D`, `RoiLayoutConfig`, `OpenCvSharp.Mat`
- Produces: `TemplateMatchResult`, `TemplateMatcher`, `CocDigitReader.ReadNumber(Mat roi)`, `CocDigitReader.ReadBuilderCounter(Mat roi)`, `GameScreen`, `ScreenDetector`

- [ ] **Step 1: Write failing tests using synthetic OpenCV `Mat` frames for single/multi-match NMS, white-outlined resource number OCR (`"742 500"`, `"1 250 000"`, `"6450"`), builder counter parsing (`"2/5"`), and template-driven screen classification.**
- [ ] **Step 2: Run `dotnet test` and confirm RED.**
- [ ] **Step 3: Implement `TemplateMatcher`, `CocDigitReader` (with custom PNG digit loader + built-in normalized glyph bank), and `ScreenDetector`.**
- [ ] **Step 4: Run `dotnet test` and confirm GREEN.**
- [ ] **Step 5: Commit `[Add]::OpenCV template matcher, CoC digit OCR, and screen detector`.**

### Task 5: Device Driver Contract and Finite State Machine Engine

**Files:**
- Create: `src/AutoFarmCoc.Core/Drivers/IDeviceDriver.cs`
- Create: `src/AutoFarmCoc.Core/Automation/SessionStats.cs`
- Create: `src/AutoFarmCoc.Core/Automation/AutoFarmEngine.cs`
- Test: `tests/AutoFarmCoc.Tests/Automation/AutoFarmEngineTests.cs`

**Interfaces:**
- Consumes: `BotConfig`, `InputHumanizer`, `SessionScheduler`, `EconomyPlanner`, `LootEvaluator`, `CocDigitReader`, `ScreenDetector`
- Produces: `IDeviceDriver`, `SessionStats`, `EngineStepOutcome`, `AutoFarmEngine.RunStepAsync(CancellationToken)`

- [ ] **Step 1: Write failing end-to-end FSM tests with a scripted `FakeDeviceDriver` covering popup recovery, home village wall dump + building upgrade, skipping poor-loot base via `Next`, attacking rich base with collector-ring drops + early loot-stall surrender, and unknown-screen watchdog recovery.**
- [ ] **Step 2: Run `dotnet test` and confirm RED.**
- [ ] **Step 3: Implement `IDeviceDriver`, `SessionStats`, and `AutoFarmEngine`.**
- [ ] **Step 4: Run `dotnet test` and confirm GREEN.**
- [ ] **Step 5: Commit `[Add]::AFK finite state machine orchestrator and combat ring deployer`.**

### Task 6: Win32 Google Play Games PC Driver, F10 Kill-Switch, CLI, and Documentation

**Files:**
- Create: `src/AutoFarmCoc.Core/Drivers/Win32Native.cs`
- Create: `src/AutoFarmCoc.Core/Drivers/Win32GpgDriver.cs`
- Create: `src/AutoFarmCoc.Core/Drivers/Win32HotkeyMonitor.cs`
- Create: `src/AutoFarmCoc.Core/Drivers/SimulatedDeviceDriver.cs`
- Create: `src/AutoFarmCoc.Cli/Program.cs`
- Create: `README.md`
- Test: `tests/AutoFarmCoc.Tests/Drivers/CoordinateMapperTests.cs`

**Interfaces:**
- Consumes: `IDeviceDriver`, `AutoFarmEngine`, `BotConfigLoader`
- Produces: `Win32GpgDriver`, `CoordinateMapper`, `Win32HotkeyMonitor`, `SimulatedDeviceDriver`, CLI commands (`run`, `capture`, `calibrate`, `test-ocr`, `simulate`)

- [ ] **Step 1: Write failing tests for `CoordinateMapper` scaling `1280x720` normalized points to arbitrary Google Play Games PC client rectangles and clamping edge coordinates.**
- [ ] **Step 2: Run `dotnet test` and confirm RED.**
- [ ] **Step 3: Implement `CoordinateMapper`, `Win32Native`, `Win32GpgDriver`, `Win32HotkeyMonitor` (`F10`), `SimulatedDeviceDriver`, `Spectre.Console` CLI commands, and `README.md`.**
- [ ] **Step 4: Run `dotnet build`, `dotnet test`, and CLI smoke runs (`--help`, `simulate --steps 12`, `calibrate check`).**
- [ ] **Step 5: Commit `[Add]::Win32 Google Play Games driver, F10 kill-switch, Spectre CLI, and README`.**

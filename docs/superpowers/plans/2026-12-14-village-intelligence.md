# Village intelligence implementation plan

> For agentic workers use executing-plans inline.

**Goal** Compare a wall purchase with saving for a building, then audit the forecast.
**Architecture** Keep pure scheduling in Clara.Core/Planning and commands in Clara.Cli. Use SQLite for local evidence and OpenCV for offline crops.
**Stack** .NET 10, Spectre.Console.Cli, xUnit.

Use the [design and fixtures](../specs/2026-12-14-clara-village-intelligence-design.md). Run dotnet test Clara.sln and dotnet build Clara.sln after each step. Commit only after checking the corresponding CLI against a local fixture.

- [x] Add PlannerTests for the four-hour gap, uncertainty and reserve boundaries. Implement scenario validation and scheduling, then expose plan.
- [x] Add history tests for reopening, revisions, isolation and schema recovery. Implement the SQLite repository, history and explain.
- [x] Add public-format export and crop tests. Implement atomic intake, conflict resolution and inspect.
- [x] Add outcome tests for alignment, exclusion and history cutoffs. Implement evaluation, document examples and verify simulator compatibility.

Ruling: use additive minor releases per README because the original configuration and commands remain compatible. CLARA 2.0 is the design name.

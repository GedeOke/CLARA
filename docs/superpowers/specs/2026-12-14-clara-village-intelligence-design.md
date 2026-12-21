# CLARA 2.0 proposal | Village intelligence

Design dated 2026-12-14 against v1.4.1. All commands, types and outcomes below are proposed. The worked numbers are synthetic. The existing CLI and configuration stay compatible. The roadmap name does not trigger a major release. Apply the [repository versioning rules](../../../README.md#versioning-and-release-workflow) when shipping.

## The question Clara should answer

"If I spend gold now, when can I start my next building upgrade?"

Clara should compare two feasible schedules, identify the constraint that changes the answer and show which observation would change its advice. A later village snapshot should let the player check what actually happened. Start with one Home Village, one target building and one optional wall purchase per comparison. Keep separate histories per village.

### Worked decision

At 12:00 UTC a player reports 9M gold, a 12M cap, one available builder and a 1M reserve. The selected building costs 8M, takes 6h and has no unmet prerequisites. A wall costs 2M and releases its builder immediately. Assume no other spending, bonuses or builder reservations. The player supplies a hypothetical net inflow of 0.5M gold/hour before purchases.

| Choice | Gold before building | Earliest start | Finish | Gold just after start |
| --- | ---: | --- | --- | ---: |
| Save | 9M | 12:00 | 18:00 | 1M |
| Buy wall first | 7M | 16:00 | 22:00 | 1M |

The wall delays the building by four hours. If the builder needed for the building is unavailable until 17:00 while a separate builder reserved for walls is free now, both schedules finish at 23:00. Save leaves 6.5M at completion and buying the wall leaves 4.5M. Both meet the time goal. If the player wants the wall without delaying the building, this is the opportunity. With no reliable income estimate, report the 2M gap and leave the second start time unknown. With zero income, the second option is unreachable under these assumptions.

## Why the existing numbers need qualification

| Evidence in v1.4.1 | Consequence for the new design |
| --- | --- |
| [CocDigitReader.ReadNumber](../../../src/Clara.Core/Vision/CocDigitReader.cs) returns zero for an empty or invalid read. | A verified zero and a missing value need distinct representations. |
| [AutoFarmEngine](../../../src/Clara.Core/Automation/AutoFarmEngine.cs) credits a zero remaining balance on summary if a raid has not already been credited. It increments wall count after a confirmation tap. | Existing counters alone cannot establish earnings or completed work. |
| [LootEvaluator](../../../src/Clara.Core/Matchmaking/LootEvaluator.cs) can select for Dark Elixir while combat progress uses Gold plus Elixir. | Store the goal and currency with each comparison and measure that same goal later. |
| [EconomyPlanner](../../../src/Clara.Core/Economy/EconomyPlanner.cs) compares current balances to reserves before the purchase. | Check the actual post-purchase balance for the selected currency. A missing cost blocks that option. |

Regular and Ranked have [different limits](https://support.supercell.com/clash-of-clans/en/articles/battle-vs-ranked-battle-whats-the-difference.html). [Bonus rules](https://supercell.com/en/games/clashofclans/blog/release-notes/the-clash-of-titans-update-is-rolling-out/) can change earnings independently of visible loot. Keep mode, base earnings, bonuses and spending separate where known. Never infer them from a balance difference alone.

## Approaches

1. Extend the live state machine. This reuses session state but makes historical corrections depend on transient screens and device access.
2. **Recommended here.** Add a local planner with immutable inputs and replay inside the existing .NET solution. It works with a manually entered scenario immediately and can accept richer evidence later. Its cost is maintaining a local schema and explicit rules.
3. Start with a vision model and conversational assistant. This adds model packaging and evaluation before a trustworthy baseline exists. Revisit when a measured error justifies it.

The planner runs offline and only advises. It cannot issue inputs, change settings, or start the existing automation loop. No account credentials, network services, background clipboard reads or automatic model training. [Supercell prohibits gameplay bots](https://supercell.com/en/safe-and-fair-play/). Existing automation remains outside this proposal.

## Boundaries and data flow

Keep the current projects. Group new code by responsibility inside Clara.Core. Clara.Cli owns command parsing, dependency wiring and presentation. The domain accepts immutable records and an explicit UTC time. It has no dependency on SQLite, OpenCV, Win32, IDeviceDriver or AutoFarmEngine.

```mermaid
flowchart LR
    Manual[Manual scenario] --> Intake
    Export[Village export] --> Intake
    Image[Saved screenshot] --> Vision
    Vision --> Intake
    Intake --> Ledger[(Local evidence)]
    Ledger --> Resolve[Resolve snapshot]
    Resolve --> Plan[Compare schedules]
    Rules[Versioned rules and goal] --> Plan
    Plan --> Report[CLI explanation]
    Plan --> History[(Saved forecasts)]
    History --> Audit[Compare with later evidence]
    Ledger --> Audit
    Audit --> Report
```

| Boundary | Input and output | Failure behavior |
| --- | --- | --- |
| Intake | Parse one explicit file or manual scenario into typed observations with source, unit, village ID, effective UTC, import UTC and content hash. | Reject malformed units, negative balances, impossible builder counts and mismatched villages before writing. |
| Vision | Read a saved image into field candidates with crop, reader version and raw score. | Preserve missing digits and ambiguous matches as unknown. A template score is not a probability. |
| Resolve | Resolve one village at a specified time into a snapshot plus field evidence IDs. | Distinguish missing, conflicting, expired and verified values. Return the smallest missing input that can change the result. |
| Plan | Compare a baseline with a requested variation using the same snapshot, horizon, goal and rule revision. | Return feasible, blocked, beyond horizon or insufficient evidence for each option. Include the binding constraint. |
| Audit | Join saved predictions to confirmed observations by village, target identity and target level. | Exclude ambiguous matches. Flag changed assumptions separately from prediction errors. |

### Evidence and corrections

- Accept a manual scenario first. Require explicit balances, cap, reserve, eligible builder availability, target identity, level, costs, duration and prerequisite status. A rate is optional. Require the wall price and eligibility only for the alternative. Mark hypothetical inputs separately from observed facts.
- Treat game export support as an adapter. [Clash Ledger](https://github.com/chitti-a7r4/coc-tracker) demonstrates the import pattern. Verify actual fields against a redacted user export before enabling a schema. Unknown versions produce a compatibility report. Missing live balances stay missing. Import time cannot stand in for an unknown observation time.
- Use the newest effective observation at or before the requested time. An explicit correction supersedes only its referenced field. Equal-time disagreements remain unresolved until confirmed. Keep inferred timers separate from observed completions. Reimporting an old file cannot restart timers.
- For the first release, require manual confirmation of volatile balances and builder availability at the scenario time. Label older snapshots as historical. A screenshot can propose a value but cannot silently overwrite a confirmed one. Never combine unrelated snapshots into a current balance.
- Keep raw observations immutable. A correction creates a new revision, identifies affected forecasts by input ID and enables a fresh comparison. Preserve the original answer and explain the difference.

## Manual scenario contract

The first CLI fixture uses whole currency units, seconds and UTC timestamps. The builder list contains remaining busy time at the scenario instant. A reserved builder may perform wall work only. A null income means unknown. A zero prerequisite wait means explicitly ready.

```json
{
  "schema": 1,
  "villageId": "demo",
  "asOfUtc": "2026-12-14T12:00:00Z",
  "currency": "Gold",
  "balance": 9000000,
  "capacity": 12000000,
  "reserve": 1000000,
  "incomePerHour": 500000,
  "builders": [{ "busySeconds": 0, "wallsOnly": false }],
  "target": {
    "id": "building-1",
    "level": 2,
    "cost": 8000000,
    "durationSeconds": 21600,
    "prerequisiteWaitSeconds": 0
  },
  "wall": { "eligible": true, "cost": 2000000 }
}
```

For the second fixture replace the builder list with one free wall-only builder and one general builder busy for 18,000 seconds. The manual scenario is a simulation and cannot update village facts. Reject unsupported schema versions, invalid types and duplicate keys with a field-specific error. Missing facts yield a partial comparison.

## Scheduling rules

Use integer currency units and UTC seconds. Express income as a rational amount per hour. Round waiting time up to a whole second and credit only whole units, carrying fractional progress until the cap. Discard overflow at capacity. Use checked arithmetic.

1. Validate costs, reserve, cap, rules and eligible builder pool. If cost plus reserve exceeds capacity, show the capacity shortfall. Respect the configured wall builder reservation for buildings. Reject a wall purchase without a free eligible builder or if it breaches the reserve.
2. Apply the optional purchase at the scenario start. Advance to the latest of resource readiness, prerequisite completion and eligible builder availability. At a shared timestamp credit income, release completed jobs, then debit the purchase once. Builder availability and income accrue concurrently.
3. Check the post-spend reserve again. Use the supplied duration to calculate finish. The horizon limits finish time, inclusive, and defaults to seven days from the scenario time. A start on day six with a finish on day eight is beyond that horizon. Keep both timestamps visible. Distinguish an unknown prerequisite date from a known date outside the horizon.
4. Rank feasible choices by earliest target completion, then highest remaining target currency at that shared finish instant, including capped income during construction. Equal finish and balance constitute a tie. Use stable option ID only for display order. If one option lacks required evidence, show both statuses and withhold a winner. A blocked option cannot win. When neither option is feasible, show what would unlock each one.
5. Explain the difference in plain language with input IDs, assumption changes and the break-even condition. For uncertain income, run user-supplied low and high cases independently. If the winner changes, show both cases without claiming a universal winner.

### Learning from outcomes

Once history is enabled, store each forecast before observing the result. Ask the player to identify the option followed and record the actual start in UTC, or accept an explicit start event from a validated export for the same upgrade instance. Require a confirmed option and exact observed start to score start-time error. A changed plan, ambiguous identity or inferred start stays unscored. A later snapshot showing a finished upgrade provides an upper bound unless the completion timestamp is known. Report a time interval if the last unfinished observation is also available. Never score a predicted timer as its own outcome.

Start with player-entered rates. Later, suggest a median rate from confirmed comparable intervals with known spending and rewards, excluding capped periods and incomplete records. Use only evidence available at prediction time. Compare against the existing rate on later sessions using median absolute start-time error, matched sample count and coverage. Show the player both results before changing defaults. No automatic promotion.

## Persistence and recovery

Use one SQLite database under `%LOCALAPPDATA%\CLARA\`, outside the [in-place installer](../../../src/Clara.Core/Updating/InPlaceReleaseInstaller.cs) directory. Keep database access behind a repository interface. Store balances as signed 64-bit integers and UTC times as Unix seconds.

| Record | Identity and replay data |
| --- | --- |
| Import | Unique village ID, source kind and canonical payload hash including effective time. Store parser revision and import time separately. |
| Observation | ID, import ID, entity, field, value, unit, status, provenance and optional superseded ID. |
| Forecast | ID, village, scenario time, ordered evidence IDs, frozen assumptions, rules, engine version, alternatives, constraints and result. |
| Outcome | Forecast ID, confirmed option ID, upgrade instance, observed event or interval, supporting evidence IDs and exclusion reason if unscored. |

Commit each import and its observations atomically. Replay uses frozen inputs and the matching engine revision. If unavailable, show the saved answer and label any new calculation as a comparison. Back up before migration, roll back failures and open newer schemas read-only. A locked or corrupt database must leave existing CLI commands usable. Keep screenshots opt-in and raw exports out of logs. Support deletion of a village and its dependent records in one transaction.

## Delivery and acceptance

| Increment | Proposed entry point | Required evidence before shipping |
| --- | --- | --- |
| Offline comparison (stateless, no database) | `clara plan --scenario case.json` | Reproduce the worked case, zero income, missing income, capacity failure, builder reservation and simultaneous events without starting a device driver. |
| History (persistence begins here, earlier runs cannot be scored) | `clara history --village ID` and `clara explain --forecast ID` | Duplicate import, out-of-order import, correction, migration failure and two villages with identical building IDs preserve the expected history. |
| Export and vision | `clara import --file village.json` and `clara inspect --image village.png` | Redacted fixtures cover supported and unknown formats. Blank crops, verified zero, partial digits and conflicting readings stay distinct. |
| Evaluation | `clara evaluate --village ID` | Replay across restarts yields identical decisions for fixed inputs. Future evidence cannot change a historical forecast. Report accuracy alongside abstentions and sample size. |

Add xUnit cases under Clara.Tests. Keep the existing simulator and CLI regression suite green. Split visual evaluation by capture session and game version to prevent adjacent frames leaking across training and evaluation. Block promotion on any reserve violation, cross-village contamination or incorrect confirmed zero in the regression fixtures.

The first milestone ends when a player can reproduce the four-hour difference, see why it occurred and change one assumption to test a different outcome. Desktop UI, model choice and multi-step optimization can follow measured demand. The builder may choose concrete serializers, SQLite bindings and test helpers within these boundaries.

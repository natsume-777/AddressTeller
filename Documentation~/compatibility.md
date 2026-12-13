[日本語](./compatibility.ja.md)

# Compatibility Policy

## Scope and Effective Date

While the version is `0.x`, breaking changes may land in a minor release. Each one is called out with **BREAKING** in [CHANGELOG.md](../CHANGELOG.md). From `1.0.0` onward, this document is the contract: breaking changes are limited to major releases, and are preceded by at least one release marking the affected API `[Obsolete]` (see [Deprecation Process](#deprecation-process-10)).

This document is enumerative, not descriptive: only what is explicitly listed below is covered by SemVer guarantees. Anything not listed — including behavior that happens to be stable today — can change in a minor or patch release without notice. See [What Is Not Covered](#what-is-not-covered).

SemVer is applied as follows once this policy takes effect (`1.0.0`+):

- **major** — a breaking change to anything listed under [What Is Covered](#what-is-covered)
- **minor** — backward-compatible additions (new types, members, enum values appended at the end, new CLI flags, new optional settings fields with safe defaults, etc.)
- **patch** — bug fixes that do not change any of the contracts below

## What Is Covered

### 1. Public C# API

Covered assemblies: `AddressTeller.Core` (namespace `AddressTeller`; the rule-inspection helper `AddressTeller.Testing.RuleInspector` also lives in this assembly) and `AddressTeller.Editor` (namespace `AddressTeller.Editor`). The public/protected surface of these two assemblies is the contract.

The source of truth is the approval test baseline: `Tests/Editor/PublicApiApproval/PublicAPI.AddressTeller.Core.approved.txt` and `PublicAPI.AddressTeller.Editor.approved.txt`. A change to these files that isn't a pure addition must be checked against the breaking/non-breaking lists below to classify it — the approval baseline is a mechanical detection signal, not the classification itself (for example, adding an optional parameter with a default value rewrites an existing line in the approved file, yet is listed as non-breaking below). The approval test (`PublicApiApprovalTests`) fails on any unapproved surface change, so the diff of these two files at release time is the starting point for that classification, not the verdict.

**Breaking** (major):
- Removing a public/protected type or member
- Renaming a public/protected type or member
- Changing a method/property signature (parameter types, parameter order, return type, adding a required parameter)
- Narrowing visibility (e.g. `public` → `internal`, removing a `protected` member from an inheritable class)
- Changing a type's namespace or the assembly it lives in
- Sealing a previously unsealed public class, or otherwise removing an extension point
- Changing the type of a public/protected field or event, including widening it to a less specific type

**Non-breaking** (minor):
- Adding a new public/protected type or member
- Adding an optional parameter with a default value to an existing method (does not change the signature seen by existing call sites)
- Widening a parameter type to a more general one without changing overload resolution for existing callers
- Adding a new method to a rule-builder interface (`IAddressRuleBuilder`, `IAddressRuleGroupBuilder`, `ILabelRuleBuilder`). These interfaces are only ever implemented internally (by `AddressRuleBuilderImpl`) and are meant to be consumed, not implemented, by rule authors — the usual breaking-interface-change concern (adding a member breaks every implementer) does not apply to them.

### 2. `-executeMethod` Entry Points

These are invoked by fully-qualified name from the command line, so the compiler cannot catch a rename — the break only surfaces when CI actually runs. They are covered independently of the general public-API rule above, and a rename is breaking even though it would already be caught by the public API approval test.

- `AddressTeller.Editor.AddressTellerMenu.ApplyAllCLI`
- `AddressTeller.Editor.AddressTellerMenu.ApplyWithValidateCLI`
- `AddressTeller.Editor.AddressTellerMenu.CheckCLI`
- `AddressTeller.Editor.AddressTellerMenu.ClearCLI`

### 3. Command-Line Arguments

Parsed by `AddressTellerCliArgs.TryParse` (source of truth: `Editor/EntryPoints/AddressTellerCliArgs.cs`).

| Flag | Value(s) | Default if omitted |
|---|---|---|
| `-addressTellerReport <path>` | any file path | report not written |
| `-addressTellerReportFormat <format>` | `json`, `junit` | inferred from `-addressTellerReport`'s extension (`.xml` → `junit`, otherwise `json`); unset if no report path is given either |
| `-addressTellerDisableRules <names>` | comma-separated rule class full names | empty (no additional exclusions) |
| `-addressTellerConfirmClear` | presence-only flag (no value) | absent (treated as intentional refusal by `ClearCLI`) |
| `-addressTellerClearScope <scope>` | `all`, `managed` | `managed` |
| `-addressTellerFailOnUnmatched` | presence-only flag (no value) | absent (`CheckCLI` does not treat unmatched assets as a failure; the other entry points ignore the flag) |

`managed` targets the groups AddressTeller owns; see [Design Decisions: Deletions Are Determined by Per-Asset Ownership](design-decisions.md#deletions-are-determined-by-per-asset-ownership) for the current definition of ownership. This document freezes the flag's name and vocabulary, not that definition — a change to what counts as owned is called out in CHANGELOG.md but does not change this section.

An argument not starting with `-addressTeller` is ignored — Unity itself passes many arguments unrelated to this package. An argument that does start with `-addressTeller` but does not match one of the flags above is a parse error (exit code 3): this catches a typo'd flag name (e.g. `-addressTellerRepot`) that would otherwise silently do nothing while looking like it succeeded.

**Non-breaking**: adding a new flag; adding a new accepted value to an existing flag's vocabulary (e.g. a third `-addressTellerClearScope` value).

**Breaking**: renaming a flag; removing a value from a flag's vocabulary; changing what a flag defaults to when omitted; changing whether an unrecognized `-addressTeller`-prefixed argument is treated as an error.

### 4. Exit Codes

From `Documentation~/operations.md`.

`CheckCLI` (read-only; never writes):

| Exit code | Meaning |
|---|---|
| 0 | No drift, no issues |
| 1 | Drift detected (changes present, no Validation errors) |
| 2 | Validation errors present, or (only with `-addressTellerFailOnUnmatched`) at least one asset under a folder a rule declares gets no address or label from any rule |
| 3 | Environment error (`AddressableAssetSettings` missing, invalid arguments, an unknown rule class name in `-addressTellerDisableRules`, report write failure, a settings load failure, or an unexpected exception) |

`ApplyAllCLI` / `ApplyWithValidateCLI` (writes on success; exit code does not depend on whether there was drift):

| Exit code | Meaning |
|---|---|
| 0 | Applied successfully, regardless of whether there was drift |
| 2 | Validation errors present |
| 3 | Environment error (`AddressableAssetSettings` missing, invalid arguments, an unknown rule class name in `-addressTellerDisableRules`, report write failure, a settings load failure, or an unexpected exception) |

These two methods never return 1: a completed Apply is not a failure just because it changed something. Use `CheckCLI` to detect drift without applying.

`ClearCLI`:

| Exit code | Meaning |
|---|---|
| 0 | Clear completed |
| 2 | The same asset has an entry in two or more Addressables groups at once (`ValidationStatus.DuplicateAssetEntry`); aborted before saving the pre-clear snapshot |
| 3 | Environment error (`AddressableAssetSettings` missing, invalid arguments, a rule configuration error that makes `ownedGroups` untrustworthy for `scope=managed`, snapshot save failure, a settings load failure, or an unexpected exception) |
| 4 | Rejected because `-addressTellerConfirmClear` was not specified |

Every `-executeMethod` entry point above (including `CheckCLI`) catches any exception that reaches it without being handled by one of the branches listed in its own table, logs it, and exits with code 3 rather than letting the Editor process exit with an unhandled-exception code that would be indistinguishable from drift (exit code 1). In practice this should be rare: known failure modes (like the same asset having an entry in two or more Addressables groups at once — `ValidationStatus.DuplicateAssetEntry`, see [Enums](#enums)) are detected and reported as ordinary results before any exception would be thrown.

Adding a **new** exit code value (for either CLI family) is treated as a **major** change, not minor, even though CI scripts that only check specific known codes wouldn't necessarily break. This is because CI scripts commonly branch with an equality check per known code and treat "anything else" as an unexpected failure category (e.g. `case 0/1/2/3: ... ; default: fail the build`); introducing a new code changes what "anything else" catches even if no existing branch's meaning changes.

### 5. Report Output (JSON / JUnit XML)

Produced by the internal `AddressTellerReportBuilder` (named here only to point at where the logic lives — it is not itself part of the public API; see [What Is Not Covered](#what-is-not-covered)) and written to disk by the public `AddressTellerReportWriter`, from the public `AddressTellerReport` type (`Editor/Application/Reporting/AddressTellerReport.cs`). Serialized with `JsonUtility`, which uses field names verbatim (no camelCase conversion) — the JSON keys below are exactly the C# field names.

**JSON keys** (nesting shown by indentation):

```
Summary
  Added, Removed, Changed, Issues, ExitCode         (all System.Int32)
Drift[]
  Guid, Path, ChangeType                            (System.String)
  Before / After
    Address, GroupName                              (System.String)
    Labels[]                                        (System.String)
Issues[]
  Path, Status, Message                             (System.String)
  Blocking, Ok                                      (System.Boolean)
Unmatched[]                                         (System.String; asset paths, Ordinal order)
Overlaps[]
  OverriddenRule, OverridingRule                      (System.String; rule class names)
  Count                                               (System.Int32)
  ExamplePaths[]                                      (System.String; at most 3 asset paths, Ordinal order)
  Declared                                            (System.Boolean)
BundleDistribution                                  (always present; see note below)
  Bundles[]
    GroupName, Mode, SplitKey                        (System.String)
    AssetCount                                        (System.Int32)
  TotalLogicalBundleCount, UnknownGroupCount          (System.Int32)
  Disclaimer                                          (System.String)
SchemaVersion                                         (System.Int32)
```

**`Unmatched[]`**: the paths of assets under a folder some rule declares (`AddressRuleEntry.DeclaredFolders`, at any depth, ignoring letter case) that no rule gave an address or a label. A folder declared with `Match.InFolder(path, recursive: false)` counts only its direct children. Folder assets, assets for which a rule threw, and assets matched only by a label-only rule are not listed; rules that declare no folder (a raw lambda `Where`) contribute nothing. A folder declared only by the fixed prefix of `Match.Glob`, or only inside `Not()`, is checked for existence but is not a scope. It is report-only and does not affect `Summary.ExitCode`, except that `CheckCLI -addressTellerFailOnUnmatched` makes a non-empty list exit with code 2. Adding this key did not change `SchemaVersion` (a new optional key).

**`Overlaps[]`**: one entry per pair of rule classes whose addresses overlap in the examined assets — both matched an asset, both produced an address, and `OverridingRule` won on `Order` over `OverriddenRule` (names are the `AddressRuleBase` subclasses' type names), sorted by `OverriddenRule` then `OverridingRule` (Ordinal) then `Declared` (false first). `Count` is the number of assets; `ExamplePaths` holds the smallest of them in Ordinal order; `Declared` is true when the overridden rule declared the override with `OverriddenBy<TRule>()`. A pair appears twice (once per value of `Declared`) when only some of the overridden class's `Group()` chains declared it. A tie, an asset whose write is blocked by a rule error, and label-only rules are not counted. The list is built whether or not `_strictRuleOverlaps` is on and never affects `Summary.ExitCode`; with `_strictRuleOverlaps` on, an undeclared overlap is also an `Issues[]` entry with `Status` `"UndeclaredRuleOverlap"`, and that entry is what can fail a run. `ApplyAllCLI` leaves that `Issues[]` entry out (it does not validate) but keeps `Overlaps[]`. JUnit output has no separate testcase for overlaps; the `UndeclaredRuleOverlap` status is an ordinary Validation testcase. Adding this key did not change `SchemaVersion` (a new optional key).

**`Summary.Issues`**: the total count of entries in `Issues[]`, including report-only notices (e.g. `DuplicateAddress`) that do not affect `Summary.ExitCode`. A non-zero `Summary.Issues` does not by itself mean the run failed — check `Summary.ExitCode` for that.

**`BundleDistribution`**: this key is always present in the JSON output, never omitted and never JSON `null` — `JsonUtility` has no way to represent a null reference for a non-`UnityEngine.Object` `[Serializable]` class, so a null `BundleDistribution` is serialized as an object with every field at its C# default (`Bundles: []`, `TotalLogicalBundleCount: 0`, `UnknownGroupCount: 0`, `Disclaimer: ""`) instead of being omitted or written as `null`. This all-defaults shape appears when the report is built from a dry-run whose `After` is null, when no `AddressableAssetSettings` was supplied, or when the bundle-distribution calculation itself throws (caught internally and logged as a warning). Consumers should treat that combination — all-zero counts, an empty `Bundles[]`, and an empty `Disclaimer` — as "not calculated," not as "zero bundles produced."

**Value vocabulary**:

- `ChangeType`: fixed strings `"Added"`, `"Removed"`, `"Changed"`.
- `Status`: the name of a `ValidationStatus` member (e.g. `"ConflictingAddress"`). See [Enums](#enums) for how this list can grow.
- `Blocking` (inside `Issues[]`): mirrors `ValidationResult.IsBlocking` for the issue the entry was built from — true when the issue should abort a write (Apply), false for a report-only notice (for example a `DuplicateAddress` entry that does not block Apply). This reflects Apply's own blocking criteria regardless of which entry point produced the report; `CheckCLI`'s exit code uses a different, broader criterion (`Ok` alone) since it has no write to abort — see [Enums](#enums) for the fixed relationship between `Ok` and `Blocking` per status.
- `Ok` (inside `Issues[]`): mirrors `ValidationResult.IsOk` for the issue the entry was built from — false when the issue is a problem; true for a status that is never a problem, and also true for a `DuplicateAddress` notice that involves no writable duplicate (it is `DuplicateAddress` *with* a writable duplicate — `HasWritableDuplicate` true — that has `Ok` false and `Blocking` false at the same time). Together with `Blocking`, this tells a consumer whether a given issue is counted toward exit code 2 by `CheckCLI` (which uses `!Ok`) or by the Apply CLIs (which use `Blocking` — see its own bullet above for the dry-run caveat that applies there). Neither field by itself reproduces the actual exit code: `CheckCLI`'s exit 1 also depends on `Drift[]`, and the real exit code for any run is `Summary.ExitCode`.
- `Mode` (inside `Bundles[]`): the name of a `BundleModeKind` member (`PackTogether`, `PackSeparately`, `PackTogetherByLabel`, `Unknown`).
- `SplitKey` (inside `Bundles[]`): for `PackTogether`, the fixed string `"all"`; for `Unknown`, the fixed string `"(unknown)"` (`BundleDistributionCalculator.UnknownSplitKey`); for `PackTogetherByLabel`, either the fixed string `"(no labels)"` (`BundleDistributionCalculator.NoLabelsSplitKey`) when the bundle's assets have no labels, or the asset's labels sorted (Ordinal) and joined with `|`; for `PackSeparately`, the asset identifier (not part of this fixed vocabulary).
- `Bundles[]` order: sorted by `GroupName` (Ordinal), then by `Mode`'s underlying numeric value (not a string comparison), then by `SplitKey` (Ordinal). Assigning a new `BundleModeKind` member a numeric value that falls between two existing members' values changes this ordering — see [Enums](#enums).

**`SchemaVersion`**: currently `1` (`AddressTellerReport.CurrentSchemaVersion`). Incremented whenever a shape change above would otherwise be silently backward-incompatible for a consumer parsing the JSON structurally (as opposed to just reading new optional fields). `AddressTellerReport.FromJson` rejects a `SchemaVersion` greater than the currently-supported value, returning `null` and logging a warning that includes only the offending version numbers, not the source file path. Only this rejection policy mirrors `AddressTellerSnapshotService.LoadFromFile`'s handling of snapshot files (see [Snapshot Files](#6-snapshot-files)) — unlike `LoadFromFile`, `FromJson` performs no other content validation and does not catch exceptions from the underlying `JsonUtility` call, so malformed JSON propagates as whatever exception `JsonUtility` throws, rather than being reported through a return value. A JSON payload that omits the `SchemaVersion` key entirely (e.g. a hand-edited file, or a report produced before this field existed) is read back with `SchemaVersion` equal to `AddressTellerReport.CurrentSchemaVersion`: `JsonUtility.FromJson` populates a freshly constructed instance and only overwrites fields present in the JSON, so a missing key leaves the field's initializer value in place rather than the type's zero-value default. There is currently no CLI path that calls `FromJson` to re-read a report file, but external tooling that parses these reports directly should apply the same "treat higher as unsupported" rule and should not rely on a missing key meaning "unknown version."

**JUnit XML** (`AddressTellerReportWriter.ToJUnitXml`):

- `<testsuite name="AddressTeller" tests="..." failures="...">` — the `name` attribute is frozen at `"AddressTeller"`.
- One `<testcase>` for drift as a whole: `name="drift"`, `classname="AddressTeller.Drift"`. Whether a non-empty `Drift[]` produces a nested `<failure>` on this testcase depends on the `treatDriftAsFailure` parameter the report was written with (see below) — `CheckCLI` writes with it `true` (drift is the thing being detected), `ApplyAllCLI` / `ApplyWithValidateCLI` write with it `false` (the apply already completed successfully, so its own drift is not a failure).
- One `<testcase>` per distinct `ValidationStatus` name present among the report's issues: `name="<StatusName>"` (e.g. `"ConflictingAddress"`), `classname="AddressTeller.Validation"`. Not affected by `treatDriftAsFailure`. This testcase always exists whenever the status is present, whether or not it also gets a nested `<failure>` — see the next bullet.
- Whether a Validation testcase's nested `<failure>` is present depends on the calling entry point's own exit-code criteria, not merely on whether the status's `ValidationResult`s are `IsOk=false`: `CheckCLI` attaches `<failure>` to any status with at least one `IsOk=false` result (matching its own exit code 2 criteria); `ApplyAllCLI` / `ApplyWithValidateCLI` attach `<failure>` only to a status that is a blocking issue for Apply (matching their own exit code 2 criteria) — a report-only `DuplicateAddress` notice never gets `<failure>` from these two, even when reported as `IsOk=false`, because it does not abort Apply. For issues that can be predicted from the dry-run, a CI job that only checks `failures="0"` tracks that entry point's actual exit code, not just the presence of any `IsOk=false` issue. This does not extend to a status that can only be produced by actually performing the write (for example `ValidationStatus.EntryRejectedByAddressables`, raised only from inside `ApplyAll`'s own entry-creation step, never from a dry-run `Predict`): `ApplyAllCLI` / `ApplyWithValidateCLI` build their report from the pre-Apply dry-run result, not from the execution result the exit code is actually based on, so such a status can affect the exit code without ever appearing in this JUnit output at all.
- `tests` / `failures` counts and the presence of a nested `<failure>` element follow standard JUnit consumer expectations (a `<testcase>` without `<failure>` passed; with `<failure>` it failed).
- When `Unmatched[]` is non-empty, one more `<testcase>`: `name="unmatched"`, `classname="AddressTeller.Unmatched"` (omitted when empty, so the testcase set is unchanged for a report without unmatched assets). It carries a nested `<failure>` listing the paths only when the report was written with `treatUnmatchedAsFailure` true, which only `CheckCLI -addressTellerFailOnUnmatched` does.
- `treatDriftAsFailure` (`AddressTellerReportWriter.ToJUnitXml` / `WriteToFile`, default `true`): which of the two behaviors above a given call produces. Which CLI entry point passes which value is covered above, not the parameter's default — a future entry point could reasonably need either.

**Consumer obligations**: ignore unknown JSON fields (do not fail on additions); check `SchemaVersion` against the highest version you were built to understand and treat higher as unsupported rather than guessing at the shape.

**Explicitly not covered**: the `Disclaimer` string's exact wording, and the JUnit `<failure>` element's `message` attribute / body text. Both are free-form and may be reworded at any time; do not assert on their content, only on their presence/absence. That said, `Disclaimer` is guaranteed non-empty whenever `BundleDistribution` was actually calculated (`AddressTellerReportBuilder` always assigns it a constant, non-empty string in that path) — an empty `Disclaimer` is one of the signals that the section falls into the "not calculated" all-defaults shape described above, even though the non-empty text itself carries no wording guarantee.

### 6. Snapshot Files

This is the JSON produced by serializing (`JsonUtility`) the `AddressTellerSnapshot` that `AddressTellerSnapshotService.Capture` assembles; the actual file write happens in `AddressTellerAutoSnapshotService`, `AddressTellerClearSnapshotService`, or the Save Snapshot menu item, not in `Capture` itself. Read back by `AddressTellerSnapshotService.LoadFromFile` (`Editor/Application/Snapshot/AddressTellerSnapshotService.cs`). Also `JsonUtility`-serialized, so the same verbatim-field-name rule applies.

**JSON keys**:

```
Entries[]
  Guid, Address, GroupName                (System.String)
  Labels[]                                (System.String)
CapturedAtIso, Comment, UnityVersion, PackageVersion   (System.String)
SchemaVersion                             (System.Int32)
```

**`SchemaVersion`**: currently `1` (`AddressTellerSnapshotService.CurrentSchemaVersion`). Both the snapshot and report formats reject a `SchemaVersion` greater than the currently-supported value (see [Report Output](#5-report-output-json--junit-xml)). The two differ in: (a) the treatment of `0` — for snapshots, `0` means "older-format JSON that predates this field, or an uninitialized instance" and is accepted (`AddressTellerSnapshot.SchemaVersion`'s field initializer is itself `0`, the same as the CLR default, so a snapshot JSON missing the key also reads back as `0`); the report format has no equivalent documented meaning for `0`, since `AddressTellerReport.SchemaVersion`'s field initializer is `AddressTellerReport.CurrentSchemaVersion` (currently `1`, not `0` — see [Report Output](#5-report-output-json--junit-xml) for what a report JSON missing the key reads back as); and (b) where the check is performed — for snapshots it is the service layer (`LoadFromFile`), which also validates the rest of the file's content (e.g. rejecting duplicate/empty GUIDs) and reports failures via `out error` rather than logging; for reports the check lives on the DTO type itself (`AddressTellerReport.FromJson`), which performs no other content validation.

**Folder layout**: snapshots are written under `AddressTellerSettings.SnapshotFolder` (configurable; default `AddressTellerSnapshots/` at the project root). Two reserved subfolders carry contractual meaning:
- `SnapshotFolder/Auto/` — automatic safety snapshots taken before `Apply All` / `Apply with Validate` from the menu and before an execution of `AddressTellerAutomation.ApplyAll` (its `Comment` is `AddressTellerAutomation.ApplyAll`), consumed by `Tools/AddressTeller/Undo Last Apply` and `AddressTellerAutomation.UndoLastApply`. Subject to rotation (`AddressTellerSettings.AutoSnapshotRetention`; see `AddressTellerAutoSnapshotService`), so old files in this subfolder are deleted automatically once the retention count is exceeded. The menu and the API share the folder and the rotation: the API's snapshots count toward the retention, and an undo returns to the latest snapshot whoever took it, so after an `ApplyAll` of the API, `Undo Last Apply` from the menu goes back only to the state before that run.
- `SnapshotFolder/Clear/` — the dedicated snapshots taken before `Tools/AddressTeller/Clear All Addresses & Labels...` / `ClearCLI` and before `Tools/AddressTeller/Remove Entries for Missing Assets...` removes entries. Not subject to the Auto subfolder's rotation, and has no rotation of its own (`AddressTellerClearSnapshotService`) — files here are never deleted automatically. A human can delete one explicitly: the Snapshot Manager window's Delete button asks for confirmation first, and `AddressTellerAutomation.DeleteSnapshot` deletes one in two steps (the preview warns that a `Clear/` snapshot is the way back for a repair or clear, so a human should confirm before it runs). `Auto/` snapshots are never deleted through the API (`AutoSnapshotProtected`); the rotation owns them.

Tooling that locates the latest auto-snapshot or clear-snapshot by scanning these subfolders can rely on their names, and on the Clear subfolder never being pruned by the Auto rotation.

### 7. Settings Asset

Persisted at `ProjectSettings/AddressTellerSettings.json` (`Editor/Application/AddressTellerSettingsAsset.cs`), intended to be checked into version control and shared across a team.

**JSON keys** (all top-level):

| Key | Type | Default |
|---|---|---|
| `_cleanupStaleEntries` | `bool` | `false` |
| `_postprocessEnabled` | `bool` | `false` |
| `_snapshotFolder` | `string` | `"AddressTellerSnapshots"` |
| `_autoSnapshotBeforeApplyAll` | `bool` | `true` |
| `_autoSnapshotRetention` | `int` | `10` |
| `_autoCreateMissingGroups` | `bool` | `false` |
| `_postprocessOrder` | `int` | `1000` |
| `_disabledRuleClassNames` | `string[]` | empty |
| `_maxStaleRemovalsPerRun` | `int` | `0` (unlimited) |
| `_removeStaleManagedLabels` | `bool` | `false` |
| `_strictRuleOverlaps` | `bool` | `false` |
| `_marker` | `string` | internal, not user-configurable (see below) |

Renaming any of these keys is prohibited: `JsonUtility` leaves a field at its C# initializer value when the JSON does not contain a matching key, so a rename silently resets that setting to its default for every project that already has a committed `AddressTellerSettings.json`, with no error or warning. Changing a key's default value is a **major** (breaking) change, since it changes behavior for projects that never explicitly set the key.

**`_marker`** identifies the file as one AddressTeller itself wrote. A file missing this key, or whose value AddressTeller does not recognize, is rejected outright: AddressTeller logs an error and refuses to run Apply/Validate/Preview/Explain/CLI commands until the file is fixed or replaced (the Project Settings page itself still opens so the file can be fixed from there). The exact string value is an internal implementation detail, not part of this contract — only the presence of a recognized `_marker` matters.

The Project Settings UI itself (`Project Settings > AddressTeller`, registered at provider path `Project/AddressTeller`) is **not** covered — its layout, field ordering, and descriptive text may change freely.

**Label ledger.** AddressTeller also persists `ProjectSettings/AddressTellerLabelLedger.json` (`Editor/Application/AddressTellerLabelLedger.cs`), intended to be checked into version control with the settings file. It records the name of every label AddressTeller has written, and is what `AddressTellerSettings.RemoveStaleManagedLabels` uses to tell AddressTeller's own labels from others. Its top-level keys are `_marker` (`string`, internal, same role as in the settings file) and `labels` (`string[]`, label names in Ordinal order, no duplicates); the same no-rename rule applies. A missing file means an empty ledger and is not an error. A file that exists but cannot be read, or lacks a recognized `_marker`, is handled like a broken settings file: AddressTeller refuses to run until it is fixed or deleted, and the affected `AddressTellerService` / `AddressTellerSnapshotService` entry points return a single `ValidationStatus.SettingsUnavailable` whose message names the ledger. The ledger only grows when AddressTeller writes a label, and shrinks when `Tools/AddressTeller/Remove Unused Managed Labels...` deletes a label definition. When two branches both changed it, resolve a merge conflict by taking the union of both sides' names; deleting the file is also safe, since forgetting a name only means fewer labels are removed. A run records the labels it wrote once, at its end, merged with whatever is on disk by then; if that write fails, the run reports `ValidationStatus.LabelLedgerWriteFailed`.

### 8. Menu Paths

All `[MenuItem]` paths, from `Editor/EntryPoints/`:

- `Tools/AddressTeller/Apply All`
- `Tools/AddressTeller/Preview Group...`
- `Tools/AddressTeller/Clear All Addresses & Labels...`
- `Tools/AddressTeller/Remove Unused Managed Labels...`
- `Tools/AddressTeller/Remove Entries for Missing Assets...`
- `Tools/AddressTeller/Validate`
- `Tools/AddressTeller/Show Unmatched Assets`
- `Tools/AddressTeller/Apply with Validate`
- `Tools/AddressTeller/Snapshot/Save Snapshot`
- `Tools/AddressTeller/Snapshot/Manage Snapshots...`
- `Tools/AddressTeller/Undo Last Apply`
- `Assets/AddressTeller/Explain`
- `Assets/AddressTeller/Preview (Apply Preview)`

Renaming or removing any of these paths is breaking (documentation, muscle memory, and any recorded macros reference them by string). Adding a new menu item is non-breaking.

### 9. Rule Authoring Behavior

The following aspects of how `AddressRuleBase` subclasses are collected and evaluated are part of the contract, since a user's rule classes are written against this behavior:

- **Collection**: rule classes are found via reflection across all loaded assemblies (excluding assemblies that reference `nunit.framework`), requiring a non-abstract type with a public parameterless constructor. Open generic types are not filtered out separately — they pass the constructor check but `Activator.CreateInstance` throws for them at instantiation time, so they end up handled the same as a rule class whose constructor throws: skipped and logged as a warning rather than aborting collection.
- **Order**: rules are evaluated in ascending `Order`; ties in evaluation order are broken deterministically by the rule class's full type name (Ordinal). `Order` also doubles as the priority used to resolve address conflicts (see **Conflicts** below) — lower values win. Duplicate `Order` values across classes produce a warning, since two rules sharing an `Order` conflict if they ever both produce an address for the same asset.
- **Conflicts**: when two or more matching rules call `Address()` for the same asset, the candidate with the lowest `Order` wins and its address is written; the higher-`Order` candidates are simply not used. It is a conflict (`ValidationStatus.ConflictingAddress`) — and neither the address nor any labels are written for that asset (the whole write for that asset is skipped, not just the address) — only when two or more of the *lowest-`Order`* candidates tie.
- **Exceptions and winner priority**: after a single winning candidate is chosen (no tie), if an address-producing rule (`AddressSelector != null`) at an `Order` equal to or lower than the winner's threw an exception while evaluating that asset, nothing is written for that asset — not the winner's address, not any labels from any matching rule — and `ValidationStatus.BlockedByRuleError` is reported alongside the `RuleError` for the throwing rule. A strictly lower-priority (higher-`Order`) rule's exception does not affect the winner's write. A label-only rule's exception (`AddressSelector == null`) never triggers `BlockedByRuleError`, regardless of its `Order`, since it never competes for the winning candidate. See [Writing Rules: Evaluation Rules and Behavior](writing-rules.md#evaluation-rules-and-behavior) for the full explanation.
- **Labels follow the winning rule**: the labels written for an asset are those of the winning address rule plus those of every matching label-only rule (`AnyGroup()`, or a `Group()` rule with no `Address()`); the labels of an address rule that lost on `Order` are not written. When no winner can be chosen (`ConflictingAddress`) or the write is blocked (`BlockedByRuleError`), no labels are written. Label writes are additive and are not gated by the group the asset's existing entry belongs to; a rule that stops matching does not remove its labels by default. Two opt-in paths remove labels: `CleanupStaleEntries` (by deleting the whole entry) and `RemoveStaleManagedLabels` (by removing, from an entry AddressTeller writes, the labels whose names are in the label ledger and which the asset's rules no longer produce).
- **Overlaps and `OverriddenBy<TRule>()`**: when two or more matching rules produce an address for an asset and one wins on `Order` (no tie, no blocking rule error), each (overridden rule class, winning rule class) pair is counted as an overlap, reported in `DryRunResult.Overlaps`, the result window and the report's `Overlaps[]`. `OverriddenBy<TRule>()` on a `Group()` chain declares that pair as intended for that chain; it changes neither the winner nor what is written. The declared name is the rule class's type name (`typeof(TRule).Name`, the same string as `AddressCandidate.SourceClass`), so two rule classes with the same type name in different namespaces cannot be told apart. With `AddressTellerSettings.StrictRuleOverlaps` on, each undeclared pair is a blocking `ValidationStatus.UndeclaredRuleOverlap` in the dry-run and full-scan paths (not in `ApplyAll`).
- **`Where()` / `Address()` / `IncludeFolders()` single-call constraint**: calling any of these a second time on the same rule chain throws `InvalidOperationException`.
- **`GroupDefault()` resolution**: resolved from `AddressableAssetSettings.DefaultGroup` at evaluation time (not baked in at `Configure()` time), so it follows DefaultGroup renames automatically.
- **Folders**: a folder asset never reaches a rule's `Where()` (the predicate is not even invoked) unless that rule opts in with `IncludeFolders()`. This keeps existing rules, written with files in mind, from unintentionally matching a folder through a broad `Where` condition.
- **Stale entry cleanup scope**: when `CleanupStaleEntries` ("Remove unmatched entries") is enabled, cleanup also removes entries in owned groups (see [Design Decisions: Deletions Are Determined by Per-Asset Ownership](design-decisions.md#deletions-are-determined-by-per-asset-ownership)) whose asset path is structurally invalid for an Addressables entry (not just entries no longer matched by any rule) — for example leftovers created by an older AddressTeller version, identified by extension, an `Editor`-named folder, or similar. Entries whose path cannot currently be resolved at all (`AddressableAssetEntry.AssetPath` is empty — e.g. an asset temporarily unavailable due to an in-progress branch switch, a missing package, or a file not imported yet; an unfetched Git LFS pointer is imported as a broken asset and does keep its path) are excluded from this check. A deleted asset does not necessarily have an empty `AssetPath` (`AssetDatabase.GUIDToAssetPath` can keep returning the old path, and the entry keeps its cached path), so this check does not clean up deleted assets; those are handled by the separate deletion-notification path (`RemoveEntriesForDeletedAssets`) and by the `Tools/AddressTeller/Remove Entries for Missing Assets...` menu. This check runs on every owned entry currently in Addressables, independent of which paths were passed to Apply (and its dry-run/Preview).

Adding a new, off-by-default opt-in setting that changes evaluation behavior only when explicitly enabled is non-breaking, since it does not change behavior for projects that don't opt in.

### 10. Automation API Result JSON

Produced by the public `AddressTellerOperationResult` (`Editor/Application/Automation/AddressTellerOperationResult.cs`), the result type of the automation operations. Serialized with `JsonUtility`, so the JSON keys are exactly the C# field names (no camelCase conversion). One type serves every operation: `JsonUtility` cannot serialize subclasses and cannot omit an empty object, so operation-specific information goes into the shared parts below, and a part an operation does not use is left empty (empty array, zero counts, empty strings, `false`). Every key is always present.

**JSON keys** (nesting shown by indentation):

```
SchemaVersion                                         (System.Int32)
PackageVersion, Operation, Outcome, RefusalReason, Message   (System.String)
OperationId, PlanId, RequestedPlanId, StartedAtUtc, FinishedAtUtc   (System.String)
EditorPid                                             (System.Int32)
WriteStarted, PartiallyApplied, PlannedMatchesActual, Truncated   (System.Boolean)
PreExecutionSnapshotPath                              (System.String)
Summary
  Text                                                (System.String)
  IssueCount, NoticeCount, ItemCount                  (System.Int32)
  ItemCounts[]
    Name                                              (System.String)
    Count                                             (System.Int32)
Cautions[]                                            (System.String)
Issues[]
  Path, Status, Message                               (System.String)
  Blocking, Ok                                        (System.Boolean)
PlannedChanges, AppliedChanges                        (same shape)
  AddedCount, RemovedCount, ChangedCount              (System.Int32)
  Entries[]
    Guid, Path, ChangeType, Note                      (System.String)
    Before / After
      Address, GroupName                              (System.String)
      Labels[]                                        (System.String)
Items[]
  Kind, Id, Name, GroupName, Path, Reason, Detail     (System.String)
  Labels[]                                            (System.String)
Snapshots[]
  Path, FileName, Kind, CapturedAtIso, Comment, LoadError   (System.String)
  EntryCount                                          (System.Int32)
ExplainAssets[]
  Path, ValidationStatus, ValidationMessage           (System.String)
  IsExcluded                                          (System.Boolean)
  Rules[]
    RuleSource, GroupName, Description, Outcome, ProducedAddress, ErrorMessage   (System.String)
    ProducedLabels[]                                  (System.String)
PlanMismatch
  PreviousPlanId, CurrentPlanId                       (System.String)
  PreviousPlanAvailable, Complete                     (System.Boolean)
  AppearedCount, DisappearedCount, ModifiedCount      (System.Int32)
  Examples[]
    Change, Kind, Id, Path, Description               (System.String)
Details
  StaleRemovalCount, MaxStaleRemovalsPerRun, CheckExitCode, SnapshotEntryCount, PendingImportCount   (System.Int32)
  ExceedsConfiguredLimit, UndoAvailable, CompilationStarted, AutoApplyOnImport   (System.Boolean)
  PackageCheck
    Checked                                           (System.Boolean)
    Names[], Error                                    (System.String)
```

**Value vocabulary**:

- `Outcome`: `"Previewed"` (nothing was written; `PlanId` identifies the plan to confirm), `"NoChanges"` (nothing to do; a preview's `NoChanges` has no `PlanId`. An executing call's `NoChanges` carries a `PlanId` only when the plan it was given matched and turned out to have nothing to write, and has none when the recomputed plan was already `NoChanges`. Match a result to its request by `RequestedPlanId`, not by `PlanId`), `"Executed"` (completed; also what a read-only operation returns), `"Refused"` (a precondition was not met and nothing was written; see `RefusalReason`), `"Failed"` (threw or was cancelled; if `WriteStarted` is true it may be partially applied, see `PartiallyApplied`).
- `RefusalReason` (set only when `Outcome` is `"Refused"`; a broken settings file is `SettingsLoadFailed`, a broken label ledger is `LedgerLoadFailed`, and `Message` carries the reason the load gate reported): `PlayMode`, `Compiling`, `Updating`, `AddressablesNotConfigured`, `SettingsLoadFailed`, `LedgerLoadFailed`, `RuleConfigureFailed`, `ValidationFailed`, `DuplicateAssetEntry`, `SnapshotSaveFailed`, `SnapshotLoadFailed`, `NoUndoTarget`, `PathOutOfScope`, `InvalidArgument`, `OwnershipUnknown`, `PlanMismatch`, `Reentrant`, `UnresolvedPackages`, `AutoSnapshotProtected`. Each is a `const string` of `AddressTellerRefusalReasons` (the `Outcome` values are those of `AddressTellerOutcomes`), so the approval baseline records every value.
- `Entries[].ChangeType`: `"Added"`, `"Removed"`, `"Changed"`. `Entries[]` lists removals first, then changes, then additions, each by `Guid` in Ordinal order, so that truncation keeps the most consequential entries.
- `Entries[].Note`: free-form hint, empty unless set. For `RemoveEntriesForMissingAssets` it classifies the entry's cached asset path (`Path`): `"UnderAssets"`, `"UnderPackages"`, `"NoCachedPath"`.
- `Items[].Kind` (open vocabulary): `"RestoreSkipped"` (`Reason` is `InvalidEntry`, `GroupNotFound`, `Missing` or `PendingImport`), `"RestoreIssue"` (a problem the plan did not predict), `"UnusedLabel"`, `"RemovedLabel"`, `"GroupToCreate"`, `"KeptBecauseExists"`, `"KeptBecausePendingImport"`, `"UnmatchedAsset"`. `Id` is a GUID, label, group name or asset path depending on `Kind`. `Items[]` is ordered by `Kind`, then `Id` (Ordinal).
- `Snapshots[].Kind`: `"Manual"` (directly under the snapshot folder), `"Auto"`, `"Clear"` (the reserved subfolders, see [Snapshot Files](#6-snapshot-files)).
- `PlanMismatch.Examples[].Change`: `"Appeared"`, `"Disappeared"`, `"Modified"`.

**Fields**:

- `PlannedChanges` is what a plan or read-only preview says will change (`Validate` fills it too: it is the change the rules would make to Addressables, which is what check exit code 1 means); `AppliedChanges` is the change measured after an execution. `PlannedMatchesActual` is true when the two are equal. Neither is the `Drift[]` of the [Report Output](#5-report-output-json--junit-xml): `Drift[]` is the not-yet-applied difference between the rules and Addressables, reported by `CheckCLI`; `PlannedChanges` is what one specific operation intends to write.
- `Summary.IssueCount`, `Summary.NoticeCount`, `Summary.ItemCount`, `Summary.ItemCounts[]` and the `*Count` fields of `PlannedChanges` / `AppliedChanges` are always totals. When an array is cut at the caller's detail limit, `Truncated` is true and the array holds only the first elements in the order given above.
- `Issues[]` has the same `Path` / `Status` / `Blocking` / `Ok` semantics as the `Issues[]` of the report, problems (`Ok` false) first.
- `Details.CheckExitCode` (the `Validate` operation) is the exit code `CheckCLI` produces for the same state. The result carries it as data; the process exit code of `CheckCLI` is a separate thing and is not changed by the automation API.
- `PlanId` is an opaque identifier: its format is not part of the contract, and it proves only that the state is unchanged since the preview; it is not a human approval.
- An operation that evaluates rules (`Validate`, `ListUnmatchedAssets`, `PreviewAssets`, `PreviewGroup`, `PreviewRule`, `Explain`, `ApplyAll`, `UndoLastApply`, and `ClearAll` with scope `Managed`) is Refused with `AddressablesNotConfigured`, in the preview and in the execution alike, when the Addressables settings have no writable group, because reading `AddressableAssetSettings.DefaultGroup` would then make Addressables create one and a preview or read must not write. The menu, the CLI and `AddressTellerService` do not have this check. One case is not covered: when the group `m_DefaultGroup` points to is missing or read-only but another writable group exists, evaluating rules can make Addressables rewrite `m_DefaultGroup` (no group is created).
- `RequestedPlanId` is the `planId` the caller passed to an executing call, returned unchanged; it is empty for previews and read-only operations. Match a result to its request by `RequestedPlanId` and `Operation`, not by `PlanId`: a refusal because the state changed carries the new plan's id in `PlanId`.
- `Details.StaleRemovalCount`, `Details.MaxStaleRemovalsPerRun`, `Details.ExceedsConfiguredLimit` and `Details.UndoAvailable` are filled by the ApplyAll preview: the number of entries it would remove, the configured limit (0 means unlimited), whether the count exceeds a limit of 1 or more, and whether an automatic snapshot is taken before the apply (so that UndoLastApply has a target). Exceeding the limit does not stop the preview, and does not stop a `PlanId`-confirmed execution either; the limit is enforced by the non-interactive paths.
- The `NoChanges` of the UndoLastApply preview means that nothing would actually change: the differences from the last automatic snapshot may exist but be entries that are kept (outside the owned groups) or skipped. `Cautions` and `Items` still list them. The ApplyAll preview, in contrast, is `NoChanges` only when the planned difference is empty and there is no issue with `Ok` false (an undeclared rule overlap excepted); an empty difference with such an issue is `Previewed` with a `PlanId`, and the issue is listed in `Issues[]`. This matches the menu. A `Previewed` ApplyAll whose difference is empty is not executed: the executing call, after the `PlanId` matched, returns `NoChanges` with that `PlanId` (the issues stay in `Issues[]`, nothing is written and no pre-execution snapshot is taken), so the same `PlanId` never produces repeated `Executed` results. That `NoChanges` result reports `Details.UndoAvailable` as false: nothing was executed, so there is no state to return to.
- `Summary.ItemCount` is the number of elements of the main array of the operation before truncation (`Items`, `Snapshots` or `ExplainAssets`, whichever it fills); `Summary.ItemCounts[]` breaks down `Items` only.
- `WriteStarted` means writing to Addressables started: it is true from the moment the in-progress result is written (after the pre-execution snapshot, just before the first write) and stays true in the final result, whatever its `Outcome` is. So an executing call can end `NoChanges` with `WriteStarted` true (every entry of `RemoveEntriesForMissingAssets` was kept at the last moment, or a `RestoreSnapshot` changed nothing), and `PreExecutionSnapshotPath` is then still set. SaveSnapshot writes only a snapshot file, so its `WriteStarted` is always false. For `DeleteSnapshot`, `WriteStarted` becomes true when it starts deleting (just before the file is deleted).
- `AppliedChanges` is the change measured before and after the execution, not what the operation reported: for `ClearAll` and `RemoveEntriesForMissingAssets` too. For those two operations each entry that was removed is logged as a warning from that measured change, including when the operation then failed halfway, so the log matches what is gone. The entries `ApplyAll` removes as stale and `UndoLastApply` removes are logged one by one by the layer that removes them, just before it does. `RestoreSnapshot` in Exact mode and `UndoLastApply` also log, from the measured change, each label they took off an entry; `RestoreSnapshot` also logs each issue the restore reports. A `RestoreSnapshot` that was executed but measurably changed nothing is `NoChanges` (not `Executed`), with `WriteStarted` true.
- `PreExecutionSnapshotPath` is the snapshot taken before the writes, for the operations that take one: `ApplyAll` (an `Auto/` snapshot, when `AutoSnapshotBeforeApplyAll` is on), and `ClearAll` and `RemoveEntriesForMissingAssets` (a `Clear/` snapshot, always, so that `RestoreSnapshot` can return to it). `RestoreSnapshot`, `RemoveUnusedManagedLabels`, `UndoLastApply` and `DeleteSnapshot` (the deleted file is the thing itself) take none, so it stays empty, and their preview's `Cautions` says that they cannot be undone through AddressTeller (for `RestoreSnapshot`, in both modes: Additive overwrites addresses and groups, Exact also removes labels).
- `RemoveUnusedManagedLabels` changes label definitions, not entries: its changes are in `Items` (`UnusedLabel` in the preview, `RemovedLabel` after the execution), `PlannedChanges` and `AppliedChanges` stay empty, and `PlannedMatchesActual` compares the two label lists. `RemoveEntriesForMissingAssets` fills `Details.PendingImportCount` and `Details.PackageCheck`: when an entry is missing and `PackageCheck.Checked` is true with a non-empty `Names`, the preview is `Refused` with `UnresolvedPackages`; when `Checked` is false it is not refused, and `Cautions` carries `PackageCheck.Error`. Entries it kept at execution time (the asset came back, or is waiting to be imported) are in `Items` as `KeptBecauseExists` and `KeptBecausePendingImport`.
- A snapshot `path` argument (`RestoreSnapshot`, `CompareSnapshots`, `CompareSnapshotWithCurrent`, `DeleteSnapshot`) must be a snapshot file inside the snapshot folder, otherwise the call is refused with `PathOutOfScope`. The check compares the path as text, before it is normalized: a folder or file name that ends with a dot or a space, or that contains `:` (an NTFS alternate data stream name such as `Auto::$INDEX_ALLOCATION`; only the drive specifier at the start may contain one), is refused, because Windows would treat it as another name and it could bypass the protection of `Auto/`. `.` and `..` segments are resolved, and the result must still be inside the folder.
- `DeleteSnapshot` removes one snapshot file (and its `.meta` when the snapshot folder is inside `Assets/`) and changes nothing in Addressables: the file is in `Snapshots[]`, and `PlannedChanges` and `AppliedChanges` stay empty. It follows the same two-step, result-file and logging rules as the other writing operations (the deleted file is logged as a warning), so its `WriteStarted` becomes true just before the file is deleted, and means only that. The plan covers the path and the file's content, so a file that changed after the preview is a `PlanMismatch`. A path that is not a snapshot file inside the snapshot folder is `PathOutOfScope`, a file under `Auto/` is `AutoSnapshotProtected`, and a file that does not exist is `NoChanges` (so a retry after the file is gone is safe). It does not refresh the AssetDatabase; when the snapshot folder is inside `Assets/`, `Cautions` asks the caller to run `RefreshAssetDatabase`. It neither reads nor saves Addressables, so unsaved Addressables settings are left as they are. The scope check compares paths as text and does not resolve junctions or symbolic links: a snapshot file reached through a link placed inside the snapshot folder is deleted at its real location, so do not put links to other folders inside the snapshot folder.
- `PartiallyApplied` is true only with `Outcome` `"Failed"` and `WriteStarted` true, and `AppliedChanges` then lists what was actually applied. It is true only when that list is not empty; when the changes could not be measured after a failure, it stays false and `Cautions` says that the state must be checked. `DeleteSnapshot` never changes Addressables, so `PartiallyApplied` stays false for it; when it fails after the snapshot file itself was deleted (for example its `.meta` could not be), the result is `Failed` with `WriteStarted` true, and the file is already gone: it is listed in `Snapshots[]`, and `Cautions` asks to delete the remaining `.meta` file by hand and to call `RefreshAssetDatabase`.
- `PlanMismatch` is meaningful only when `RefusalReason` is `"PlanMismatch"`; the result then also carries the new plan, whose `PlanId` equals `PlanMismatch.CurrentPlanId`, and `Summary.Text` is the new preview's text (the reason of the refusal is in `Message`). When all three counts are 0 but the ids differ, `Examples[]` holds one example with `Kind` `"PlanInputs"`: something outside the listed rows (settings, arguments, owned groups; for `DeleteSnapshot`, the content of the file) changed. `PreviousPlanAvailable` is false when the previous plan's content is no longer known (its counts are then 0). `Complete` is false when either plan was truncated, so the counts are lower bounds.

**Result file**: operations that write take a `planId` and, when they execute, save their result to `Library/AddressTeller/LastOperationResult.json` as one `AddressTellerOperationResult` JSON object. The path and the structure are covered by this policy. A file whose `FinishedAtUtc` is empty is a result still in progress: it is written once, after the pre-execution snapshot and just before the first write to Addressables, so it appears only after writing has started and always has `WriteStarted` true and an empty `Outcome` (a running state is not an `Outcome` value). It is replaced by the final result when the operation ends. The file is written only by executing calls that entered the operation. A call stopped before that (Play Mode, compiling, importing, another operation running, settings or Addressables not available) returns its refusal without touching the file, so the last execution result and any in-progress record stay intact. A call that entered the operation and ended with `Refused` (such as `PlanMismatch`), `NoChanges` or `Failed` writes that result. A leftover in-progress file whose `EditorPid` differs from the current Editor's means the Editor stopped while writing; `PreExecutionSnapshotPath` names the snapshot to restore from.

**`SchemaVersion`**: currently `1` (`AddressTellerOperationResult.CurrentSchemaVersion`). Removing or renaming a JSON key, or changing the meaning of an existing key, increments it, **including before `1.0.0`** (unlike the rest of this policy, which allows breaking changes in `0.x`). Adding a key does not. `AddressTellerOperationResult.FromJson` returns `null` and logs a warning naming only the version numbers when `SchemaVersion` is greater than the supported value; it does not catch the exception `JsonUtility` throws for malformed JSON.

**Open vocabularies**: `Outcome`, `RefusalReason`, `Items[].Kind`, `Entries[].Note`, `Snapshots[].Kind` and `PlanMismatch.Examples[].Change` are open: a minor release may add values. Removing or renaming a value is breaking. See [Enums](#enums) for the consumer obligations, which apply here unchanged.

**Consumer obligations**: ignore unknown JSON fields; check `SchemaVersion`; treat an unrecognized `Outcome` or `RefusalReason` as a problem (fail closed), and never as success; do not parse `PlanId`.

**Explicitly not covered**: the wording of `Message`, `Summary.Text`, `Cautions[]`, `Issues[].Message`, `Items[].Detail` and `PlanMismatch.Examples[].Description`; the format of `OperationId` and `PlanId`; which `Examples[]` are chosen; and the JSON text that `AddressTellerAutomation.Describe()` returns, which is English only and whose keys and wording may change in any release (read it, do not parse it as a stable shape; `GetLastResultJson()` returns result JSON and is covered).

## Enums

`ValidationStatus`, `ClearScope`, `ReportFormat`, `DistributionFormat`, `SnapshotRestoreMode`, and `BundleModeKind` are all **open enums**: this package may append new members to any of them in a minor release. Renaming a member, removing a member, or changing an existing member's assigned numeric value (including reusing an already-assigned number for a different member) is a **major** (breaking) change. From `1.0.0`, each of these enums' member-to-number mapping is frozen; new members are only ever appended after the highest existing value. Reordering members' declarations in source without changing any member's assigned value is neither breaking nor detectable — see [How This Is Enforced](#how-this-is-enforced). Even before `1.0.0`, an accidental rename, removal, or number shift is already caught mechanically — see the same section.

The `Outcome` and `RefusalReason` fields of the [Automation API Result JSON](#10-automation-api-result-json) are open vocabularies of the same kind. They are strings rather than C# enums because `JsonUtility` writes enums as numbers, and they are not counted among the six enums above; the rules in this section apply to them in the same way: a minor release may add values, removing or renaming a value is breaking, and consumers must handle an unrecognized value as a problem.

**Why appending a member doesn't break compilation but can break behavior at runtime**: a `switch` statement without a `default` arm compiles and runs fine against a new enum value it doesn't recognize — it just silently does nothing (or falls through, depending on the surrounding code), which is usually the wrong behavior for a status the caller has never seen. This is why appending is minor rather than patch: it is meant to be visible in a changelog and considered by anyone who switches exhaustively over these types, even though it cannot fail a build.

Concretely, `ValidationStatus` currently has: `Ok`, `Skipped`, `LabelsOnly`, `ConflictingAddress`, `GroupNotFound`, `InvalidAddress`, `RuleError`, `GroupWillBeCreated`, `GroupCreationFailed`, `DefaultGroupUnavailable`, `RuleConfigureFailed`, `EntryRejectedByAddressables`, `DuplicateAddress`, `SettingsUnavailable`, `UnmatchedEntryKept`, `BlockedByRuleError`, `DuplicateAssetEntry`, `DeclaredFolderMissing`, `DeclaredFolderCaseMismatch`, `StaleRemovalLimitExceeded`, `AssetTypeUnresolved`, `StaleManagedLabelKept`, `LabelLedgerWriteFailed`, `RuleMatchedNothing`, `UndeclaredRuleOverlap`. This is the enum most likely to keep growing (it is the package's general-purpose "what happened for this asset" result type), so a `switch` over it is the most important place to have a `default` arm.

`SettingsUnavailable` is returned as the sole entry of the result list when the settings file (`ProjectSettings/AddressTellerSettings.json`) or the label ledger (`ProjectSettings/AddressTellerLabelLedger.json`) could not be loaded — `Context` is null, the same as `RuleConfigureFailed`, `DuplicateAddress`, and `DuplicateAssetEntry`, since it is not about one specific asset.

`UnmatchedEntryKept` is a non-blocking notice (`IsOk` is always true) reported by `ValidateAll` and every caller of `BuildPredictedSnapshot` when `CleanupStaleEntries` is off: it flags an owned-group entry that would have been removed if `CleanupStaleEntries` were on — either because no rule matches its asset anymore, or because its path is structurally invalid for an Addressables entry (see [Apply & Operations](operations.md#project-settings)) — so you can see exactly what turning the setting on would change before you opt in. `Context` is always set for the "no longer matched" case. For the "structurally invalid path" case it is set on a best-effort basis — a path being invalid as an Addressables entry (e.g. an excluded extension or an `Editor` folder) does not usually mean the underlying asset itself cannot be resolved — and is null only when it genuinely cannot be resolved, the same as `RuleConfigureFailed` and `DuplicateAddress`. This status is never produced by `ApplyAll` itself (including the incremental apply `AddressTellerPostprocessor` performs on every asset import) — it only comes from `ValidateAll` and `BuildPredictedSnapshot`, listed above.

`BlockedByRuleError` (`IsOk=false`, `IsBlocking=true`) is reported when a single winning address candidate was chosen for an asset (no tie), but an address-producing rule at an `Order` equal to or lower than the winner's threw while being evaluated for that same asset — see [Rule Authoring Behavior: Exceptions and winner priority](#9-rule-authoring-behavior) above. This is usually a different, higher-or-equal-priority rule than the winner, but the throwing rule can also be the winning rule itself (its `AddressSelector` succeeded but a later `LabelSelector` on the same rule chain threw). `Context` is set, the same as any other asset-specific status. It is produced by `ApplyAll`, `ValidateAll`, and `BuildPredictedSnapshot` alike, since all three share the same underlying evaluation. A `RuleError` entry for the throwing rule is always reported alongside it in the same returned `IReadOnlyList<ValidationResult>` — `RuleError` is the cause (a rule threw), `BlockedByRuleError` is the effect (this asset's write was withheld because of it); they are never a substitute for one another. The Explain window shows the same information in UI form instead of a shared result list: the throwing rule appears as its own `[Error]` row for that asset, and the asset's conclusion line reads "Blocked by rule error".

`DuplicateAssetEntry` (`IsOk=false`, `IsBlocking=true`) is reported when the same asset (GUID) has an entry in two or more Addressables groups at once, for example after a VCS merge combines two branches that each added the same asset to a different group. It is ambiguous which of the existing duplicate entries is the asset's entry (its address, labels, and any manual edits), and which one survives or gets looked up is decided independently of the rules (for example by the order of the groups). Addressables may drop such a duplicate on its own when a group asset is imported, but not always. `ApplyAll`, `ValidateAll`, and `BuildPredictedSnapshot` detect this before evaluating or writing anything for *any* asset that run, and return only `DuplicateAssetEntry` entries (one per duplicated asset) — no rule is evaluated, and nothing is written, that run. `RemoveEntriesForDeletedAssets` does the same but, since it does not return `ValidationResult`s, logs the same information as an error and removes nothing that run instead. `Context` is null, the same as `RuleConfigureFailed`, `DuplicateAddress`, and `SettingsUnavailable`, since detection runs before any per-asset evaluation — the message identifies the asset by GUID and lists each group/address it currently sits in. The Explain window is a read-only, per-asset diagnostic tool and does not stop on this status. The public `AddressTellerSnapshotService.Diff` also does not throw when it encounters this state in either snapshot it is given — it picks the first entry for the duplicated GUID (in that snapshot's own entry order) and ignores the rest.
Entry points that do not return `ValidationResult`s at all — `Undo Last Apply`, `Save Snapshot`, the
automatic snapshot `Apply All`/`Apply with Validate` take, `Clear All Addresses & Labels...`/`ClearCLI`,
and Snapshot Restore from the Snapshot Manager window — detect this state the same way and abort without
writing anything, for the same reason; see [Apply & Operations:
Troubleshooting](operations.md#troubleshooting) for the user-facing fix.

`DeclaredFolderMissing` (`IsOk=false`, `IsBlocking=true`) is reported when a folder that a rule's condition declares it depends on does not exist — or, for `Match.InFolderByGuid`, the GUID does not resolve to a folder. Declarations come from `Match.InFolder`, the fixed prefix of `Match.Glob`, and `Match.InFolderByGuid` (`AssetCondition.Folders` / `AddressRuleEntry.DeclaredFolders`); a condition built from a raw lambda declares nothing, and a `Match.Glob` pattern that starts with a wildcard declares nothing. It is reported once per missing folder, with the declaring rules named in the message. While it is present, stale entry cleanup (entries no longer matched, entries with an invalid path, and the follow-up for deleted assets) is suspended for that whole run, the same as when `RuleConfigureFailed` is present. A plain `ApplyAll` and the automatic apply on import otherwise evaluate and write as usual, but since the status is blocking, Apply with Validate (the menu item and `ApplyWithValidateCLI`) aborts the whole Apply, `CheckCLI` / `ApplyWithValidateCLI` exit with code 2, and `ApplyAllCLI` writes everything else and then also exits with code 2. `Context` is null, the same as `RuleConfigureFailed`, since it is not about one specific asset. It is produced by `ApplyAll`, `ValidateAll`, and `BuildPredictedSnapshot` alike (the incremental apply on import reuses the check result between domain reloads and re-checks a folder only when it, or a folder above it, changes — the public `ApplyAll` and the other entry points always re-check). See [Writing Rules: Declared Folders](writing-rules.md#declared-folders).

`DeclaredFolderCaseMismatch` (`IsOk=true`) is a non-blocking notice for a declared folder that exists but differs from the declaration only in letter case. Folder matching ignores case, so the rule still applies; the notice asks you to correct the declaration. `Context` is null, the same as `DeclaredFolderMissing`. It stops nothing.

`StaleRemovalLimitExceeded` (`IsOk=false`, `IsBlocking=true`) is reported by `AddressTellerService.ApplyAll` — and so by the automatic apply on import (`AddressTellerPostprocessor`) and `ApplyAllCLI` / `ApplyWithValidateCLI` — when a run would remove more entries than `AddressTellerSettings.MaxStaleRemovalsPerRun` allows. The count covers both entries no rule matches anymore and entries whose path is structurally invalid for an Addressables entry; when it is exceeded, none of them are removed (not just the surplus) and one result is returned whose message gives the count, the limit, and the first few paths. Addresses and labels are still written as usual. `Context` is null, the same as `DeclaredFolderMissing`, since it is not about one specific asset; `ApplyAllCLI` / `ApplyWithValidateCLI` exit with code 2 when it is reported. The limit does not apply to the `Apply All` / `Apply with Validate` menu items (their confirmation dialog shows the number of removals before anything is applied), to a `PlanId`-confirmed `AddressTellerAutomation.ApplyAll` (its preview reports the number and `Details.ExceedsConfiguredLimit` before anything is applied), or to following up on a deleted asset (`RemoveEntriesForDeletedAssets`). The setting defaults to 0 (unlimited); negative values are treated as 0. The status is produced only by `ApplyAll`, never by `ValidateAll` or `BuildPredictedSnapshot`, so a dry-run does not predict a held-back removal. In the report file written by `ApplyAllCLI` / `ApplyWithValidateCLI`, the status appears under Issues (and counts as a failure in JUnit output), and the removals that were held back are left out of the Removed drift.

`AssetTypeUnresolved` (`IsOk=true`) is a non-blocking notice for an asset that has a GUID but whose type `AssetDatabase.GetMainAssetTypeAtPath` could not resolve, for example a ScriptableObject whose script is missing. Building the context for an asset requires its type, so no rule can be evaluated for it and it is skipped for that run; the notice makes that visible instead of leaving the asset silently unmatched. An existing entry for such an asset is not removed by stale entry cleanup. `Context` is null, since no context can be built without a type; the message names the asset path. It is produced by `ApplyAll`, `ValidateAll`, and `BuildPredictedSnapshot` alike. A path that is not an asset at all (no GUID) is not reported. It stops nothing.

`StaleManagedLabelKept` (`IsOk=true`) is a non-blocking notice reported by `ValidateAll` and every caller of `BuildPredictedSnapshot` when `RemoveStaleManagedLabels` is off: an entry AddressTeller would write carries a label that AddressTeller wrote earlier (its name is in the label ledger) but that the asset's rules no longer produce, so it would be removed if the setting were on. One result is reported per asset; `Context` is set and the message lists the labels. When the setting is on, nothing is reported — the removal appears as a changed entry in the dry-run diff instead. Like `UnmatchedEntryKept`, it is never produced by `ApplyAll` itself (including the incremental apply on every asset import). It stops nothing.

`LabelLedgerWriteFailed` is reported by `AddressTellerService.ApplyAll` when the run wrote labels but could not record their names in the label ledger (for example the file is read-only under version control). The labels were still written to the entries; they are only not remembered as AddressTeller's yet, so `RemoveStaleManagedLabels` will not remove them until a later run records them. Removal itself is not affected, since it rests on the ledger as it was when the run started. Its severity depends on `AddressTellerSettings.RemoveStaleManagedLabels`, read when the result is created: with the setting on it is blocking (`IsOk=false`, `IsBlocking=true`) and `ApplyAllCLI` / `ApplyWithValidateCLI` exit with code 2, because the labels the run wrote would not be removed later, which is what the setting promises; with the setting off nothing depends on the ledger yet, so it is a non-blocking notice (`IsOk=true`) and the exit code is unaffected. The `ValidationStatus` value is the same either way. `Context` is null, since it is not about one specific asset. It is produced by `ApplyAll` only.

`RuleMatchedNothing` (`IsOk=true`) is a non-blocking notice for a rule that can assign an address (its `AddressSelector` is non-null) but matched no asset in a scan of the whole project, and none of whose evaluations threw. It is reported once per rule, naming the rule; `Context` is null. A rule whose declared folder does not exist is not reported (`DeclaredFolderMissing` already names the cause). `ValidateAll` and the dry-run entry points that scan the whole project (`CheckCLI`, the Apply All / Apply with Validate menu items) report it; `ApplyAll`, the scoped previews, and a direct call to `BuildPredictedSnapshot` do not, because a rule that matches nothing among a subset of assets may still match elsewhere. Label-only rules are never reported. It stops nothing.

`UndeclaredRuleOverlap` (`IsOk=false`, `IsBlocking=true`) is reported when `AddressTellerSettings.StrictRuleOverlaps` is on and two rule classes overlap — for some assets both produced an address and one won on `Order` — without the overridden rule having declared it with `OverriddenBy<TRule>()`. It is reported once per pair of rule classes (a pair declared by only some of the overridden class's `Group()` chains is reported for the undeclared assets), with the number of assets and a few example paths in the message; `Context` is null, since it is not about one specific asset. A tie (`ConflictingAddress`) and an asset whose write is blocked by a rule error are not overlaps. It is produced by `ValidateAll` and `BuildPredictedSnapshot` (so by the Validate menu item, the dry-run of Apply All / Apply with Validate, `CheckCLI`, and the previews, each for the assets it examines), never by `ApplyAll`: the automatic apply on import does not report it, and `ApplyAllCLI` leaves it out of the report it builds from its dry-run, logging one warning instead. Being blocking, it makes Apply with Validate (the menu item and `ApplyWithValidateCLI`) abort, and `CheckCLI` / `ApplyWithValidateCLI` exit with code 2. It does not change which rule wins or what is written. See [Writing Rules: Overlapping Rules](writing-rules.md#overlapping-rules-overriddenby).

`DuplicateAddress` (`IsOk` depends on `ValidationResult.HasWritableDuplicate`; `IsBlocking` is always false) is reported by `ValidateAll`, `BuildPredictedSnapshot`, and also by `ApplyAll` — including the incremental apply `AddressTellerPostprocessor` performs on every asset import. `ApplyAll` checks only at the end of the run, and only if it assigned an address to at least one asset (re-assigning the same value on a re-import counts, as long as the asset resolved to a writable group): it then builds an address index of every entry already in Addressables and reports any other asset holding an address that run assigned. A run that assigned no address builds no index. Duplicates unrelated to the addresses the run assigned are reported only by `ValidateAll` and the dry-run. The check runs after stale entry removal, so an entry removed in the same run is not counted. It never blocks a write.

**Severity policy for future `ValidationStatus` members**: each status has exactly one fixed severity — either "`IsOk=false` and `IsBlocking=true`" (a problem that both counts as `IsOk=false` and aborts Apply) or "`IsOk=true`" (a notice, never a problem). `DuplicateAddress` is the sole exception, and it stays the sole exception: its `IsOk` depends on `ValidationResult.HasWritableDuplicate`, and `IsBlocking` is always false for it regardless of `IsOk`, since it never blocks a write by itself (see `ValidationResult.IsBlocking`'s XML doc and `HasWritableDuplicate`'s XML doc for the exact rule). New members added after `DuplicateAddress` must not introduce a second "`IsOk=false` but `IsBlocking=false`" or "`IsOk` depends on something other than the status itself" case — pick one of the two straightforward severities instead.

`[Flags]` is deliberately not used for any of these enums, even though some (`ValidationStatus` in particular) might look combinable. A `ValidationResult` represents exactly one outcome for one asset; using `[Flags]` would imply combinations are meaningful and would also change the JSON/enum-name serialization story (a `[Flags]` `ToString()` can produce comma-joined names for combined values), which is a larger compatibility surface this package does not want to commit to.

**Consumer obligations**:
- Place a `default` arm in every `switch` over one of these enums, and treat the default case as "unknown, handle conservatively" rather than silently ignoring it.
- Persist these values by member **name** (e.g. in a snapshot, log, or external config), never by underlying number — the number is only guaranteed stable from `1.0.0`, and even then a name-based persistence format survives a hypothetical future all-new enum better than a number-based one would.
- When you encounter an enum value your code doesn't recognize, prefer failing closed (treat it as a problem needing attention) rather than silently treating it as OK.

**Enum numeric value exposed in report ordering**: `BundleModeKind`'s underlying numeric value is used as a sort tie-break for the `Bundles[]` array in both the JSON report (see [Report Output](#5-report-output-json--junit-xml)) and `LogicalBundle`'s in-memory ordering (`BundleDistributionCalculator.Calculate`). Appending a new `BundleModeKind` member with a value greater than every existing member's does not change this ordering for existing modes; assigning it a value that falls between two existing members' values would.

## What Is Not Covered

- `internal` types and members, including ones made visible to test/sample assemblies via `InternalsVisibleTo` — except where explicitly listed above (e.g. the settings file's JSON keys in [Settings Asset](#7-settings-asset)).
- Log message text, dialog text, window titles/layout, and USS/UI styling.
- The order of any collection this document doesn't explicitly say is ordered (most public APIs that return collections do document their ordering in XML docs; where they don't, no order is guaranteed).
- The exact source contents of the sample packages under `Samples~/` (they may be edited for clarity; the APIs they demonstrate are still covered).
- Performance characteristics (timing, allocations).
- The minimum supported Unity / Addressables version. Raising either minimum is done in a **minor** release (not major), since it does not change this package's own API but does require action from users on an older Editor/Addressables version. Any such change is called out explicitly in CHANGELOG.md.

## Deprecation Process (1.0+)

From `1.0.0`, removing or breaking anything in [What Is Covered](#what-is-covered) requires:

1. At least one prior minor release that marks the affected member `[Obsolete]` (with a message pointing at the replacement, where one exists).
2. The actual removal/break lands in the next major release, not sooner.

Before `1.0.0`, this process is not guaranteed — a **BREAKING** entry in CHANGELOG.md is the only notice given, per the [Scope and Effective Date](#scope-and-effective-date) section above.

## How This Is Enforced

- For the [Public C# API](#1-public-c-api), the approval test baseline files are the mechanical check: any unapproved diff fails `PublicApiApprovalTests`. A change to these `.approved.txt` files must be paired with a CHANGELOG.md entry (marked **BREAKING** if applicable) in the same change. This extends to the enum member-to-number mapping described in [Enums](#enums): the baseline records each member as `EnumMember <name> = <value>` (`PublicApiSurfaceFormatter.FormatType`), so a rename, a removal, or a change to a member's assigned numeric value changes that member's recorded line and is caught the same way as any other public API change — the classification (breaking vs. not) still follows the rules in [Enums](#enums), the baseline diff is only the detection signal. Because every member of all six of these enums carries an explicit numeric value (none rely on the compiler's auto-increment), what this does *not* catch is reordering an enum's declaration in source without changing any member's assigned value — since the approved-file text is sorted by member name rather than declaration order. This has no runtime effect either, since sorting/comparison over these enums (e.g. the `Bundles[]` tie-break in [Report Output](#5-report-output-json--junit-xml)) uses the numeric value, not the member's position in the source file. The keys of the [Automation API Result JSON](#10-automation-api-result-json) are pinned by golden tests that compare the serialized key names, so a removed or renamed key fails them. The vocabulary values of `Outcome` and `RefusalReason` are `const string` fields of `AddressTellerOutcomes` and `AddressTellerRefusalReasons`, which the baseline records as `Field static const System.String <name> = "<value>"`, so a renamed or removed value is detected the same way.
- Everything else in this document (CLI entry points, arguments, exit codes, report/snapshot formats, settings field names, menu paths, rule-authoring behavior) has no automated detection — nothing will fail CI if one of these silently changes. This document's enumeration is the only thing standing between an incidental change and a broken consumer; when changing any of the source files referenced above, check whether the change touches something listed here.

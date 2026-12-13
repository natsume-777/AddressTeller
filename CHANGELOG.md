[日本語](./CHANGELOG.ja.md)

# Changelog

This file follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) format.
Versioning follows [Semantic Versioning](https://semver.org/).
While the version is `0.x`, breaking changes may land in a minor release; each one is marked **BREAKING** below. From `1.0.0` onward the guarantees in [Compatibility Policy](Documentation~/compatibility.md) apply: breaking changes are limited to major releases and are preceded by at least one release marking the affected API `[Obsolete]`.

## [Unreleased]

### Added

- `Tools/AddressTeller/Remove Entries for Missing Assets...` menu item. It lists the Addressables entries whose asset
  no longer exists, across all groups (including groups AddressTeller does not own), and removes them after a
  confirmation dialog. An asset counts as missing when `AssetDatabase.GUIDToAssetPath` returns an empty path, or when
  `AssetPathToGUID` with `OnlyExistingAssets` returns an empty string or a different GUID. Before it asks, it lists
  every entry (group, GUID, address, cached path) in the Console; the dialog shows the first 20 and warns more
  strongly when there are 10 or more entries or they span several groups. Before removing anything, it saves a
  snapshot to `SnapshotFolder/Clear/`, and it logs each removed entry as a Warning, including its group, address, and
  labels. An entry is kept if its asset has come back
  by the time of removal. The command first calls `AssetDatabase.Refresh()` so that files added or changed outside
  Unity are imported before it decides (with auto-apply on import ON, that refresh can trigger the automatic apply on import, which writes changes; `Undo Last Apply` and Snapshot Manager Restore refresh the same way and say so in their dialogs),
  and stops if scripts are compiling afterwards. An entry whose file and `.meta` are on disk but not imported yet
  is not treated as missing; the Console log says how many were skipped that way. The dialog warns when
  `Packages/manifest.json` lists packages that are not resolved, because their assets look missing.
  The menu aborts when the same GUID has entries in two or more groups. Use it when an asset
  was deleted together with its `.meta` file and recreated at the same path with a new GUID: the old entry keeps the
  same address, and the `DuplicateAddress` report does not go away on its own. Cancel the dialog if a branch switch is
  in progress, and install or fix any unresolved package first. Git LFS files that are not fetched yet remain as
  broken assets with their GUID, so they are not listed. See [Apply & Operations: Troubleshooting](Documentation~/operations.md#troubleshooting).
- `AddressTellerAutomation` (namespace `AddressTeller.Editor`): a static facade for driving AddressTeller from code that
  runs in the Editor, such as an AI agent or a script. Every operation returns an `AddressTellerOperationResult`
  (`ToJson()`, `SchemaVersion` 1) and never throws: a precondition that is not met is `Refused` with a `RefusalReason`,
  an unexpected exception is `Failed`. Methods must be called on the main thread, and each operation that returns a
  result, except `RefreshAssetDatabase`, takes an optional `detailLimit` that cuts the detail arrays of the result (the counts stay totals; `Truncated` says when something
  was cut).
  - Read operations, which never write: `Validate` (its `Details.CheckExitCode` is the exit code `CheckCLI` returns for
    the same state), `ListUnmatchedAssets`, `PreviewAssets`, `PreviewGroup`, `PreviewRule`, `Explain`, `ListSnapshots`,
    `CompareSnapshots` and `CompareSnapshotWithCurrent`.
  - Two-step operations: `ApplyAll`, `UndoLastApply`, `ClearAll`, `RestoreSnapshot`, `RemoveUnusedManagedLabels`,
    `RemoveEntriesForMissingAssets` and `DeleteSnapshot`. Without `planId` they are a preview: nothing is written, and
    the result carries a `PlanId`. With the `PlanId` of that preview they compute the plan again and execute it only
    if it is the same; otherwise they are `Refused` with `PlanMismatch` and return the new plan with a summary of how it
    differs. A `PlanId` is a check, not a human's approval. `ClearAll` and `RemoveEntriesForMissingAssets` save a
    snapshot under `SnapshotFolder/Clear/` first; `ApplyAll` saves one under `SnapshotFolder/Auto/` when
    `AutoSnapshotBeforeApplyAll` is on, so that `UndoLastApply` can return to it. Only an executing call writes
    `Library/AddressTeller/LastOperationResult.json`, so a result whose return value was lost can be recovered.
  - `SaveSnapshot` (adds a snapshot file, takes no `planId`), `RefreshAssetDatabase` (imports files changed outside the
    Editor; a single step, because importing can trigger Auto-apply on import), `GetLastResultJson` (reads the
    last-result file) and `Describe` (returns the operations, the vocabulary of `Outcome` and `RefusalReason` with a
    recommended action for each, the workflow and the settings that matter, as JSON; English only and not part of the
    compatibility contract).
  - The result type and its parts, and the vocabularies `AddressTellerOutcomes` and `AddressTellerRefusalReasons`, are
    public. `Outcome` and `RefusalReason` are open vocabularies (see the
    [Compatibility Policy](Documentation~/compatibility.md#10-automation-api-result-json)).
  - See [Automation API](Documentation~/automation.md) for the safety model, the recommended workflow, how to recover a
    result, how to undo each operation, and an example with the Unity CLI.
- The Snapshot Manager window has a **Delete** button. After a confirmation dialog it deletes the selected snapshot
  file (and its `.meta` when the snapshot folder is inside `Assets/`) and logs it as a Warning. Automatic snapshots can be
  deleted this way too; the dialog says that deleting the newest one makes `Undo Last Apply` go back to an older
  state. An open Snapshot Manager window also refreshes its list when the automation API saves or deletes a snapshot.

### Changed

- **BREAKING**: When Addressables has no writable group (for example it only has read-only groups), AddressTeller no
  longer creates a "Default Local Group". `GroupDefault()` is now resolved with the same selection as
  `AddressableAssetSettings.DefaultGroup` but without its side effects: reading that property creates a group when no
  writable one exists, and it was read whenever a `GroupDefault()` rule was evaluated (including by `Validate`,
  `CheckCLI` and the previews) and by the Project Settings page, so a dry run could write to the project. In that state, an
  asset a `GroupDefault()` rule matches is now reported as `ValidationStatus.DefaultGroupUnavailable` (`IsOk=false`) and
  nothing is written for it. For a project in that state where a `GroupDefault()` rule matches an asset, `CheckCLI` now exits with
  code 2 instead of 0 or 1, and `ApplyAllCLI` / `ApplyWithValidateCLI` exit with code 2 instead of 0. `DefaultGroupUnavailable`
  is blocking, so Apply with Validate (menu and CLI) and `AddressTellerAutomation.ApplyAll` with `validateFirst` true (the
  default) stop the whole run, not just the affected asset. A project that
  has at least one writable group is not affected. If you hit this, create a writable group in the Addressables Groups window.
- **BREAKING**: With `AutoCreateMissingGroups` on and no writable group to copy from (the same state as above), `Apply`
  can no longer create a missing group, so it reports `ValidationStatus.GroupCreationFailed` and writes nothing for the
  affected assets; before, it first created a "Default Local Group" to copy from. The dry run now says the same: `Validate`,
  the menu previews, Explain and `CheckCLI` report `GroupCreationFailed` (`IsOk=false`) instead of
  `GroupWillBeCreated` (`IsOk=true`, a notice). For a project in that state where a rule naming a group that does not
  exist matches an asset, `CheckCLI` now exits with code 2 instead of 1, and `ApplyAllCLI` / `ApplyWithValidateCLI` exit with code 2
  instead of 0. `GroupCreationFailed` is blocking, so Apply with Validate (menu and CLI) and
  `AddressTellerAutomation.ApplyAll` with `validateFirst` true (the default) stop the whole run, not just the affected asset. Create the group by hand, or a writable group to copy from.
- `Undo Last Apply` goes back to the latest snapshot in `SnapshotFolder/Auto/` whoever took it. An execution of
  `AddressTellerAutomation.ApplyAll` saves into the same folder, so after one, `Undo Last Apply` from the menu goes back
  only to the state before that run, and the API's snapshots count toward `AutoSnapshotRetention` like the menu's
  (10 by default).
- `MaxStaleRemovalsPerRun` does not stop a `PlanId`-confirmed `AddressTellerAutomation.ApplyAll`: its preview reports
  the count (`Details.StaleRemovalCount`) and `Details.ExceedsConfiguredLimit` instead, and the limit stays a safety
  valve for the non-interactive paths.
- `AddressTellerExplainReport`, `AddressTellerExplainAsset` and `AddressTellerExplainRule` are public again, as the types behind
  the `Explain` operation's result.

### Fixed

- Snapshot Restore and `Undo Last Apply` no longer recreate entries for GUIDs whose asset does not exist. They used
  to call `CreateOrMoveEntry` for such GUIDs, which created a `ReadOnly` placeholder entry when the path could not be
  resolved, and a normal entry when the asset had only just been deleted. Such entries are now skipped and reported
  in the issues list (with a hint to restore again once the asset is back; an asset that is on disk but not
  imported yet is reported with a different message asking you to refresh and restore again). Restore from the
  Snapshot Manager and `Undo Last Apply` call `AssetDatabase.Refresh()` before their confirmation dialogs. This is an observable behavior change: a restore that used to bring back an entry for a
  deleted asset now leaves it out and reports it.
- The `Undo Last Apply` confirmation dialog counted entries that are skipped (not added or changed) in its totals.
  The skipped count is now shown on a separate line, and its completion log reads `X of N entries` the same way.
- The Snapshot Manager's Restore completion message counted skipped entries as restored. It now reads
  `Restored X of N entry/entries`.
- When an asset that collides on an address no longer exists, the `DuplicateAddress` message says so and points to
  `Tools/AddressTeller/Remove Entries for Missing Assets...`.
- The result window's **Apply with this content** button (reached through the "Details" button of the
  Apply All / Apply with Validate confirmation dialog) now recomputes the plan when it is pressed and applies only if it is the
  same as the one the window shows. Before, it applied whatever the project looked like at the click, so a change made
  while the window was open was applied without being shown. If something changed, nothing is written and the window
  is reopened with the current content (or, when nothing is left to apply, a message says so). A rule whose address
  depends on something that changes between evaluations, such as the time or a random number, never gives the same plan
  twice, so it cannot be applied from this button.

## [0.8.0] - 2026-11-14

### Added

- `AddressCandidate.Labels`: a new public read-only property holding the labels produced by the rule that
  produced that candidate (never null). They are written only if that candidate wins.
- Rules now declare the folders their conditions depend on, and AddressTeller checks that they exist.
  `AssetCondition.Folders` (and the optional `folders` constructor argument) and `AddressRuleEntry.DeclaredFolders`
  hold the declaration. `Match.InFolder` declares its folder, `Match.Glob` declares the folder (for the existence
  check only, never as a scope of the unmatched list) made of the
  whole path segments before its first wildcard (a pattern starting with a wildcard declares nothing), and
  `And()` / `Match.All()` take the union. A condition built from a raw lambda declares nothing and is never
  reported. See [Writing Rules: Declared Folders](Documentation~/writing-rules.md#declared-folders).
- `AddressRuleEntry`'s public constructor gained an optional trailing `declaredFolders` argument.
- `Match.InFolderByGuid(guid, recursive = true)`: like `Match.InFolder`, but identifies the folder by asset GUID
  so the rule survives the folder being moved or renamed. A GUID that does not resolve to a folder matches
  nothing and is reported.
- `ValidationStatus.DeclaredFolderMissing` (`IsOk=false`, `IsBlocking=true`, `Context` is null): a declared
  folder does not exist. Reported once per folder by `ApplyAll`, `ValidateAll`, and `BuildPredictedSnapshot`.
  While one is present, stale entry cleanup (including deleted-asset follow-up) is suspended for that run, the
  same as when a rule's `Configure()` fails. `ValidationStatus.DeclaredFolderCaseMismatch` (`IsOk=true`): a
  declared folder exists but differs from the declaration only in letter case; a non-blocking notice. The
  automatic apply on import caches the check between domain reloads and re-checks a folder only when it, or a
  folder above it, is created, deleted, moved, or renamed.
- `AddressTellerSettings.MaxStaleRemovalsPerRun` (JSON key `_maxStaleRemovalsPerRun`, default `0` = unlimited;
  "Max stale removals per run" in Project Settings, under "Remove unmatched entries"): a safety valve for
  stale entry removal. When a run of `AddressTellerService.ApplyAll` (the automatic apply on import,
  `ApplyAllCLI`, and `ApplyWithValidateCLI` included) would remove more entries than the limit (entries no rule matches anymore plus entries with a structurally invalid
  path), it removes none of them and reports one `ValidationStatus.StaleRemovalLimitExceeded`
  (`IsOk=false`, `IsBlocking=true`, `Context` is null) with the count, the limit, and the first few paths.
  The `Apply All` / `Apply with Validate` menu items (their confirmation dialog shows the removals first) and the
  follow-up for deleted assets are not limited. The CLI report lists the status under Issues and leaves the
  held-back removals out of the Removed drift. See [Apply & Operations: Project Settings](Documentation~/operations.md#project-settings).
- `ValidationStatus.AssetTypeUnresolved` (`IsOk=true`, `Context` is null): an asset has a GUID but
  `AssetDatabase.GetMainAssetTypeAtPath` could not resolve its type (for example, a script it depends on is
  missing). No rule can be evaluated for it, so it used to be skipped silently (and an existing entry for it
  is not removed by stale entry cleanup); `ApplyAll`, `ValidateAll`, and
  `BuildPredictedSnapshot` now report it as a non-blocking notice naming the asset path.
- `AddressTellerSettings.RemoveStaleManagedLabels` (JSON key `_removeStaleManagedLabels`, default `false`;
  "Remove stale managed labels" in Project Settings): when `Apply All` writes an entry, it removes the labels
  AddressTeller itself wrote earlier that no rule produces for that asset any more, instead of leaving them on
  the entry forever. "AddressTeller wrote it" is decided by a new label ledger,
  `ProjectSettings/AddressTellerLabelLedger.json`, which records the name of every label AddressTeller writes
  (meant to be version-controlled with the settings file); a label whose name is not in the ledger is never
  touched. The ledger holds names only, so a same-named label you added by hand to an entry AddressTeller writes
  is removed too when no rule produces it for that asset. Each removal is logged as a warning; the
  `Apply All` menu item's automatic snapshot can restore them. The label definitions stay in Addressables;
  the new `Tools/AddressTeller/Remove Unused Managed Labels...` menu item (with a confirmation dialog) deletes
  the ones that are in the ledger and used by no entry. The dry-run shows the removals as changed entries.
  While the setting is off, `ValidationStatus.StaleManagedLabelKept` (`IsOk=true`, `Context` is set) reports,
  once per asset, a label that would be removed; `ValidateAll` and `BuildPredictedSnapshot` produce it, not
  `ApplyAll`. A ledger that exists but cannot be read is handled like a broken settings file: AddressTeller
  refuses to run, and the service entry points return `ValidationStatus.SettingsUnavailable` naming the ledger.
  The ledger is created by the first `Apply All` that writes a label, whether or not the setting is on. No label is
  removed in a run where a rule's `Configure()` failed or a declared folder is missing, or from an asset for
  which a rule threw; which names count as AddressTeller's is fixed when the run starts, and the run records
  its labels in the ledger once at the end. If that write fails, `ValidationStatus.LabelLedgerWriteFailed` (`Context` is null) is reported
  instead of aborting the run. It is blocking (`IsOk=false`, `IsBlocking=true`) while `RemoveStaleManagedLabels`
  is on, and a non-blocking notice (`IsOk=true`, so the exit code is unaffected) while it is off. The `Apply All`
  confirmation dialog shows how many entries would lose labels; `MaxStaleRemovalsPerRun` does not limit them.
  See [Apply & Operations: Project Settings](Documentation~/operations.md#project-settings).
- Rule unit tests can now ask what a set of rules decides for an asset, not just what one rule's `Configure()`
  registered. `RuleInspector.Evaluate(rules, context)` returns a `RuleOutcome` (`Kind`, `GroupName`,
  `UsesDefaultGroup`, `Address`, `Labels`, `WinningRule`, `Messages`) using the same winner selection and label
  rules as `Apply`, `Validate`, and the dry run; `RuleOutcomeKind` is `None`, `Address`, `LabelsOnly`,
  `Conflict`, `InvalidAddress`, or `BlockedByRuleError`. `RuleInspector.Verify(rules, expectations)` checks a
  table of `RuleExpectation` rows (`Path`, `Type`, `IsFolder`, `Kind`, `Group`, `UsesDefaultGroup`, `Address`,
  `Labels`; unset properties are not checked) and returns one message per failing row, empty when all pass. It
  returns messages instead of asserting, so `AddressTeller.Core` still needs no test framework. Group existence
  and the project's default group name are outside what it can check. A `Configure()` that throws propagates, as with
  `Collect`. The `Rule Unit Test Helper` sample now drives its tests from an expectation table. See
  [Writing Rules: Testing](Documentation~/writing-rules.md#testing).
- `AssetCondition.Or(AssetCondition)`, `AssetCondition.Not()`, `Match.Any(params AssetCondition[])`, and
  `Match.WithExtension(params string[])` for composing conditions. The description of a composed condition is
  built automatically, as `(A OR B)` or `NOT A`. `Or` and `Match.Any` take the union of the operands' declared
  folders. `Not` keeps them for the existence check but does not treat them as a scope when listing unmatched
  assets. `WithExtension` declares no folders and throws `ArgumentException` for an argument that is not a single
  file extension (for example `*`, `p ng`, or `png.jpg`).
- `AssetCondition.And(AssetCondition, string)`, the `AssetCondition(AssetCondition, string)` constructor, and
  `Where(AssetCondition, string)` on `IAddressRuleGroupBuilder` and `ILabelRuleBuilder`. A `Match.*` condition
  given a description keeps the folders it declares (see Changed).
- `IAddressRuleGroupBuilder.OverriddenBy<TRule>()` declares that a rule's address is intentionally overridden
  by the rule class `TRule` through `Order`. `RuleOverlap` (`OverriddenRule`, `OverridingRule`, `Count`,
  `ExamplePaths`, `IsDeclared`) is a pair of rule classes whose addresses overlap on some assets.
  `DryRunResult.Overlaps` lists these pairs, and `DryRunResult.UnmatchedInDeclaredFolders` lists the assets under
  a declared folder that no rule matched. JSON reports gain `Overlaps[]` and `Unmatched[]` (`AddressTellerReport.Overlaps`,
  a list of the new public type `AddressTellerReportOverlap` with `OverriddenRule`, `OverridingRule`, `Count`,
  `Declared` and `ExamplePaths`; and `AddressTellerReport.Unmatched`); `SchemaVersion` stays `1`.
- `AddressTellerSettings.StrictRuleOverlaps` (JSON key `_strictRuleOverlaps`, default `false`; "Strict rule overlaps" in
  Project Settings). When on, an
  overlap not declared with `OverriddenBy<TRule>()` is reported once per pair of rule classes as
  `ValidationStatus.UndeclaredRuleOverlap` (`IsOk=false`, `IsBlocking=true`, `Context` is null). Apply with Validate
  aborts on it, and `CheckCLI` and `ApplyWithValidateCLI` exit with code 2. Apply All does not validate, so it does
  not enforce the setting, and `ApplyAllCLI` logs one warning instead. When the diff is empty and the only issues
  are undeclared overlaps, Apply All reports "No changes detected".
- `ValidationStatus.RuleMatchedNothing` (`IsOk=true`): a rule that can assign an address matched no asset in a
  whole-project scan. It is reported once per rule by `ValidateAll`, `CheckCLI`, and the Apply All and Apply with
  Validate menu items. It stops nothing.
- `CheckCLI -addressTellerFailOnUnmatched`: exit code 2 when an asset under a folder some rule declares is matched
  by no rule. Unmatched is judged by rule outcome, not by whether the asset already has an entry, so with
  `CleanupStaleEntries` off, an asset that keeps a stale entry can also fail the run. Other CLI entry points ignore
  the flag with a warning. Without the flag, unmatched assets are report-only. `AddressTellerCliArgs.FailOnUnmatched`
  exposes the parsed flag, and `AddressTellerReportWriter.ToJUnitXml` and `WriteToFile` gained an optional trailing
  `treatUnmatchedAsFailure` argument (default `false`) that makes the `unmatched` testcase carry a `<failure>`.
- Assets under declared folders that no rule matched are reported, not treated as a failure: a rule narrowed by
  type or extension leaves the rest of its folder unmatched by design. They are shown in a new Unmatched tab of the
  Result Window (the dry-run preview, and the Validate menu when it opens for issues; Validate does not open
  the window for unmatched assets alone); in one Info console line from the menu items and CLI entry points; by
  the automatic apply on import as one Info line naming the first few newly unmatched imported assets (a path is
  reported once until it stops being unmatched, is moved or deleted, or the Editor reloads its domain); and as an
  `unmatched` testcase in the JUnit report, which carries a `<failure>` only with `-addressTellerFailOnUnmatched`
  (with the flag, `CheckCLI` also logs the line as an error). Only `Match.InFolder` / `Match.InFolderByGuid` declare
  a scope for this list; the fixed prefix of `Match.Glob` is checked for existence but never counts as one.
- `Tools/AddressTeller/Show Unmatched Assets` menu item (`AddressTellerMenu.ShowUnmatchedAssets`): a read-only way to
  list every unmatched asset in the Result Window's Unmatched tab. It opens no window when there are none, and when
  the list may be incomplete (a duplicate asset entry, a rule that failed to configure, a missing declared folder, or
  unavailable settings) it says so in one Console line instead of reporting zero. The Console lines and the import
  line point to it.
- Incremental apply (`ApplyAll(paths)`, including the automatic apply on import) now detects `DuplicateAddress`
  between the addresses it assigns and other assets. See Changed.

### Changed

- With `CleanupStaleEntries` on, `ApplyAll` now carries out all stale entry removals (no-longer-matched entries
  and structurally-invalid-path entries) together at the end of the run instead of one asset at a time. If the
  run is cancelled, nothing is removed.
- **BREAKING**: A rule that references a folder that does not exist through `Match.InFolder` or `Match.Glob`
  (a typo, or a folder that was moved or deleted) is now reported as `ValidationStatus.DeclaredFolderMissing`,
  a blocking issue. Such a rule never matched anything before, so projects that carried one silently now see:
  `CheckCLI` / `ApplyWithValidateCLI` exit with code 2 instead of 0, `ApplyAllCLI` still writes everything
  else but then also exits with code 2, Apply with Validate in the menu aborts,
  and, with `CleanupStaleEntries` on, stale entry cleanup is suspended for every run while the folder is
  missing. Fix the folder path, or, if the dead reference is intentional, write the condition as a raw lambda
  (`Where(ctx => ctx.IsInFolder("..."))`), which declares no folder and is never reported.
- **BREAKING**: Labels are now written only from the winning address rule and from label-only rules
  (`AnyGroup()`, or a `Group()` rule with no `Address()`). Previously, every matching rule's labels were
  written to the asset, so a broad low-priority rule's labels were also stamped onto assets that a narrower
  higher-priority rule had taken over. Now the labels of an address rule that loses on `Order` are not
  written. Labels of label-only rules are still written whenever they match, regardless of which address
  rule wins; no label is written when the asset is a conflict (`ConflictingAddress`) or blocked by a rule
  error (`BlockedByRuleError`), as before. Labels already on an entry are still not removed by default (see
  `AddressTellerSettings.RemoveStaleManagedLabels` above for the opt-in). If you relied
  on a broad rule's label appearing on assets that another rule won, move that label into a separate
  `AnyGroup()` rule. Labels that an earlier `Apply All` already put on an entry are not stripped. The Explain window now marks a losing rule's labels as not
  applied. See [Design Decisions: Labels Follow the Winning Rule](Documentation~/design-decisions.md#labels-follow-the-winning-rule).
- **BREAKING**: `AddressTellerService.ApplyAll(paths)` (the incremental apply, including the automatic apply on
  import, and the apply step of the CLI and menu entry points) now checks the addresses it assigns in the run
  against every entry already in Addressables. A collision is returned as `ValidationStatus.DuplicateAddress`
  (`IsOk=false`, `IsBlocking=false`), and the automatic apply on import logs it with `Debug.LogError`. The write
  still happens. Code that uses `!IsOk` to decide that an apply failed will now see a failure for a run whose
  writes succeeded. Before this release `ApplyAll` never returned `DuplicateAddress`; only `ValidateAll` and the
  dry-run did.
- `ValidateAll` and the dry-run (`BuildPredictedSnapshot`) now also return `IsOk=true` notices:
  `RuleMatchedNothing`, `AssetTypeUnresolved`, `DeclaredFolderCaseMismatch`, and `StaleManagedLabelKept`
  (`UnmatchedEntryKept` was already returned). Code that treats `Count == 0` as "no issues" will see these.
  `!IsOk` is unaffected.
- Code written against 0.7.1 as `Where(<Match condition>, "text")`, `.And(<Match condition>, "text")`, or
  `new AssetCondition(<Match condition>, "text")` now resolves, when recompiled, to the overloads that keep the
  condition's declared folders. The description text is the same, but the folders now take effect, so a declared
  folder that does not exist is reported as `DeclaredFolderMissing` (see the BREAKING entry above).

## [0.7.1] - 2026-10-03

### Fixed

- `ValidationStatus.DuplicateAssetEntry` (added in 0.7.0): its error message, XML
  doc, and the documentation in `compatibility.md` and `operations.md` incorrectly
  assumed that Addressables does not deduplicate entries across groups. The error
  message previously told users to remove extra entries from the Addressables Groups
  window and run AddressTeller again. However, the Groups window's deletion may remove
  a different entry than the one right-clicked. The message now tells users to note
  each entry's address and labels, then delete all duplicate entries from every group
  listed, then re-add the asset or run AddressTeller again. The documentation has been
  corrected to clarify that Addressables may drop a duplicate on import but this is
  not guaranteed, and which entry is the asset's actual entry (address, labels, and
  manual edits) and which one survives or is looked up is determined by factors other
  than your rules (e.g. group order).

## [0.7.0] - 2026-09-24

### Added

- `ValidationResult.IsBlocking`: a new public property exposing whether a single validation result should
  abort a write. Defined as `!IsOk && Status != ValidationStatus.DuplicateAddress` — this is now the
  single source of truth for that judgment; internal logic that needs it (Apply with Validate's abort
  check, the Apply-side CLI exit code, JUnit failure classification) reads this property instead of
  re-deriving the same condition in multiple places. Apply All (without a preceding Validate pass) never
  reads it, since it has no dry-run issues to abort on. `CheckCLI`'s exit code is unaffected: it
  intentionally keeps using `!IsOk` alone, since it has no write to abort.
- JSON report: `Issues[]` entries now include `Blocking` (mirroring `ValidationResult.IsBlocking`) and
  `Ok` (mirroring `ValidationResult.IsOk`) boolean fields for the issue each entry was built from —
  together they let a consumer tell whether a given issue is counted toward exit code 2 by `CheckCLI`
  (which uses `!Ok`) or by the Apply CLIs (which use `Blocking`, with the dry-run caveat noted on
  `Blocking`'s own doc). Neither field reproduces the actual exit code by itself: `CheckCLI`'s exit 1 also
  depends on `Drift[]`, and the real exit code for any run is `Summary.ExitCode`. `SchemaVersion` stays `1`
  (additive keys).
- `ValidationStatus.SettingsUnavailable`: a new status returned when the settings file cannot be loaded.
  `AddressTellerService.ApplyAll`/`ValidateAll` and `AddressTellerSnapshotService.BuildPredictedSnapshot`
  now gate on the settings file at their core overload and, on failure, return this status as the sole
  entry in the result instead of silently running with default values. `AddressTellerService.RemoveEntriesForDeletedAssets`
  does not return `ValidationResult`s, so on the same failure it logs an error and returns an empty list
  instead. All of these gates are silent otherwise — logging remains the responsibility of the entry point
  that calls them (menus, CLI, the Postprocessor), which were already gating before this change.
- Project Settings: a "Back Up Broken File (.bak) and Recreate with Defaults" button now appears whenever
  the settings file cannot be loaded. After a confirmation dialog (it resets every setting to its default,
  including "Auto-apply on import" and "Remove unmatched entries"), it backs up the broken file — under a
  timestamped name, so recovering more than once does not overwrite an earlier backup — and writes a
  fresh, valid file at default values. If the file turns out to already be readable by the time the button
  is clicked (fixed by something else in the meantime), it is left untouched and no backup is made. All
  setting fields are disabled while the file is unreadable, since every setter now throws in that state
  (see Fixed below) rather than accepting input it cannot save.
- `ApplyAllCLI`/`ApplyWithValidateCLI`/`CheckCLI`/`ClearCLI` now log a one-line Info message when no
  settings file exists yet (`No settings file; using defaults.`), so a CI run relying on defaults has a
  visible confirmation of that instead of silence. Project Settings shows the same information inline.
  The automatic Apply on import (Postprocessor) intentionally does not log this, to avoid a line on every
  import in projects that run on defaults on purpose.
- `ValidationStatus.UnmatchedEntryKept`: a new non-blocking notice status (`IsOk` is always true) reported
  by `ValidateAll` and every caller of `BuildPredictedSnapshot` (`Validate`, `Apply with Validate`,
  `CheckCLI`, the Preview windows) while `CleanupStaleEntries` is off. It flags an owned-group entry that
  would have been removed if `CleanupStaleEntries` were on — either no longer matched by any rule, or with
  a structurally invalid path — so the effect of turning the setting on is visible before you opt in. The
  Console logs a single count line instead of one line per entry; the full list is always available in the
  Result Window and in a JSON/JUnit report. The incremental apply from `AddressTellerPostprocessor` does
  not report this status.
- `ValidationStatus.BlockedByRuleError`: a new blocking status (`IsOk=false`, `IsBlocking=true`) reported
  when a single winning address candidate was chosen for an asset (no tie) but an address-producing rule at
  an `Order` equal to or lower than (i.e. as high or higher priority as) the winner's threw while being
  evaluated for that asset. This is usually a different, higher-or-equal-priority rule than the winner, but
  it can also be the winning rule itself (its `AddressSelector` succeeded but a later `LabelSelector` on the
  same rule chain threw). Nothing is written for that asset — neither the winning address nor any labels
  from any matching rule. `ApplyAll`, `ValidateAll`, and `BuildPredictedSnapshot` all report it identically,
  since they share the same underlying evaluation. A `RuleError` entry for the throwing rule is always
  reported alongside it in the same result list — the `RuleError` is the cause, `BlockedByRuleError` is the
  effect on that asset's write. The Explain window shows the same information in UI form: the throwing rule
  appears as its own `[Error]` row, and the asset's conclusion reads "Blocked by rule error". The Explain
  window's `[Match]` row for the address candidate that would have won now says so explicitly instead of
  showing `(adopted)` when the write was actually blocked; for a status this row can't attribute to a rule
  exception either way (`GroupNotFound`, `InvalidAddress`, `DefaultGroupUnavailable`, etc.) it shows a neutral
  "not written" note instead, rather than implying a rule exception was the cause. The Console logs a single
  count line for `BlockedByRuleError` (as `LogError`, since it is a problem) instead of one line per asset,
  the same pattern already used for `UnmatchedEntryKept` — one rule exception can block many assets at once.
  The `ValidationResult.Message` for this status names only the blocking rule(s) and their `Order`, not the
  exception text itself, since that text is already carried by the paired `RuleError` entry.

- `ValidationStatus.DuplicateAssetEntry`: a new blocking status (`IsOk=false`, `IsBlocking=true`) reported
  when the same asset (GUID) has an entry in two or more Addressables groups at once — a state Addressables
  itself does not deduplicate across groups, so it can persist once it exists (for example after a VCS
  merge combines two branches that each added the same asset to a different group). `ApplyAll`,
  `ValidateAll`, and `BuildPredictedSnapshot` now detect this before evaluating or writing anything for any
  asset that run, and return only `DuplicateAssetEntry` entries (one per duplicated asset, naming the
  groups/addresses involved) instead of evaluating rules against a state that has no well-defined single
  entry per asset. `RemoveEntriesForDeletedAssets` does the same but, since it cannot return
  `ValidationResult`s, logs the same information as an error and removes nothing that run instead. The
  Explain window is unaffected and keeps working per-asset as usual.

### Changed

- **BREAKING**: Every settings property setter (and `SetRuleEnabled`) now throws
  `InvalidOperationException` if the settings file cannot currently be loaded, instead of silently
  overwriting it with default or stale values. This is a side effect of routing every setter through a
  single write path (`AddressTellerSettingsAsset.Mutate`) — see Fixed below for what that path actually
  changes about saving.
- **BREAKING**: `CleanupStaleEntries` ("Remove unmatched entries") and `PostprocessEnabled` ("Auto-apply on
  import") now both default to `false`, instead of `true`. To keep the previous behavior, turn both on in
  `Project Settings > AddressTeller`. See [Quick Start](README.md#quick-start) for the recommended order to
  turn them on when adopting AddressTeller from scratch.
- **BREAKING**: `IAddressRuleBuilder.Group(groupName)` now throws `ArgumentException` if `groupName`
  contains `/` or `\`, instead of silently accepting a name Addressables would never actually produce.
  Addressables replaces those characters with `-` when it creates or renames a group, so a rule
  referencing the un-replaced name could never match — with **Auto-create missing groups** on, this used
  to create a fresh, unintentionally duplicated group on every run instead of ever matching. Rules that
  already reference a name without `/` or `\` are unaffected.
- **BREAKING**: When an address-producing rule throws while evaluating an asset, and its `Order` is equal
  to or lower than the actual winner's, `Apply`/`ApplyAll` no longer silently writes that lower-priority
  winner's address for that asset — it now writes nothing and reports `ValidationStatus.BlockedByRuleError`
  alongside the `RuleError`. Previously, only the throwing rule was reported and the lower-priority
  candidate's address was written as if the higher-priority rule had never matched. A winner with strictly
  higher priority (a lower `Order`) than the rule that threw is never blocked by this — the rule that threw
  could never have outranked it anyway — and a label-only rule's exception (no `Address()` call) never
  blocks a write this way, regardless of its `Order`.
- **BREAKING**: `ClearCLI` now exits with a new code, 2, when the same asset has an entry in two or more
  Addressables groups at once (`ValidationStatus.DuplicateAssetEntry`), before saving the pre-clear
  snapshot or removing anything. See [Compatibility Policy: Exit
  Codes](Documentation~/compatibility.md#4-exit-codes).

### Fixed

- Every settings property setter (and `SetRuleEnabled`) now writes through a single path
  (`AddressTellerSettingsAsset.Mutate`) that reloads the file first if it changed on disk since it was
  last read (e.g. after a `git pull`), applies the change to a copy, and only replaces the in-memory value
  once the write to disk has actually succeeded. Previously a setter could overwrite a file that had
  changed on disk with a stale in-memory copy, and a failed write left the in-memory value changed while
  the file on disk stayed unchanged — a growing gap between what the settings API reports and what is
  actually saved. The no-op check this path uses (skip writing when a setter is assigned the value it
  already has) compares values before either side has the settings-file marker filled in, so assigning a
  property its already-default value while no settings file exists yet still does not create one.
- Project Settings: a setter call that fails to write to disk (rather than being rejected outright by the
  load gate) no longer leaves the changed control showing a value that was never actually saved — the same
  revert-and-log handling that already covered the gate-failure case now also covers write failures.
- The automatic Apply on import (Postprocessor) no longer logs the same settings-file error on every
  single import while the settings file stays broken — it now logs once and stays quiet until the file
  changes (or the error itself changes). Every other entry point (menus, CLI) still logs on every run, as
  before.
- Save Snapshot, the Snapshot Manager window's Refresh, and Apply from the result window's "Apply with
  this content" button (the path that bypasses the Apply All / Apply with Validate dialog) now also stop
  if the settings file cannot be loaded, instead of silently proceeding with default values. The Snapshot
  Manager window shows an inline error and clears its list in that case; the Apply path also shows a
  dialog explaining the abort, since closing that window on click could otherwise be mistaken for a
  successful apply.
- Label-only rules (`AnyGroup()`, or a `Group()` rule with no `Address()`) no longer write labels to an
  entry, or its group, that is read-only. `AddressableAssetSettings.SetLabel` does not itself check for
  this, so previously a label-only rule could add a label to a read-only entry. AddressTeller now treats
  a read-only entry or group as owned by something else and leaves it alone, the same way it already does
  for an asset with no entry at all — Apply and Predict both skip silently in this case (no report). This
  applies only to label-only rules; an address rule (`Group()` with `Address()`) still moves an entry via
  `CreateOrMoveEntry`, which clears `ReadOnly` as an existing, unchanged side effect (unaffected by this
  change).
- `SnapshotFolder` set to an empty or whitespace-only value no longer resolves to the project root.
  Assigning such a value through the setter (including the Project Settings "Snapshot folder" field, which
  goes through the same setter) now normalizes it to the default (`AddressTellerSnapshots`) before saving.
  If a settings file already on disk somehow contains an empty or whitespace-only `_snapshotFolder`, loading
  it normalizes the in-memory value the same way and logs a warning once, without rewriting the file.
- `ValidateAll`, `BuildPredictedSnapshot`, and the public `AddressTellerSnapshotService.Diff` no longer throw
  `ArgumentException` when the same asset (GUID) has an entry in two or more Addressables groups at once
  (see `ValidationStatus.DuplicateAssetEntry` above) — previously this state crashed evaluation with an
  unhandled exception instead of being reported, and `ApplyAll` silently moved whichever entry
  `AddressableAssetSettings.FindAssetEntry` happened to pick, discarding the other one without any record.
- Every `-executeMethod` CLI entry point (`CheckCLI`, `ApplyAllCLI`, `ApplyWithValidateCLI`, `ClearCLI`) now
  catches any exception that reaches it without being handled by one of its own documented branches, logs
  it, and exits with code 3 (environment error), instead of letting the Editor process exit with an
  unhandled-exception code that was indistinguishable from drift (exit code 1). See [Compatibility Policy:
  Exit Codes](Documentation~/compatibility.md#4-exit-codes).
- `Undo Last Apply` and Snapshot Restore (from the Snapshot Manager window) now also detect and abort on
  the same duplicate-asset-entry state described above, instead of proceeding into `Diff`/`Restore`, which
  would have acted on whichever of the duplicate entries `AddressableAssetSettings.FindAssetEntry` happened
  to find first.
- `Save Snapshot`, and the automatic snapshot `Apply All`/`Apply with Validate` take before running, now
  abort instead of writing a snapshot file that contains the same GUID twice — such a file could never be
  loaded back (`AddressTellerSnapshotService.LoadFromFile` explicitly rejects a duplicate GUID), so it was
  a snapshot that existed only to occupy a slot in rotation.
- `AddressTellerClearService.Clear` now removes each entry directly from the group it was found in
  (`AddressableAssetGroup.RemoveAssetEntry(entry)`) instead of by GUID
  (`AddressableAssetSettings.RemoveAssetEntry(guid)`, which resolves to whichever group is found first) —
  this only mattered when the same GUID had an entry in both a group being cleared and a group outside the
  clear's scope, where the GUID-based removal could remove the out-of-scope group's entry instead of the
  in-scope one. `Clear All Addresses & Labels...` and `ClearCLI` also now detect the duplicate-asset-entry
  state up front and abort before saving the pre-clear snapshot, for the same reason as Save Snapshot above.
- `AddressTellerPostprocessor` no longer logs the same duplicate-asset-entry state on every single import
  while it remains unresolved — it now logs once and stays quiet until the state changes (or is resolved),
  the same `OncePerDistinctFailure`-style policy already used for a broken settings file. It also no longer
  logs the same duplicates twice on an import that both changes and deletes assets (previously `ApplyAll`
  and `RemoveEntriesForDeletedAssets` each detected and logged the same state independently).
- `BundleDistributionSummarizer.Build` no longer throws when the snapshot it is given has more than one
  entry for the same GUID — it keeps the first entry for that GUID, the same fallback used by the public
  `AddressTellerSnapshotService.Diff`.

### Documentation

- Reworded "Auto-apply on import" in [Apply & Operations](Documentation~/operations.md) to state the
  actual default (off) up front instead of only mentioning that it can be disabled. Added the `ClearCLI`
  exit code 2 row (duplicate asset entry) and the unexpected-exception case to every CLI exit code table,
  matching [Compatibility Policy](Documentation~/compatibility.md). Added a note to the README about
  where rule classes must live: an assembly whose asmdef references `nunit.framework` is silently excluded
  from rule collection. Corrected the claim that the `Tests` folder is excluded from the distribution — it
  has no `~` suffix, so it is downloaded like the rest of the package on a git-URL install, but its asmdef
  requires `UNITY_INCLUDE_TESTS` to compile. Added guidance on whether to commit the snapshot folder to
  version control, and a note in Troubleshooting to record an entry's labels and address before removing a
  duplicate Addressables entry.

---

## [0.6.1] - 2026-09-23

### Fixed

- JUnit report: `CheckCLI` now attaches a `<failure>` to a Validation `<testcase>` only when its status has
  at least one `IsOk=false` result — matching `CheckCLI`'s own exit code 2 criteria, so a `DuplicateAddress`
  notice that only involves duplicates outside this run's writes (`IsOk=true`) does not get a `<failure>`.
  `ApplyAllCLI` and `ApplyWithValidateCLI` now attach `<failure>` only to a status that actually blocks
  Apply, matching their own exit code 2 criteria: a `DuplicateAddress` that does not block the write no
  longer produces a `<failure>` from these two, even when reported as `IsOk=false` — this matches 0.6.0's
  documented exit code contract, which already excluded `DuplicateAddress` from aborting Apply or affecting
  its exit code. `<testcase>` elements are still generated for every status present, as before (unchanged);
  only the presence of the nested `<failure>` element changes. Direct calls to the public
  `AddressTellerReportWriter.ToJUnitXml` / `WriteToFile` overloads are unchanged: they still attach
  `<failure>` unconditionally to every Validation `<testcase>`, regardless of `IsOk`.
- Snapshot auto-rotation: if `Auto-snapshot retention count` is manually edited in
  `ProjectSettings/AddressTellerSettings.json` to 0 or less, the safety snapshot `CaptureAndSave` had just
  saved before an apply runs could be deleted by the rotation that same call performs right after saving it
  — before Apply itself has even started — leaving `Undo Last Apply` unable to restore it. The count is now
  clamped to 1 on load (in-memory only; the JSON file is not re-written with the correction), and a
  `Warning` is logged. Values set via Project Settings UI are already constrained to 1 or more.

### Changed

- Project Settings UI: the empty-list message for "Managed Groups" now reflects the current ownership
  definition: groups targeted by enabled rules' `Address()` calls, not just `Group()` references. Added a
  note to `IAddressRuleBuilder.Group()`'s XML doc that Addressables replaces `/` and `\` in a group name
  with `-` when the group is actually created or renamed, so a `Group()` name containing either character
  may not match the group Addressables ends up with; changed the Writing Rules example accordingly
  (`BossAudio` instead of `Audio/Boss`).

### Documentation

- Documented that `Summary.Issues` counts every entry in `Issues[]`, including report-only notices that
  don't affect `Summary.ExitCode` — check `Summary.ExitCode` to tell whether a report represents a passing
  or failing run, not this count. The value itself is unchanged.
- Documented that the JUnit report is built from the pre-Apply dry-run result, not the actual execution
  result an apply's exit code is based on, so a status that can only be produced by actually performing a
  write (e.g. `ValidationStatus.EntryRejectedByAddressables`) can affect `ApplyAllCLI` / `ApplyWithValidateCLI`'s
  exit code without ever appearing in that run's JUnit output.
- Expanded the 0.6.0 upgrade guidance for the settings-storage change into a dedicated "Upgrading from
  0.5.x" note: a fuller list of the settings that reset to their defaults, what an early automatic apply
  on import can and cannot do before you get a chance to restore your values, and safeguards that don't
  depend on that timing. Also fixed inaccurate/incomplete notes for `ValidationResult.IsOk`, the
  label-only rule change, and `PostprocessOrder` (all BREAKING), and for the `TypeBasedRules` sample
  (not BREAKING).

---

## [0.6.0] - 2026-09-22

_Several entries below were corrected after this version's initial release — see [Unreleased](#unreleased)
above for what changed. The corrections only affect this document; 0.6.0's actual behavior is unchanged._

### Added

- Broad-rule-overridden-by-specific-rule address authoring: `AddressRuleBase.Order` now also acts as a
  priority when two or more matching rules produce an address for the same asset. See
  [Writing Rules: Address priority and conflicts](Documentation~/writing-rules.md#evaluation-rules-and-behavior)
  for an example.
- Cross-asset duplicate address detection: `Validate` / `Apply All` (and `CheckCLI` / `ApplyAllCLI` /
  `ApplyWithValidateCLI`) now report when two different assets resolve to the same address
  (`ValidationStatus.DuplicateAddress`), as an error or a non-blocking notice depending on whether
  AddressTeller itself would write one of the colliding addresses. See
  [Design Decisions: Address Priority and Conflicts](Documentation~/design-decisions.md#address-priority-and-conflicts).

### Changed

- **BREAKING**: `AddressRuleBase.Order` now doubles as an address priority, not just an evaluation order.
  When two or more matching rules produce an address for the same asset, the one with the lowest `Order`
  wins instead of it always being a conflict; it is only a conflict when the lowest-`Order` matches tie.
  If your project has assets that were previously reported as `ConflictingAddress` (and therefore never
  written), run Preview (dry-run) before the first `Apply All` after upgrading — those assets will now be
  written using whichever matching rule has the lowest `Order`, including via auto-apply on import if that
  setting is enabled. See
  [Design Decisions: Address Priority and Conflicts](Documentation~/design-decisions.md#address-priority-and-conflicts)
  and [Compatibility: Rule Authoring Behavior](Documentation~/compatibility.md#9-rule-authoring-behavior).
- **BREAKING**: Settings now persist to `ProjectSettings/AddressTellerSettings.json` instead of
  `ProjectSettings/AddressTellerSettings.asset`. The old `.asset` file is no longer read, and there is no
  migration from it: the first time this version runs against a project that does not yet have that
  `.json` file, every setting resets to its default — **Auto-apply on import** and
  **Remove unmatched entries** turn back ON if you had turned either off; every rule class you had
  disabled in the rule list becomes enabled again; **Snapshot folder** reverts to
  `AddressTellerSnapshots`, which can make `Tools/AddressTeller/Undo Last Apply` and
  `Tools/AddressTeller/Snapshot/Manage Snapshots...` unable to find snapshots saved under a different
  folder until you set it back; and **Auto-create missing groups** turns back OFF, which can turn a
  previously-working `Apply All` into a `GroupNotFound` error for a rule that relied on it. See
  **Upgrading from 0.5.x** below for what this reset can trigger and how to prepare for it. See
  [Settings Asset](Documentation~/compatibility.md#7-settings-asset).
- **BREAKING**: Ownership for every deletion-related operation — `CleanupStaleEntries`, the invalid-path
  entry sweep, deletion follow-up for deleted assets, `ClearScope.Managed` (including CLI
  `-addressTellerClearScope managed`), and the removable-entry filter in `Undo Last Apply` — is now
  determined by which groups a rule declares `Address()` for, not by every group referenced via
  `Group()`. Each of these now considers a narrower set of groups "managed": a `Group("X")` rule that
  hasn't called `Address()` yet no longer makes group `X` eligible. See
  [Design Decisions: Deletions Are Determined by Per-Asset Ownership](Documentation~/design-decisions.md#deletions-are-determined-by-per-asset-ownership).
- **BREAKING**: Label-only rules (`AnyGroup()`, or a `Group()` rule with no `Address()`) now add labels
  to an asset's existing entry regardless of which group it belongs to — previously, labels were only
  added when that group was referenced by some *enabled* rule's `Group()` call (a rule disabled in
  Project Settings did not count, and neither did a `GroupDefault()` reference left unresolved because
  `AddressableAssetSettings.DefaultGroup` was unavailable), including the label-only rule's own reference,
  if it made one and was itself enabled: an enabled `Group("X")` rule with no `Address()` already reached
  entries sitting in group `X` by virtue of that call alone. What it could not previously reach was an
  entry in a group no enabled rule referenced via `Group()` at all, or, for `AnyGroup()`, any entry
  outside that referenced set. If your project has such a rule, run
  Preview (dry-run) before the first `Apply All` after upgrading: entries in groups the rule previously
  couldn't reach will gain labels, including via auto-apply on import if that setting is enabled. See
  [Writing Rules: AnyGroup](Documentation~/writing-rules.md#anygroup).
- **BREAKING**: `ApplyAllCLI` / `ApplyWithValidateCLI` no longer exit with code 1 for a completed apply
  that had drift; a successful apply now always exits 0. See
  [Compatibility: Exit Codes](Documentation~/compatibility.md#4-exit-codes).
- **BREAKING**: `ApplyAllCLI` / `ApplyWithValidateCLI`'s JUnit report no longer reports drift as a
  `<failure>` on the `drift` testcase, matching the exit code change above (a completed apply's own
  report should not fail a CI job that ingests it). `AddressTellerReportWriter.ToJUnitXml` /
  `WriteToFile` gained an optional `treatDriftAsFailure` parameter for this (default `true`, matching
  `CheckCLI`'s existing behavior). See
  [Compatibility: Report Output](Documentation~/compatibility.md#5-report-output-json--junit-xml).
- **BREAKING**: `AddressTellerCliArgs.TryParse` now rejects an unrecognized `-addressTeller`-prefixed
  argument as a parse error instead of silently ignoring it. See
  [Compatibility: Command-Line Arguments](Documentation~/compatibility.md#3-command-line-arguments).
- `ApplyAllCLI` / `ApplyWithValidateCLI` / `ClearCLI` now call `AssetDatabase.SaveAssets()` right before
  exiting. See [Apply & Operations: CI Integration](Documentation~/operations.md#ci-integration).
- Projects with a pre-existing duplicate address may now see `CheckCLI` exit 2 where it previously
  exited 0 or 1. `ApplyAllCLI` / `ApplyWithValidateCLI` / `Apply with Validate` are unaffected by a
  duplicate either way — it is only ever logged and reported, never a reason to abort or to change
  their exit code. See
  [Design Decisions: Address Priority and Conflicts](Documentation~/design-decisions.md#address-priority-and-conflicts).
- **BREAKING**: `!ValidationResult.IsOk` no longer always means the asset's write was skipped this run.
  Two statuses can have `IsOk=false` while a write still happens: `ValidationStatus.RuleError` (tied to
  the asset via `Context`, returned by both `ApplyAll` and `ValidateAll`) — if the exception came from
  the highest-priority (lowest-`Order`) matching rule, that rule's candidate is simply absent from
  evaluation and a lower-priority rule's address is still written for the asset when one exists; this was
  already true before this release, see
  [Writing Rules: Exception inside a rule](Documentation~/writing-rules.md#evaluation-rules-and-behavior)
  — and `ValidationStatus.DuplicateAddress` (not tied to a single asset — `Context` is `null` — and
  returned only by `ValidateAll` and in the `DryRunResult.Issues` that `BuildPredictedSnapshot` returns,
  never by `ApplyAll`), where `IsOk` is `false` exactly when the duplicate includes an address
  AddressTeller itself would write this run (see `HasWritableDuplicate`), but the write still happens
  regardless — this status never blocks a write (see Added above). Code that filtered on `!result.IsOk` to
  decide whether an Apply should abort must exclude `DuplicateAddress` specifically, the way
  `Apply with Validate`'s own abort decision and `ApplyAllCLI`/`ApplyWithValidateCLI`'s exit-code logic
  already do; `Apply All` never runs Validate first and so has no abort decision to make on this basis, and
  `CheckCLI` is the one entry point that intentionally does not exclude it, since it never writes and its
  exit code 2 there is just a report signal, not an abort decision.
- **BREAKING**: `AddressTellerSettings.PostprocessOrder` no longer treats `0` as a reserved "unset"
  sentinel that falls back to `DefaultPostprocessOrder` (1000). If you had set it to `0` expecting it to
  be read back as `1000`, it is now read back and passed through as literal `0` to
  `AssetPostprocessor.GetPostprocessOrder()`, which runs this Postprocessor earlier than before relative
  to other packages' postprocessors. See
  [Apply & Operations: Project Settings](Documentation~/operations.md#project-settings).
- `TypeBasedRules` sample: addresses are now prefixed by asset type (e.g. `prefab/Player` instead of
  `Player`), so that two assets of different types sharing a file name in the same folder (e.g.
  `Player.prefab` and `Player.png`) no longer resolve to the same address and get reported as
  `ValidationStatus.DuplicateAddress`. Only affects the sample; only takes effect if you re-import it.
- **Upgrading from 0.5.x:** the first time this version runs in a project that doesn't yet have
  `ProjectSettings/AddressTellerSettings.json`, every setting listed in the settings-storage entry above
  resets to its default. Because **Auto-apply on import** and **Remove unmatched entries** both default
  ON, that default state is itself capable of running a destructive apply the moment it takes effect —
  and not only for whatever asset happens to trigger it: `AddressTellerPostprocessor`'s automatic apply
  writes addresses/labels, and (when `CleanupStaleEntries` is on) removes now-unmatched entries, only for
  the specific assets in that import — but whenever `CleanupStaleEntries` is on and no rule failed to
  configure this run, it also sweeps every entry already sitting in every group an enabled rule owns for
  structurally invalid paths, regardless of which assets were actually imported. A rule that just went
  from disabled back to enabled by this same reset changes what counts as "owned" for that sweep the
  moment it first runs. An asset import that reaches this
  Postprocessor does not require you to touch an asset yourself:
  recompilation after an IDE save, an Editor Auto Refresh after a VCS pull or branch switch regaining
  focus, or the updated package's own script files being imported as part of the update can each trigger
  one. Whether upgrading the package itself reliably triggers one of these before you get a chance to
  act is unconfirmed. AddressTeller itself does not trigger an asset import from
  `Project Settings > AddressTeller` — changing a value there only reads and writes
  `ProjectSettings/AddressTellerSettings.json`, which sits outside `Assets/`. What remains unconfirmed is
  whether something else (the Editor, another package, or the upgrade itself) causes an import to reach
  the Postprocessor before you get a chance to open that page.
  **Before upgrading:** note down your current values from `Project Settings > AddressTeller` — Auto-apply
  on import, Postprocessor order, Remove unmatched entries, Auto-create missing groups, Snapshot folder,
  Auto-snapshot before Apply, Auto-snapshot retention count, and the enable/disable state of any rule
  classes; save a manual snapshot (`Tools/AddressTeller/Snapshot/Save Snapshot`) as a restore point
  independent of the settings reset — it saves to (and, in `Tools/AddressTeller/Snapshot/Manage
  Snapshots...`, is only listed from) the current `Snapshot folder`, so if that setting is customized, the
  file itself is unaffected by the reset but won't show up in the UI again until you set `Snapshot folder`
  back to that value; and consider committing or otherwise backing up your Addressable Groups data
  (`Assets/AddressableAssetsData` by default) so a plain `git diff`/revert is available regardless of what
  the first post-upgrade apply does. **After upgrading**, before
  triggering any asset import yourself, open `Project Settings > AddressTeller` and re-enter your recorded
  values (Auto-apply on import and Remove unmatched entries first). The old `.asset` file is a Unity YAML
  file using the same field names as the new JSON's keys (see
  [Settings Asset](Documentation~/compatibility.md#7-settings-asset) for the list); if you didn't record
  your values beforehand, that file is your only remaining record of what they used to be, and you can
  still read them directly from it in a text editor as long as you haven't deleted it — this version never
  reads it back automatically either way, so it is safe to delete only once you've recorded its values (or
  no longer need them). For a team project, re-entering your values and
  committing the resulting `AddressTellerSettings.json` in the same commit that bumps the package may help
  teammates who pull that commit avoid ever running with AddressTeller's settings reset to defaults in
  memory on their own machine (which is what happens while `AddressTellerSettings.json` does not exist yet
  — no file is written until something saves a change), since the JSON would already exist with your
  values by the time they check out that commit — this has not been verified against the import-timing
  question above, so treat it as a suggestion rather than a guaranteed fix. If a destructive apply has
  already happened, `Tools/AddressTeller/Undo Last Apply` does not have a dedicated snapshot of that specific apply to
  restore, since the automatic apply on import never takes one — it restores to the most recent snapshot
  taken automatically before a manual `Apply All` / `Apply with Validate`, under the *current* `Snapshot
  folder` setting (if any exists there yet in this project — none will if `Snapshot folder` has reverted
  to its default and your auto-snapshots were saved under a custom one, until you set it back), in Exact
  mode, which undoes everything since that older snapshot together, not just this reset-triggered apply.

### Verified

- EditMode test suite: 656 tests (654 pass / 0 fail / 2 skip), run on Unity 6000.3.8f1 with Addressables 2.8.1. The minimum Addressables requirement remains 2.8.1.

## [0.5.0] - 2026-09-17

### Added

- `IAddressRuleGroupBuilder.IncludeFolders()` and `ILabelRuleBuilder.IncludeFolders()`:
  opt a rule into receiving folder assets during evaluation. Callable once per rule or group; calling
  twice throws `InvalidOperationException`. Without this call, folders are skipped entirely (predicate
  is never invoked).
- `AssetContext.IsFolder`: true when the asset is a folder rather than a file. Useful for rules that
  opt into folder evaluation and need to distinguish between the two; also available to tests and
  tooling that construct AssetContext manually.
- Overload of `AssetContext` constructor accepting `isFolder` parameter, in addition to the existing
  constructor. The existing constructor (without `isFolder`) defaults to `false`.
- `AddressRuleEntry.IncludesFolders`: read-only property indicating whether this entry opted in to
  folder evaluation. Not settable through the public `AddressRuleEntry` constructor — it is only ever
  `true` when the entry was produced by the builder (i.e. `IncludeFolders()` was called). Useful for
  code that constructs its own evaluation loop over collected entries (e.g. testing helpers).
- `ValidationStatus.EntryRejectedByAddressables`: reported when a rule matched, resolved an address,
  and the target group exists, but Addressables itself refused to create or move a usable entry for
  this asset (the path is not valid for an Addressables entry; Addressables returns no entry when the
  asset's main type also belongs to an editor assembly, and a read-only placeholder otherwise). This
  is distinct from `ValidationStatus.GroupNotFound`, which covers the target group itself not
  existing. Any read-only placeholder entry Addressables did create in this edge case is removed.

### Fixed

- Windows: `AddressableAssetSettings.ConfigFolder` may be returned with backslash separators. This
  meant that, on Windows, assets under the Config Folder were not actually excluded from rule
  evaluation, and `AddressTellerPostprocessor`'s early-exit check did not recognize changes confined to
  the Config Folder, so saving Addressables settings triggered an unnecessary incremental apply for the
  changed settings assets. The path is now normalized to forward slashes at the point of retrieval,
  restoring both behaviors; any Config Folder entries created while the exclusion was ineffective are
  removed by the invalid-path cleanup described below when `CleanupStaleEntries` is enabled.
- Apply no longer aborts with a `NullReferenceException` when Addressables' `CreateOrMoveEntry` returns
  `null`; the asset is now reported as `EntryRejectedByAddressables` instead.
- Read-only placeholder entries that Addressables silently creates for a path it considers invalid
  (when the asset's main type is not from an editor assembly) are no longer left behind; `Apply` now
  removes them.

### Changed

- **BREAKING**: Folders are now opt-in via `IncludeFolders()`. By default, folder assets do not appear
  in rule evaluation — neither the `Where()` predicate nor address/label selectors are invoked for
  folders. Rules that wish to register entries for folders must explicitly call `IncludeFolders()` on
  the builder (once per rule / `Group()` / `AnyGroup()`). Previously, every folder path returned by
  `AssetDatabase.GetAllAssetPaths()` was evaluated like a file, so a broad predicate (e.g.
  `Match.All()` or `Match.InFolder(...)`) could match a folder and create an Addressables folder entry
  that implicitly covers everything beneath it. Rules that do not call `IncludeFolders()` can now use
  broad predicates without matching folders. If `CleanupStaleEntries` is enabled, a folder entry that
  only existed because such a broad rule matched it before this change is treated as unmatched once
  the rule stops seeing it, and is removed by the same stale-entry cleanup that has always applied to
  unmatched file entries — this is not a new cleanup mechanism, and follows the same scoping as file
  cleanup (only assets actually evaluated by that particular apply are affected).
- **BREAKING**: Path validity checks now align with Addressables. Addressables itself rejects certain
  paths when users manually create entries via the Groups window or the Inspector "Addressable"
  checkbox: paths outside `Assets/` and outside a package's own folder (e.g. `ProjectSettings/`,
  `Library/`, `Temp/`); a package's own `package.json`; a package's own root folder with nothing
  beneath it; extensions `.preset` and `.asmdef`; paths containing `/Editor/` or ending in `/Editor`;
  the `Assets` root itself; and the Addressables Config Folder (see below). Such paths are now
  filtered out before rules run — no rule sees them and no result is reported for them, the same as
  any other pre-filtered path. `ValidationStatus.EntryRejectedByAddressables` is reported only if
  Addressables still refuses a write for a path that passed this filter (a rare case, see Added).
- **BREAKING**: `CleanupStaleEntries`, when enabled, also removes entries in managed groups whose
  asset path is structurally invalid for an Addressables entry at all — regardless of whether any rule
  matches them — for example leftovers created by an older AddressTeller version under
  `ProjectSettings/`, or with a `.preset`/`.asmdef` path. Unlike the stale-entry cleanup described
  above, this check scans every entry in every managed group on every apply, including import-time
  auto-apply, independent of which assets were actually imported or changed.
- **BREAKING**: Extension exclusion is now case-sensitive. File paths ending in `.CS`, `.DLL`,
  `.PRESET`, etc. (uppercase) are no longer automatically excluded from evaluation and will now pass
  through to rules. This matches Addressables' own behavior.
- **BREAKING**: The Config Folder exclusion now uses Addressables' own boundary-less prefix match,
  reverting the boundary-aware check introduced in 0.4.0. Folders that merely share the Config
  Folder's name prefix (e.g. `Assets/AddressableAssetsData_Backup`) are now excluded, matching the
  Groups window and Inspector; existing entries for assets under them — files as well as folders — in
  managed groups are removed on the next apply when `CleanupStaleEntries` is enabled.
- **Upgrading from 0.4.x:** with `CleanupStaleEntries` enabled (the default), the first apply after
  upgrading can delete existing entries in managed groups: folder entries (whether created by a broad
  rule or added by hand) that no rule opting in with `IncludeFolders()` matches; and entries whose path
  Addressables itself rejects (`.preset`/`.asmdef`, an `Editor` folder or anything under one, the
  `Assets` root, a package root or its `package.json`, paths outside `Assets/`/packages such as
  `ProjectSettings/`, and anything under or sharing a name prefix with the Config Folder). Invalid-path
  entries are removed by any apply, including the automatic apply on import, which does not take an
  automatic snapshot. Before upgrading: save a snapshot (`Tools/AddressTeller/Snapshot/Save
  Snapshot`), or temporarily disable `CleanupStaleEntries` and turn off auto-apply on import; add
  `IncludeFolders()` to rules that are meant to register folders; then run `Apply All` and review the
  removal warnings in the Console.
- `RuleUnitTestHelper` sample: `ExampleRuleTest.FindFirst` now skips a rule's `Predicate` for a folder
  `AssetContext` when the rule did not opt in via `IncludeFolders()`, matching the production
  evaluator's behavior; `RuleTestHelper`'s doc comments and the sample's README explain this for
  hand-rolled evaluation loops.

### Documentation

- `compatibility.md`: documented that adding a method to a rule-builder interface
  (`IAddressRuleBuilder`, `IAddressRuleGroupBuilder`, `ILabelRuleBuilder`) is a non-breaking change,
  since these interfaces are only ever implemented internally and are meant to be consumed, not
  implemented, by rule authors. Also documented the `IncludeFolders()` single-call constraint, that a
  folder never reaches a rule's `Where()` unless the rule opts in, and the stale-entry cleanup's
  expanded scope (structurally invalid paths, not just unmatched entries).
- `design-decisions.md`: documented the folder opt-in model, the rationale for aligning path validity
  checks with Addressables, and a design principle comparing AddressTeller's rule surface against what
  the Addressables Groups window allows and refuses manually.
- `operations.md`: documented the new path exclusion categories, the cleanup of path-invalid entries
  in managed groups, and a pointer to the upgrade note above.
- `writing-rules.md`: added guidance on `IncludeFolders()` use and folder context detection
  via `IsFolder`.

## [0.4.2] - 2026-08-07

### Documentation

- README.md, README.ja.md, Documentation~/writing-rules.md and .ja.md: corrected the asmdef
  reference guidance. A custom assembly that only defines rule classes needs `AddressTeller.Core`
  alone — the entire rule-authoring surface (`AddressRuleBase`, `IAddressRuleBuilder`, `Match`,
  `AssetCondition`, `Naming`, `AssetContext`, `RuleInspector`) lives there, as the
  `Rule Unit Test Helper` sample's own asmdef demonstrates. `AddressTeller.Editor` is required
  only when the assembly also calls the operational APIs (`AddressTellerService`,
  `ValidationResult`, snapshots, reports); referencing it always requires referencing
  `AddressTeller.Core` too, since those signatures expose Core types. The previous text told
  every rule assembly to reference both.
- README.md and README.ja.md: documented pinning the install to a release tag and clarified
  that the [Compatibility Policy](Documentation~/compatibility.md) takes effect only from `1.0.0`
  onward; while in `0.x`, breaking changes may land in minor releases, so tag pinning is strongly
  recommended. Noted that unpinned git URLs track the default branch, and that release tags exist
  only for version 0.4.0 and later.

## [0.4.1] - 2026-08-02

### Documentation

- README.md and README.ja.md: clarified that an asset matched by a rule is moved
  into that rule's group regardless of its current group, while deletions and
  label additions are limited to groups referenced by at least one rule.
- README.md and README.ja.md: added an Addressables primer (address / label /
  group, initializing Addressables) and expanded Quick Start with notes on entry
  creation and moving, managed-group scoping, and auto-apply on import —
  including that auto-apply also deletes entries that no longer match any rule
  (`CleanupStaleEntries`).
- Documentation~/operations.md and .ja.md: added a non-interactive CLI section
  covering the four CLI entry points' exit behavior, a batch-mode example for CI,
  and the fact that `Tools/AddressTeller/Clear All Addresses & Labels...` always
  shows a confirmation dialog with no dry-run gate.
- Documentation~/operations.md and .ja.md: added the previously undocumented
  `Tools/AddressTeller/Preview Group...` and
  `Assets/AddressTeller/Preview (Apply Preview)` entries to the Apply Methods table.
- Documentation~/operations.md and .ja.md: documented the per-rule preview
  ("Validate/Apply this rule only" button in Project Settings), including that it
  can predict `Removed` for entries owned by another rule targeting the same
  group, because only the selected rule is in evaluation scope.
- AddressTellerScopedPreview.cs XML doc comment: removed an inaccurate mention of
  sub-assets from the folder-expansion note on `RunGroupPreview`.

## [0.4.0] - 2026-08-01

### Added

- `ReportFormat` and `DistributionFormat` enums: new public types representing the format choices for report and distribution exports. `ReportFormat` supports `Json` and `Junit` (used by `AddressTellerReportWriter.WriteToFile`), while `DistributionFormat` supports `Csv` and `Markdown` (used by `BundleDistributionSerializer.WriteToFile`).
- `ValidationStatus.RuleConfigureFailed`: returned when a user rule's `Configure()` method throws an exception. The problematic rule is skipped (treated as producing no entries) and evaluation continues; this status helps identify which rule has a configuration problem.
- Warnings displayed in `Undo Last Apply` dialog and `Explain` window when rule configuration errors exist, so users are aware that reported results are incomplete.
- `AddressTellerReport.SchemaVersion`: a new field parallel to `AddressTellerSnapshot.SchemaVersion`, defaulting to 1 and set by `AddressTellerReportBuilder.Build`.
- `AddressTellerReport.CurrentSchemaVersion`: a new public constant (`= 1`) exposing the schema version `AddressTellerReport.SchemaVersion` defaults to and `FromJson` compares against. Previously this value existed only as an internal constant on `AddressTellerReportBuilder`, which meant it wasn't covered by the public API approval baseline; `AddressTellerReportBuilder` now reads this new public constant instead of defining its own.
- `AddressTeller.Testing.RuleInspector`: public API for inspecting rule configuration results without a real Addressables project. Provides `Collect()` to retrieve all rule entries registered by the rule, `IsUnresolvedDefaultGroup()` to check for unresolved `GroupDefault()` references, and `DisplayGroupName()` to format group names for display. Enables comprehensive rule unit tests; replaces the custom Fake builders previously used in `RuleUnitTestHelper` samples.

### Fixed

- `RestoreExactWithRemoval` API: `Undo Last Apply` now correctly deletes entries matching the confirmation dialog count, instead of leaving all entries intact.
- Rule collection no longer stops on constructor exceptions or open generic types; problematic rules are skipped and evaluation continues.
- Settings folder exclusion filter now includes path separators to prevent adjacent folders (e.g., `AddressableAssetsData_Backup`) from being mistakenly excluded.
- Cleanup no longer incorrectly deletes entries for assets matched by label-only rules; added `ValidationStatus.LabelsOnly` to properly track label-only rule matches.
- `CollectManagedGroups` now excludes `null` values and unresolved `GroupDefault()` sentinels from the managed groups list.
- `NullReferenceException` when `ApplyAll` is called with `paths: null`.
- Duplicate warnings and processing for the same group after `AutoCreateMissingGroups`.
- Potential `NullReferenceException` in the result window when `Context` is null.
- Snapshot file overwriting when multiple saves occur within the same second; improved error handling for write failures.
- Snapshot file helper duplication and folder boundary detection.
- `SnapshotFolder` path traversal vulnerability; added range check to restrict paths to the project directory.
- `Apply All` lacking progress bar display and cancellation support; integrated `EditorProgressReporter`.
- Incorrect comment in `Naming` class.
- Unnecessary array allocations in `AssetContext.PathSegments` by caching.
- Label-only rules incorrectly writing labels to unmanaged group entries without ownership check; labels are now restricted to managed groups.
- Automatic safety snapshot save failures were previously ignored; `Apply All` / `Apply with Validate` now properly handle these errors by stopping the operation and notifying the user.
- Snapshot save operation now handles `Directory.CreateDirectory` failures (e.g., invalid path or permission error) gracefully, preventing unhandled exceptions.
- Snapshot restoration now tolerates duplicate group names instead of throwing an exception; duplicate groups are reported as warnings. `AddressTellerSnapshotService.Restore` and `BundleModeReader` have been updated to handle this gracefully.
- `AssetFilter.ShouldExcludeByPath`: added null check before calling `path.Replace()` to prevent `NullReferenceException`.
- Snapshot JSON loading (`LoadFromFile`): extended mandatory field validation to include `GroupName` and `Entries` (in addition to the existing `Guid` check).
- Project Settings UI: Postprocessor order field now displays the effective clamped value (e.g., 0 becomes 1000) when the user leaves the field or presses Enter.
- `ExportDistribution`: now displays an error dialog when file write fails, instead of silently suppressing the error.
- `AddressTellerSnapshotService.Restore`/`RestoreExactWithRemoval`/`Diff` now throw `ArgumentNullException` for missing required arguments instead of an unguarded `NullReferenceException`, matching `AddressTellerClearService.Clear`'s existing contract. The package's null-argument policy (explicit entry points throw; methods with default-value fallback such as `AddressTellerService.*` do not) is now documented in the relevant XML doc comments.
- `AddressTellerSettings.DisabledRuleClassNames` now returns a defensive copy instead of the internal list instance, so mutating the returned collection can no longer affect the persisted setting.

### Changed

- **BREAKING**: Core domain model and evaluation engine (`Editor/Core/` content) are now split into an independent assembly `AddressTeller.Core`. The asmdef name is `AddressTeller.Core`, and the namespace remains `AddressTeller` (unchanged). If your project has a custom asmdef that references `AddressTeller.Editor`, you must also add `AddressTeller.Core` to its `references`; since public APIs in `AddressTeller.Editor` expose Core types (e.g., `ValidationResult.Context` is `AddressTeller.AssetContext`, `AddressTellerService.ApplyAll(..., rules)` accepts `IReadOnlyList<AddressTeller.AddressRuleBase>`), the compiler requires both assemblies in `references`.
- Validation notifications with `IsOk=true` (e.g., `GroupWillBeCreated`) are now logged as `Warning` instead of `Error` across all entry points (Postprocessor, Menu, ApplyFlow). This distinguishes informational status messages from actual errors.
- `AddressTellerMenu.Validate()` now opens the result window (showing Issues tab) when one or more errors (`IsOk=false`) are detected. Previously, results were only logged to the console.
- **BREAKING**: `BundleModeReader.ReadBundleModes()` and `BundleDistributionSummarizer.Build()` now include an `out` parameter for reporting duplicate group name warnings. Callers must accept this new parameter.
- **BREAKING**: `IAddressRuleBuilder.Address()` now throws `InvalidOperationException` when called twice on the same rule, matching `Where()` behavior. Previously, duplicate address assignments were silently overwritten; this change ensures early detection of ambiguous address specification.
- `ApplyAll`, `ValidateAll`, and `BuildPredictedSnapshot` now skip stale-entry cleanup (DeletedAssets tracking) if any rule configuration error is detected, preventing incorrect deletions of entries managed by broken rules.
- `ApplyAll` / `Apply with Validate` menu operations now cancel instead of continuing when automatic safety snapshot save fails, matching the fail-fast design of `ClearAll`.
- `ClearAll` menu and `ClearCLI` command now abort when rule configuration errors exist (CLI exits with code 3).
- **BREAKING**: `AddressTellerReportWriter.WriteToFile` and `BundleDistributionSerializer.WriteToFile` now take `ReportFormat` / `DistributionFormat` enum arguments instead of raw strings (`"json"`/`"junit"` and `"csv"`/`"markdown"`). CLI text arguments (`-addressTellerReportFormat`) are unaffected; only the public API surface changed.
- **BREAKING**: `SnapshotDiff.Added`/`Removed`/`Changed` are now `IReadOnlyList<T>` instead of `List<T>`. Code that mutated these collections directly must be updated.
- **BREAKING**: `SnapshotDiff` and `DryRunResult` parameterless public constructors are now `internal`. These types are instantiated only by the library's snapshot and dry-run APIs; tests continue to construct them via `InternalsVisibleTo`.
- **BREAKING**: `ValidationResult` and `AddressCandidate` public constructors are now `internal`. These types are only ever constructed by the library's own rule evaluation pipeline; tests continue to construct them via `InternalsVisibleTo`.
- **BREAKING**: `AddressTellerPostprocessor` is now `sealed`.
- **BREAKING**: `AddressTellerService.RemoveEntriesForDeletedAssets` now returns `IReadOnlyList<ClearedEntry>` (previously `void`), reporting the entries actually removed. This matches the convention already used by `ApplyAll`/`ValidateAll` of surfacing results instead of discarding them.
- **BREAKING**: `AddressTellerExplainReport`, `AddressTellerExplainAsset`, and `AddressTellerExplainRule` are now `internal` (previously `public`). No supported code path constructs or exposes these types outside the package.
- **BREAKING**: `AddressTellerCliArgs.ReportFormat` is now `ReportFormat?` instead of `string`. Code that read this property as a raw string (`"json"`/`"junit"`) must be updated to compare against the `ReportFormat` enum.
- `RuleUnitTestHelper` sample: `DefaultGroupSentinel` constant removed; `Collect()` now delegates to the package's own `RuleInspector` public API, ensuring the exact same builder contract (calling `Where()`/`Address()` a second time on the same group now throws `InvalidOperationException`). New helper methods `IsUnresolvedDefaultGroup()` and `DisplayGroupName()` added for checking and displaying unresolved default group sentinels in tests.
- **BREAKING**: `LogicalBundleDto` renamed to `BundleDistributionReportEntry`. This is a C# API-only rename; the JSON report output (field names) is unchanged.
- Enum members of `ValidationStatus`, `ClearScope`, `ReportFormat`, `DistributionFormat`, `SnapshotRestoreMode`, and `BundleModeKind` now carry explicit numeric values in source. This doesn't by itself enforce the member-to-number freeze described in [Compatibility Policy](Documentation~/compatibility.md#enums) — nothing prevents a future edit from renumbering — but the public API approval baseline now records each member's name and value, so `PublicApiApprovalTests` catches an accidental rename, removal, or renumbering. No behavior change (the implicit numbering was already sequential from 0).
- **BREAKING**: `ClearScope` enum values swapped: `Managed` is now `0` and `All` is now `1` (previously `All = 0`, `Managed = 1`). This aligns `default(ClearScope)` with the package's "destructive operations default to the safe side" principle. Code that reads `ClearScope` by its underlying numeric value (rather than by member name) must be updated; code that only refers to `ClearScope.All`/`ClearScope.Managed` by name is unaffected. No CLI or menu entry point had a reachable code path that relied on the previous `default(ClearScope)` value.
- **BREAKING**: `AddressTellerReport.FromJson` now rejects a report whose `SchemaVersion` is greater than `AddressTellerReport.CurrentSchemaVersion`, returning `null` and logging a warning instead of returning a report of an unrecognized shape. Callers must now null-check the result. Only this rejection policy mirrors `AddressTellerSnapshotService.LoadFromFile`'s existing rejection of snapshots from a newer schema — unlike `LoadFromFile`, `FromJson` does not validate the JSON's content and does not catch exceptions from the underlying `JsonUtility` call (see [Compatibility Policy](Documentation~/compatibility.md#5-report-output-json--junit-xml) for the precise differences).

### Documentation

- Added English versions of README.md and all Documentation~ files. The original Japanese content is preserved as `.ja.md` files (e.g., `README.ja.md`, `architecture.ja.md`). Each file includes a language switch link at the top.
- Converted CONTRIBUTING.md to English; Japanese version saved as CONTRIBUTING.ja.md.
- Converted CHANGELOG.md to English; Japanese version saved as CHANGELOG.ja.md.
- `writing-rules.md`: added Testing section with guidance on using `RuleInspector` API and the `RuleUnitTestHelper` sample for unit-testing rule classes.
- `operations.md`: added `RuleUnitTestHelper` to the Samples section.
- `AddressTellerSettings.CleanupStaleEntries` XML doc and `design-decisions.md`: corrected misleading text that incorrectly stated "labels are not deleted." Both addresses and labels are removed from stale entries.
- Converted all public API XML documentation comments to English, and documented previously undocumented public members (IntelliSense text is now English).
- Added [Compatibility Policy](Documentation~/compatibility.md), listing the public C# API, CLI entry points/arguments, exit codes, report/snapshot/settings file formats, menu paths, and rule-authoring behavior covered by SemVer guarantees, along with the open-enum contract for `ValidationStatus` and friends.
- `CONTRIBUTING.md`: added a Type Naming section documenting when public types take the `AddressTeller` prefix (entry points and serialized artifact roots only) and the naming exception for the rule-authoring DSL (`Match`, `Naming`, etc.).
- `operations.md`: fixed the `BundleDistribution` JSON section description, which previously showed the key names in the wrong casing (`bundleDistribution`, `totalLogicalBundleCount`, `unknownGroupCount`) — `JsonUtility` does not apply any casing convention, so the actual output uses the C# field names verbatim (`BundleDistribution`, `TotalLogicalBundleCount`, `UnknownGroupCount`). CI parsers written against the old (incorrect) casing should be updated.
- `operations.md`: documented that `PostprocessOrder`'s `0` is a reserved "unset" sentinel — explicitly setting the field to `0` is treated the same as leaving it unset and falls back to `1000`.
- `writing-rules.md`: noted that a rule file also using `System.Text.RegularExpressions` should add `using Match = AddressTeller.Match;` to disambiguate the two `Match` types.
- `operations.md`: documented the two exit-code-3 conditions added for `-addressTellerDisableRules`/`ClearCLI` — an unknown rule class name passed to `-addressTellerDisableRules`, and (for `ClearCLI` with `scope=managed`) a rule configuration error that makes `managedGroups` untrustworthy.
- Added [Compatibility Policy](Documentation~/compatibility.md) documentation of the `BundleDistribution` report section's "always present" semantics: the field is never omitted or JSON `null`; when it could not be calculated (no `DryRunResult.After`, no `AddressableAssetSettings` supplied, or the calculation itself threw), it appears as an all-C#-defaults object (`Bundles: []`, counts at `0`, empty `Disclaimer`) rather than being left out.

### Verified

- Addressables 2.8.1 through 3.1.0 compatibility was confirmed in prior work (353 EditMode tests at that time).
- Current EditMode test suite: 502 pass / 0 fail / 2 skip (504 total). The minimum Addressables requirement remains 2.8.1.

---

## [0.3.0] - 2026-06-14

### Added

- `IAddressRuleBuilder.GroupDefault()`: use instead of `Group("name")` to assign addresses and labels to the Addressables `DefaultGroup`. The group is resolved from `AddressableAssetSettings.DefaultGroup` at evaluation time, so it follows DefaultGroup renames automatically. `Where`/`Address`/`Label` chain the same way as `Group()`.
- `ValidationStatus.DefaultGroupUnavailable`: returned when a `GroupDefault()` rule exists but `AddressableAssetSettings.DefaultGroup` cannot be resolved. The write for the affected asset is skipped (`IsOk = false`).
- Project Settings: added "Postprocessor execution order" setting (`AddressTellerSettings.PostprocessOrder`, default 1000). `AddressTellerPostprocessor.GetPostprocessOrder()` returns this value to control execution order relative to other `AssetPostprocessor`s.
- CLI: added `-addressTellerDisableRules <FullName>[,...]` to `ApplyAllCLI` / `ApplyWithValidateCLI` / `CheckCLI`. The specified names are temporarily excluded (unioned with the persistent Project Settings disabled list) for that CLI run only — intended for excluding debug-only rules in CI. If any specified FullName does not match a known rule class, the command exits with code 3. This exclusion is CLI-only and does not affect the Postprocessor or menu.
- Project Settings: added a collapsible "Managed Groups" list showing the group names referenced by enabled rules — the groups targeted by `CleanupStaleEntries`/`AutoCreateMissingGroups`. The description notes that manually registered entries inside these groups are subject to deletion if no rule matches them.

### Documentation

- Added missing `CheckCLI` entry to the CI integration section of Documentation~/operations.md. Clarified that the exit code table applies to all three CLI methods (`ApplyAllCLI`/`ApplyWithValidateCLI`/`CheckCLI`).
- Fixed incorrect description of `CleanupStaleEntries` (Project Settings UI and operations.md) that stated "labels are not deleted." Entry deletion via `RemoveAssetEntry` removes both the address and Addressables labels.
- Added to `design-decisions.md`/`operations.md`: manually registered entries inside a managed group are also subject to `CleanupStaleEntries` deletion if no rule matches them. Previously only the "unmanaged groups are untouched" guarantee was documented; the reverse was not.

### Changed

- Reordered Project Settings sections to "Apply & Validate behavior → Registered rules → Operations → Snapshots" so the most frequently checked "Registered rules" list is no longer cut off at the bottom of the screen.
- Renamed the "Auto-apply" section heading to "Apply & Validate behavior." `CleanupStaleEntries`/`AutoCreateMissingGroups` affect all entry points (Apply All / Validate / CLI / snapshot dry-run), not just import-time auto-apply, so the old heading was misleading.
- Changed the default scope of `Tools/AddressTeller/Clear All Addresses & Labels...` (menu) and `ClearCLI` (when `-addressTellerClearScope` is not specified) from `All` (all entries) to `Managed` (entries in AddressTeller-managed groups only). Use `-addressTellerClearScope all` to clear all entries.
- **BREAKING**: Changed root namespace from `Natsume777.AddressTeller` to `AddressTeller`. Users must replace `using Natsume777.AddressTeller;` with `using AddressTeller;`. The editor assembly was also renamed from `Natsume777.AddressTeller.Editor` to `AddressTeller.Editor`; update `references` in any asmdef that references it.
- Reorganized `Editor/Application/` and Snapshot-related EntryPoints into feature-based subfolders (`Snapshot/` / `Reporting/` / `Bundle/`). Internal structure only — no public API impact.
- Package name (`com.natsume777.addressteller`) is unchanged.

## [0.2.0] - 2026-06-14

### Added

- Rule enable/disable toggles in the Project Settings rule list. The enabled/disabled state is saved to `ProjectSettings/AddressTellerSettings.asset`. Disabled rules are excluded from `Apply All` / `Validate` / `Apply with Validate` / `Explain` / snapshot dry-run predictions. Note: stale-entry cleanup (ownership determination) always considers all rules regardless of the toggle, so entries previously managed by a disabled rule are still tracked correctly.
- `Match` static class: helpers for building condition predicates. Provides `InFolder(string)` / `OfType<T>()` / `Glob(string)`, composable with `And(AssetCondition)`. Each helper auto-generates a human-readable description (e.g., `"InFolder(Assets/Characters)"`) shown in the Explain window and error messages. `All()` returns an unconditional match for rules without filters.
- `Naming` static class: common address generation patterns. Provides `FileName()` / `FileNameWithoutExtension()` / `ParentFolderName()` / `RelativePath(string root)` for use with `Address()`. Handles path normalization so you don't have to.
- New `AssetContext` properties: `Extension` / `IsInFolder(string)` / `PathSegments` / `RelativePathFrom(string root)`. Useful for concise path analysis in raw `Where()` lambdas.
- Auto safety snapshot: automatically saves the current state to `SnapshotFolder/Auto` immediately before `Apply All` / `Apply with Validate` menu execution, with configurable rotation (default 10 snapshots). `Tools/AddressTeller/Undo Last Apply` restores from the latest auto-snapshot in Exact mode (effectively an undo for `CleanupStaleEntries` deletions etc.). Configurable in Project Settings (default ON). Not applied to CLI (`ApplyAllCLI`/`ApplyWithValidateCLI`).
- `AddressTellerSnapshotService.BuildPredictedSnapshot`: dry-run API that computes the post-apply diff (additions, changes, deletions) and issues (conflicts, missing groups, rule exceptions) without writing anything. Returns `DryRunResult` (`SnapshotDiff` + `IReadOnlyList<ValidationResult>`).
- `IProgressReporter` overloads for `AddressTellerService.ApplyAll` / `ValidateAll`. `EditorProgressReporter` shows a cancelable progress bar via `EditorUtility.DisplayCancelableProgressBar`; cancellation returns results up to the point of cancellation without rollback.
- Apply confirmation dialog for `Tools/AddressTeller/Apply All` / `Apply with Validate` menu: runs `BuildPredictedSnapshot` first and shows "added N / changed N / ⚠ deleted N / issues N" with three options (Apply / Cancel / Show details). Skips the dialog and shows only a log when there are no diffs or issues. "Show details" opens the result window and allows Apply from the same result set. If `Apply with Validate` detects issues at the Validate step, it goes directly to the result window (Issues tab) without the dialog. Not applied to CLI.
- `Tools/AddressTeller/Explain` menu: evaluates all rules against the selected asset in the Project window and displays the results in a window — matched rules (address/labels assigned), unmatched rules (with `Where` description), and rule exceptions. Works best with `Where(predicate, description)` to get readable descriptions.
- `Tools/AddressTeller/Snapshot/Manage Snapshots...` menu: unified window for listing, restoring, and comparing saved snapshots. Records metadata (timestamp, user comment, Unity/package version, schema version) and validates JSON on load (unsupported schema, missing/duplicate GUIDs, etc.). Replaces the previous individual menu items (`Restore Snapshot (Additive)`, `Compare with Current State`, etc.), which are removed from the menu.
- Rules injection overload for `AddressTellerService.ApplyAll` / `ValidateAll`: accepts `IReadOnlyList<AddressRuleBase>` directly without going through reflection-based collection. The existing reflection overload delegates internally to this new one, remaining backward compatible.
- `ToJson()` for Explain results (`AddressTellerExplainReport` / `AddressTellerExplainAsset` / `AddressTellerExplainRule`). Results can be consumed by external tools the same way as `AddressTellerReport` / `AddressTellerSnapshot`.

### Changed

- Moved settings storage from `EditorPrefs` to `ProjectSettings/AddressTellerSettings.asset` for team sharing. Existing settings are not migrated and must be reconfigured.
- Changed import-time auto-apply to differential mode — only changed or moved assets are processed. Full-project consistency checks remain the responsibility of `Apply All` / `Validate` / CLI.
- Changed the diff display for `Tools/AddressTeller/Snapshot/Compare with Current State...` and `Compare Two Snapshots...` from `Debug.Log` output to a Diff tab in the result window.
- Internalized many types without affecting the public DSL surface (`AddressRuleBase` / `IAddressRuleBuilder` / `Match` / `Naming` / `AssetContext`). Internalized types include: `AddressRuleBuilderImpl` / `RuleEvaluator` / `RuleExplanation` / `RuleMatchOutcome` / `RuleEvaluationDetail` (DSL internals); `AddressTellerApplier` / `RuleCollector` / `AssetFilter` / `RuleExplainService` / `SnapshotFileCatalog` / `AddressTellerAutoSnapshotService` / `AddressTellerReportBuilder` / `AddressTellerExplainReportBuilder` (Addressables integration internals); `AddressResolution` / `RuleEvaluationError` (rule evaluation internal result types). `AddressCandidate`, exposed via the public API `ValidationResult.ConflictingCandidates`, remains public.
- Reorganized documentation: README now serves as an overview with links (requirements, installation, quick start, docs). DSL reference, operations guide, design decisions, testing guidelines, and architecture are moved to `Documentation~/` and `CONTRIBUTING.md`.

## [0.1.0] - 2026-06-08

### Added

- Rule definition DSL: classes inheriting `AddressRuleBase` are collected automatically from assemblies; rules are defined by chaining `Group().Where().Address().Label()` inside `Configure(IAddressRuleBuilder)`.
- Rule evaluation engine: evaluates all rules in ascending `Order`; two or more address candidates result in a conflict error; labels accumulate from all matching rules.
- `Tools/AddressTeller/Apply All` / `Validate` / `Apply with Validate` menus and CI-oriented `ApplyAllCLI` / `ApplyWithValidateCLI`.
- `AssetPostprocessor`-based auto-apply on import, move, and delete (can be toggled in Project Settings).
- Duplicate `Order` value warning when multiple rule classes share the same order.
- `CleanupStaleEntries`: automatically removes entries for assets that no longer match any rule from AddressTeller-managed groups.
- Snapshot feature: save, restore (Additive / Exact), and compare the current Addressables state (groups, addresses, labels) as JSON.
- Project Settings UI: auto-apply toggle, `CleanupStaleEntries` toggle, snapshot folder setting, and registered rule list.

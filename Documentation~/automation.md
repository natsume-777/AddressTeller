[日本語](./automation.ja.md)

# Automation API

AddressTeller can be driven from code that runs inside the Unity Editor: an AI agent, a script, or any tool that can run C# on the Editor's main thread. The entry point is the static class `AddressTeller.Editor.AddressTellerAutomation` (assembly `AddressTeller.Editor`).

Reading is open. Changing anything takes two steps: a **preview** that writes nothing and returns a `PlanId`, then an **execution** that passes that `PlanId` back, so the plan is computed again and run only if it is still the same.

Start with `AddressTellerAutomation.Describe()`. It returns the operations, their arguments, the vocabulary of `Outcome` and `RefusalReason` with a recommended action for each, the recommended workflow and the settings that matter, as JSON, so an agent can learn the API from the package itself. This document covers what depends on how you run the calls, and the reasoning behind the safety rules. See [Describe](#describe) for what that JSON does and does not promise.

## Safety model

- **A `PlanId` is a check, not an approval.** Passing the `PlanId` of a preview makes AddressTeller compute the plan again and execute it only if it is identical; otherwise the call is `Refused` with `PlanMismatch`. The caller that received the `PlanId` can pass it straight back, so it says nothing about whether a human agreed. Show the preview's `Summary.Text` and `Cautions` to a human before executing.
- **Confirm these with a human first.** Every execution of a two-step operation needs a look at its preview. The previews of the following say so explicitly, because a mistake is costly or cannot be undone through AddressTeller: `ApplyAll` when the preview removes entries (`Details.StaleRemovalCount` above 0), `ClearAll`, `RestoreSnapshot` (either mode), `RemoveEntriesForMissingAssets`, `DeleteSnapshot`.
- **The count limit does not stop a confirmed run.** `MaxStaleRemovalsPerRun` protects the non-interactive paths (Auto-apply on import, `ApplyAllCLI`, `ApplyWithValidateCLI`). A `PlanId`-confirmed `ApplyAll` is not stopped by it, because the preview is where the count is checked. If the preview has `Details.ExceedsConfiguredLimit` set to `true`, ask a human before executing.
- **Use the facade, not `AddressTellerService`.** `AddressTellerService.ApplyAll` and the other methods of that class are older public APIs that write immediately, with no preview and no `PlanId`. For an agent, use `AddressTellerAutomation`.
- **Auto-apply on import does not go through the facade.** When it is on (`Details.AutoApplyOnImport` of `RefreshAssetDatabase`, and `AutoApplyOnImport` in `Describe()`), importing assets writes Addressables entries without any preview, and no `PlanId` is involved. An agent that edits or checks out files can therefore cause writes by that alone. While a confirmed operation is writing, the import notification that arrives is ignored by the automatic apply, because the operation itself determines what it writes.
- **`RefreshAssetDatabase` can start Auto-apply on import.** Importing is what triggers it. That is why the refresh is a separate, single-step operation and not part of a preview or an execution.
- Do not edit or delete AddressTeller's settings file, label ledger or snapshot files yourself, outside this API. (`DeleteSnapshot` is the way to delete a snapshot.) A broken file is reported as `SettingsLoadFailed`, `LedgerLoadFailed` or `SnapshotLoadFailed`; repairing it is for a human.

## Operations

All operations are static methods that return an `AddressTellerOperationResult`, except `Describe` and `GetLastResultJson`, which return JSON text. `GetLastResultJson` returns the JSON of a `Failed` result, saying why, when the last-result file cannot be read or is not a result. None of them throws: a precondition that is not met is `Refused` with a `RefusalReason`, and an unexpected exception is `Failed`. They must be called on the Editor's main thread. Every operation that returns a result, except `RefreshAssetDatabase`, takes an optional `detailLimit` that cuts each detail array of the result; counts in `Summary` and in the change sets are always totals, and `Truncated` is `true` when something was cut.

| Category | Operations | Notes |
|---|---|---|
| Sync | `RefreshAssetDatabase` | Imports files changed outside the Editor. Single step. Reports `Details.CompilationStarted` and `Details.AutoApplyOnImport`. |
| Read | `Validate`, `ListUnmatchedAssets`, `PreviewAssets`, `PreviewGroup`, `PreviewRule`, `Explain`, `ListSnapshots`, `CompareSnapshots`, `CompareSnapshotWithCurrent`, `GetLastResultJson`, `Describe` | Never write. A completed read has `Outcome` `Executed`, which means only that the read finished. `PreviewAssets`, `PreviewGroup` and `PreviewRule` are read-only previews and return no `PlanId`. |
| AppendOnly | `SaveSnapshot` | Adds a snapshot file (kind `Manual`) and nothing else. Takes no `planId`. |
| TwoStep | `ApplyAll`, `UndoLastApply`, `ClearAll`, `RestoreSnapshot`, `RemoveUnusedManagedLabels`, `RemoveEntriesForMissingAssets`, `DeleteSnapshot` | Without `planId`: a preview. With the `PlanId` of that preview: computed again, checked, then executed. |

`Validate` runs the same evaluation as `CheckCLI` and puts the exit code `CheckCLI` would return in `Details.CheckExitCode` (0 no difference and no problem, 1 the rules would change Addressables, 2 a problem). It is data in the result: the exit code of a `CheckCLI` process is a separate thing and is not changed.

`ApplyAll(planId = null, validateFirst = true)` refuses with `ValidationFailed` when the problems that make Apply with Validate stop are present. Pass `validateFirst: false` only when a human decided to apply despite them; it is part of the plan, so a `PlanId` from a preview with the other value is a `PlanMismatch`. `ClearAll` takes a `scope` (default `Managed`: only entries in groups AddressTeller owns; `All`: every entry) and `RestoreSnapshot` takes a `mode` with no default (`Additive` or `Exact`), because the choice should be deliberate. The full list of arguments and defaults is in `Describe()`.

## Recommended workflow

1. Call `RefreshAssetDatabase()` first, so that files changed outside the Editor are imported. If `Details.CompilationStarted` is `true`, wait: calls are `Refused` with `Compiling` until compilation finishes and the domain reloads. If `Details.AutoApplyOnImport` is `true`, the refresh itself may have written entries.
2. Inspect with the read operations. `Validate` is the usual start.
3. Call `SaveSnapshot()` at the start of the work, and again right before `UndoLastApply` or `RestoreSnapshot`, which cannot themselves be undone through AddressTeller.
4. Call the operation without `planId` to get a preview. Show `Summary.Text` and `Cautions` to a human. For `ApplyAll`, also look at `Details.StaleRemovalCount`, `Details.ExceedsConfiguredLimit` and `Details.UndoAvailable`.
5. Call it again with the preview's `PlanId`. Compare `AppliedChanges` with the preview's `PlannedChanges` (`PlannedMatchesActual`).
6. If you changed files after previewing, call `RefreshAssetDatabase()` again before executing. A changed state is reported as `PlanMismatch`; treat it as a signal that something moved, present the new preview to a human, and do not loop on the new `PlanId` automatically.

## Recommended action for each `RefusalReason`

`Outcome` and `RefusalReason` are open vocabularies: treat a value you do not know as a problem, never as success.

| `RefusalReason` | Meaning | What to do |
|---|---|---|
| `PlayMode` | The Editor is in Play Mode. | Ask a human to stop Play Mode, then retry. |
| `Compiling` | The Editor is compiling scripts. | Wait, then retry. |
| `Updating` | The Editor is importing assets (`isUpdating`). | Wait, then retry. |
| `Reentrant` | An AddressTeller automation operation is already running. | Wait, then retry. |
| `AddressablesNotConfigured` | The project has no Addressables settings, or (for an operation that evaluates rules, preview or execution) the settings have no writable group: reading Addressables' default group would create one, and a preview or a read must not write, and an execution must not write what it did not plan. | Ask a human to set up Addressables, or to create a writable group in the Addressables Groups window. |
| `SettingsLoadFailed`, `LedgerLoadFailed` | AddressTeller's settings file or label ledger could not be loaded (`Message` says why). | A human repairs the file. Do not edit or delete it yourself. |
| `RuleConfigureFailed` | A rule's `Configure()` threw, or the settings are inconsistent. | A human fixes the rule. |
| `ValidationFailed` | `validateFirst` found a blocking problem. | Show the `Validate` result to a human. |
| `DuplicateAssetEntry` | The same asset has an entry in two or more groups. | A human cleans it up (manually, or with the missing-asset repair). See [Troubleshooting](operations.md#troubleshooting). |
| `SnapshotSaveFailed`, `SnapshotLoadFailed` | A snapshot could not be saved or read. | Ask a human to check the snapshot folder or the file. |
| `NoUndoTarget` | There is no automatic snapshot to undo to. | Do nothing and tell a human. |
| `PathOutOfScope` | A path argument is outside what the operation accepts: outside the project's asset folders or the snapshot folder, not following the snapshot file naming rule, or not existing. | Fix the argument (`Message` says which). If a file was just added outside the Editor, call `RefreshAssetDatabase` first. |
| `InvalidArgument` | An argument names something that does not exist: a group, a rule class, or an enum value. | Fix the argument (`Message` says which). |
| `OwnershipUnknown` | Group ownership could not be determined for `ClearAll` with scope `Managed`. | Ask a human to confirm. |
| `PlanMismatch` | The state changed after the preview. The result carries the new plan and a summary of how it differs. | Present the new preview to a human. Do not loop on the new `PlanId`. |
| `UnresolvedPackages` | Packages in the manifest are not resolved, so assets inside them only look missing (`RemoveEntriesForMissingAssets`). | Ask a human to install or repair the packages, then start again from `RefreshAssetDatabase`. |
| `AutoSnapshotProtected` | Automatic snapshots are rotated by AddressTeller and cannot be deleted through the API (`DeleteSnapshot`). | Do nothing; leave it to the rotation. |

## Going back

What a run leaves to return to depends on the operation. `PreExecutionSnapshotPath` in the result is the snapshot taken before the writes, when there is one. Entries whose asset no longer exists are skipped by a restore, and a restore never removes entries.

| Operation | Snapshot before the run | How to go back |
|---|---|---|
| `ApplyAll` | An `Auto/` snapshot when `AutoSnapshotBeforeApplyAll` is on (`Details.UndoAvailable` in the preview). | `UndoLastApply`. When the setting is off, nothing is taken: only a snapshot you saved yourself with `SaveSnapshot` can restore the addresses, groups and labels of entries that existed (`Exact` also removes labels that are not in the snapshot, such as ones the apply added), and entries the apply added stay. |
| `UndoLastApply` | None. | Nothing returns the state before the undo unless you called `SaveSnapshot` first; then `RestoreSnapshot` brings that snapshot's entries back. |
| `ClearAll` | A `Clear/` snapshot, always. If it cannot be saved, nothing is removed. | `RestoreSnapshot` with that path. |
| `RemoveEntriesForMissingAssets` | A `Clear/` snapshot, always. | `RestoreSnapshot` with that path. A restore skips entries whose asset is still missing, so an entry does not come back until its asset does. |
| `RestoreSnapshot` (either mode) | None. | Call `SaveSnapshot` first. `Additive` overwrites the address and group of the entries it restores; `Exact` also removes labels that are not in the snapshot. |
| `RemoveUnusedManagedLabels` | None. | Nothing: label definitions are not part of a snapshot. |
| `DeleteSnapshot` | None (the file is the snapshot). | Nothing. |

The `Auto/` folder is shared with the menu: the `Apply All` and `Apply with Validate` menu items and `ApplyAll` of this API save into it and rotate together (`AutoSnapshotRetention`). After an agent's `ApplyAll`, a human's `Tools/AddressTeller/Undo Last Apply` goes back to the state before the agent's run, not to the state before the human's own earlier apply.

## Receiving results

The normal way is the return value of the call. Choose a timeout for your execution mechanism that fits the operation: evaluating every asset against every rule (`Validate`, the preview of `ApplyAll`) takes longer as the project grows.

If the execution mechanism times out, the operation it started keeps running to the end, and a call made meanwhile may be queued or may not run at all, because the Editor's main thread is busy. So a timeout is not a failure, and re-running the operation is not the first thing to do. To recover a result:

1. Call `GetLastResultJson()` before calling the operation again. It returns the last result file as is, or an empty string when none has been recorded.
2. Check that it is yours: its `Operation` equals the operation you called and its `RequestedPlanId` equals the `PlanId` you passed. (`PlanId` alone can differ: a refusal because the state changed carries the new plan's id there.)
3. A result whose `Outcome` and `FinishedAtUtc` are empty is a run in progress. If its `EditorPid` differs from the `EditorPid` of the current Editor (also in `Describe()`), the Editor stopped while writing: show `PreExecutionSnapshotPath` to a human and check the state with `Validate`. If it is the same, the Editor has not restarted; wait a little and read the file again.
4. If your call was queued behind another command and never ran, wait a little and call again.
5. The same `PlanId` executed twice never applies twice: the second call is `PlanMismatch` or `NoChanges`.
6. Do not stop a writing operation by cancelling the job or the command that runs it.

The result file is `Library/AddressTeller/LastOperationResult.json` under the project root (the path is also in `Describe()`). Only the executing call of a two-step operation (the one with a `planId`) writes it, in two steps: a result with empty `Outcome` and `FinishedAtUtc` and `WriteStarted` `true` once, just before the first write to Addressables (after the pre-execution snapshot), and the final result when the operation ends. A call that was stopped before the operation began (Play Mode, compiling, importing, another operation running, settings or Addressables not available) does not touch the file. Previews, read operations, `Describe`, `GetLastResultJson`, `RefreshAssetDatabase` and `SaveSnapshot` never write it, so they cannot overwrite a result you want to recover. A failure to write the file does not change the result of the operation. The menu items and the Snapshot Manager window do not write it.

The path and structure of this file and of the result JSON are covered by the [Compatibility Policy](compatibility.md#10-automation-api-result-json).

## Glossary

| Term | Meaning |
|---|---|
| Preview | Two things, kept apart. The **preview** of a two-step operation is the call without `planId`: it writes nothing and returns a `PlanId` (the first of the two steps). The **read-only previews** `PreviewAssets`, `PreviewGroup` and `PreviewRule` are read operations that show what applying the rules would change; they return no `PlanId` and are not the first step of anything. |
| `PlanId` | Identifies the plan a preview computed. Passing it back executes exactly that plan, if the state is unchanged. Its format is not part of the contract. It is not a human approval. |
| `PlannedChanges` / `AppliedChanges` | `PlannedChanges` is what an operation intends to change (in a preview, or the read operations that fill it). `AppliedChanges` is what an execution changed, measured before and after. `PlannedMatchesActual` says whether they are equal. |
| `Drift` | A key of the `CheckCLI` report: the not-yet-applied difference between the rules and Addressables. Not the same as `PlannedChanges`, which belongs to one operation (though `Validate` fills `PlannedChanges` with the same kind of difference). |
| Managed | In `ClearAll`'s scope `Managed`: the groups AddressTeller owns (groups a rule declares with `Address()`). In `RemoveUnusedManagedLabels`: labels whose names AddressTeller recorded in its label ledger. |
| `Outcome` | `Previewed`, `NoChanges`, `Executed`, `Refused`, `Failed`. `Refused`: a precondition was not met and nothing was written. `Failed`: it could not complete (an exception, a failed write); if `WriteStarted` is `true` it may be partly applied (`PartiallyApplied`). |
| `WriteStarted` | The operation started writing to Addressables (or, for `DeleteSnapshot`, started deleting the file). `SaveSnapshot` writes only a snapshot file, so it stays `false`. |

## Running the calls

Any mechanism that can run C# on the Editor's main thread will do: the Unity CLI, an Editor script, a test. The calls themselves do not depend on the mechanism. What follows is one example, with the Unity CLI. The command-line options belong to the Unity CLI and can change between its versions. The behavior described here of `script eval` (its `--timeout` and `--detach`) and of `unity job status` was observed with the `com.unity.pipeline` package at version 1.0.1.

Use `unity command script eval`. Its `--timeout` is in seconds (the default is 30). Do not use the older `unity command eval`: with an earlier `com.unity.pipeline` (0.6.0-exp.1) it stopped a call after 5 seconds whatever `--timeout` said, and the Unity CLI warns that it is deprecated in favour of `script eval`.

```
unity command script eval --code "return AddressTeller.Editor.AddressTellerAutomation.Describe();" --project-path <project> --timeout 60
```

A preview, then the execution with the `PlanId` from it:

```
unity command script eval --code "return AddressTeller.Editor.AddressTellerAutomation.ApplyAll().ToJson();" --project-path <project> --timeout 300
unity command script eval --code "return AddressTeller.Editor.AddressTellerAutomation.ApplyAll(\"<PlanId>\").ToJson();" --project-path <project> --timeout 300
```

Quoting depends on your shell. How a returned string is printed depends on the tool and its output format (for example, it may be escaped when the output is JSON); return the `ToJson()` text and parse that.

### Using Unity CLI jobs

For an operation that may take longer than you want to wait, `unity command script eval --detach` starts the call as a job and returns a job id. `unity job status <jobId>` reports the job's state and, once it has finished, its result (it answers while the job is running); `unity job wait <jobId>` waits for it. Two limits:

- A job does not survive a domain reload (the Unity CLI says so). Call `RefreshAssetDatabase` synchronously, not as a job: it can start a script compilation, and the reload that follows may drop the job's result.
- Do not cancel a job that is running a writing operation (`unity job cancel`). What it does to a synchronous operation that is already running has not been verified, and an operation cut off halfway can leave a partial state. Recover with `GetLastResultJson()` instead.

The result file does not depend on the Unity CLI or on jobs, so `GetLastResultJson()` works the same whichever mechanism you use.

## Describe

`Describe()` returns JSON text for a caller to read first. Its fields include the package version, `SchemaVersion` of the result JSON, the process id of the Editor, the operations with their category, arguments and defaults, the vocabulary of `Outcome` and `RefusalReason` with the recommended action for each, the recommended workflow, how to receive results, safety notes, and the values of the settings that bear on decisions (for example `MaxStaleRemovalsPerRun`, `AutoSnapshotBeforeApplyAll`, `AutoApplyOnImport`). It never refuses: it works in Play Mode, while compiling, and when the settings file is broken (a value that cannot be read is left empty and `Settings.Error` says why). Its `Documentation` field points to this file.

The JSON of `Describe()` is **not a contract**. It is written in English only, its keys and wording may change in any release, and you should read it rather than build code that depends on its shape. The result JSON of the other operations (`AddressTellerOperationResult`) is the contract; see the [Compatibility Policy](compatibility.md#10-automation-api-result-json).

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Describe() の中身を組み立てる。文面は英語のみ（エージェントが読む JSON のため）。操作の表は
    /// <see cref="AutomationOperationCatalog"/>、語彙は <see cref="AddressTellerOutcomes"/> と
    /// <see cref="AddressTellerRefusalReasons"/> に対応させる（語彙と説明の一致はテストが守る）。
    /// 設定値の読み込みに失敗しても例外にせず、読めなかった値を空にして理由を添える。
    /// </summary>
    internal static class AutomationDescriptionBuilder
    {
        /// <summary>設定値を読む前に確かめるゲート。失敗の理由を返す（成功なら null）。テストで差し替える。</summary>
        internal static Func<string> s_settingsGateError = () =>
        {
            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            return gate.Success ? null : (gate.Error ?? "The AddressTeller settings could not be loaded.");
        };

        /// <summary>Describe() の JSON。組み立てに失敗しても例外は投げず、Error に理由を入れた JSON を返す。</summary>
        internal static string BuildJson()
        {
            var description = new AutomationDescription();
            try
            {
                description = Build();
            }
            catch (Exception e)
            {
                // Describe は拒否も例外もしない。ここまで組み立てられたものを捨てて、理由だけを返す。
                Debug.LogException(e);
                description.Error = $"{e.GetType().Name}: {e.Message}";
            }

            return JsonUtility.ToJson(description, true);
        }

        internal static AutomationDescription Build()
        {
            var description = new AutomationDescription
            {
                PackageVersion = SafePackageVersion(),
                EditorPid = AutomationResultConverter.EditorPid,
                Purpose = "AddressTeller automation API: inspect and (in two confirmed steps) change the project's Addressables "
                    + "address, group and label assignment from code running in the Editor.",
                Documentation = "See Documentation~/automation.md in the AddressTeller package for how to run these calls from your execution mechanism.",
                DefaultDetailLimit = AddressTellerOperationResult.DefaultDetailLimit,
            };

            description.Categories.AddRange(AutomationOperationCatalog.Categories);
            description.Operations.AddRange(AutomationOperationCatalog.Operations);
            description.Outcomes.AddRange(OutcomeEntries());
            description.RefusalReasons.AddRange(RefusalReasonEntries());
            description.Workflow.AddRange(WorkflowSteps());
            description.ReadingResults.AddRange(ReadingNotes());
            description.Safety.AddRange(SafetyNotes());
            description.Results = ResultFileDescription();
            description.Settings = ReadSettings();
            return description;
        }

        private static string SafePackageVersion()
        {
            try
            {
                return AddressTellerSnapshotService.GetPackageVersion();
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        // ---------------------------------------------------------------------------------
        // 語彙の説明
        // ---------------------------------------------------------------------------------

        private static IEnumerable<AutomationVocabularyEntry> OutcomeEntries()
        {
            yield return Entry(AddressTellerOutcomes.Previewed,
                "Nothing was written. The result describes what would happen and carries a PlanId to confirm it with.",
                "Show Summary.Text and Cautions to a human, then call the same operation again with the PlanId to execute it.");
            yield return Entry(AddressTellerOutcomes.NoChanges,
                "There was nothing to do. No PlanId is returned.",
                "Nothing to confirm. Do not retry.");
            yield return Entry(AddressTellerOutcomes.Executed,
                "The operation ran to completion. For an operation of Category Read this only means the read finished: nothing was written.",
                "Read the result. After a write, compare AppliedChanges with the preview's PlannedChanges.");
            yield return Entry(AddressTellerOutcomes.Refused,
                "A precondition was not met and nothing was written. RefusalReason says why.",
                "Follow the recommended action of the RefusalReason.");
            yield return Entry(AddressTellerOutcomes.Failed,
                "The operation threw or was cancelled. If WriteStarted is true it may have been applied partially (PartiallyApplied).",
                "Read Message. If WriteStarted is true, tell a human: PreExecutionSnapshotPath (when set) is a snapshot taken before the writes.");
        }

        private static IEnumerable<AutomationVocabularyEntry> RefusalReasonEntries()
        {
            yield return Entry(AddressTellerRefusalReasons.PlayMode,
                "The Editor is in Play Mode.", "Ask a human to stop Play Mode, then retry.");
            yield return Entry(AddressTellerRefusalReasons.Compiling,
                "The Editor is compiling scripts.", "Wait for compilation to finish, then retry.");
            yield return Entry(AddressTellerRefusalReasons.Updating,
                "The Editor is importing assets (isUpdating).", "Wait for the import to finish, then retry.");
            yield return Entry(AddressTellerRefusalReasons.AddressablesNotConfigured,
                "No Addressables settings exist in the project, or, for an operation that evaluates rules, the settings have no writable group (evaluating rules could make Addressables create one).",
                "Ask a human to set up Addressables, or to create a writable group in the Addressables Groups window.");
            yield return Entry(AddressTellerRefusalReasons.SettingsLoadFailed,
                "The AddressTeller settings file could not be loaded.",
                "Needs a human to repair the file (Message says why). Do not edit or delete it yourself.");
            yield return Entry(AddressTellerRefusalReasons.LedgerLoadFailed,
                "The label ledger file could not be loaded.",
                "Needs a human to repair the file (Message says why). Do not edit or delete it yourself.");
            yield return Entry(AddressTellerRefusalReasons.RuleConfigureFailed,
                "A rule's Configure() threw (an exception in the rule's code, or inconsistent settings).",
                "Needs a human to fix the rule.");
            yield return Entry(AddressTellerRefusalReasons.ValidationFailed,
                "Validation before the write found a blocking problem.",
                "Show the Validate result to a human.");
            yield return Entry(AddressTellerRefusalReasons.DuplicateAssetEntry,
                "The same asset has an entry in two or more groups.",
                "Needs a human: clean up the duplicate entries manually or with the missing-asset repair.");
            yield return Entry(AddressTellerRefusalReasons.SnapshotSaveFailed,
                "A snapshot could not be saved.", "Ask a human to check the snapshot folder.");
            yield return Entry(AddressTellerRefusalReasons.SnapshotLoadFailed,
                "A snapshot file could not be read.", "Ask a human to check the file (Message says why).");
            yield return Entry(AddressTellerRefusalReasons.NoUndoTarget,
                "There is no automatic snapshot to undo to.", "Do nothing and tell a human.");
            yield return Entry(AddressTellerRefusalReasons.PathOutOfScope,
                "A path argument is outside what the operation accepts: a path outside the project's asset folders or the snapshot folder, "
                    + "a snapshot file name that does not follow the naming rule, or a path that does not exist.",
                "Fix the argument (Message says which one). If a file was just added outside the Editor, call RefreshAssetDatabase first.");
            yield return Entry(AddressTellerRefusalReasons.InvalidArgument,
                "An argument names something that does not exist: an Addressables group, a rule class, or an enum value (such as ClearScope or SnapshotRestoreMode).",
                "Fix the argument (Message says which one; for a rule class it lists known names).");
            yield return Entry(AddressTellerRefusalReasons.OwnershipUnknown,
                "Group ownership could not be determined for a managed clear.", "Ask a human to confirm.");
            yield return Entry(AddressTellerRefusalReasons.PlanMismatch,
                "The state changed after the preview. The result carries the new plan and a summary of how it differs.",
                "Treat it as a signal that the state changed: present the new preview to a human again. Do not loop automatically on the new PlanId.");
            yield return Entry(AddressTellerRefusalReasons.Reentrant,
                "An AddressTeller automation operation is already running.", "Wait and retry.");
            yield return Entry(AddressTellerRefusalReasons.UnresolvedPackages,
                "Packages listed in the manifest are not resolved, so missing assets may only look missing.",
                "Ask a human to install or repair the packages, then start again from RefreshAssetDatabase.");
            yield return Entry(AddressTellerRefusalReasons.AutoSnapshotProtected,
                "Automatic snapshots are rotated by AddressTeller and cannot be deleted through this API.",
                "Do nothing; leave it to the rotation.");
        }

        private static AutomationVocabularyEntry Entry(string name, string meaning, string action)
            => new AutomationVocabularyEntry { Name = name, Meaning = meaning, RecommendedAction = action };

        // ---------------------------------------------------------------------------------
        // 運用の案内
        // ---------------------------------------------------------------------------------

        private static IEnumerable<string> WorkflowSteps()
        {
            yield return "Call RefreshAssetDatabase first so that files changed outside the Editor are imported. "
                + "If Details.CompilationStarted is true, wait: calls are refused with Compiling until compilation finishes and the domain reloads. "
                + "If Details.AutoApplyOnImport is true, the refresh itself may write entries, because Auto-apply on import runs outside this API.";
            yield return "Inspect with the operations of Category Read (Validate, ListUnmatchedAssets, PreviewAssets, PreviewGroup, PreviewRule, Explain, "
                + "ListSnapshots, CompareSnapshots, CompareSnapshotWithCurrent). They never write.";
            yield return "An operation of Category TwoStep writes only in its second step: call it without a planId to get a preview, "
                + "show Summary.Text and Cautions to a human, then call it again with the returned PlanId.";
            yield return "If you change files after a preview, call RefreshAssetDatabase again before executing; a changed state is reported as PlanMismatch.";
        }

        private static IEnumerable<string> ReadingNotes()
        {
            yield return "Outcome \"Executed\" on an operation of Category Read means the read completed. It does not mean anything was written.";
            yield return "Counts in Summary and in the change sets are always totals. Detail arrays are cut at detailLimit, and Truncated is true when any of them was.";
            yield return "PlannedChanges is what an operation would change; AppliedChanges is what it changed. Neither is the Drift of the CheckCLI report, which is the not-yet-applied difference between the rules and Addressables.";
            yield return "Outcome and RefusalReason are open vocabularies: treat a value you do not know as a problem, not as success.";
            yield return "Operations that take a path refuse with PathOutOfScope when it is not valid, and operations that take a group or rule name refuse with InvalidArgument when it does not exist; they do not throw.";
            yield return "If the last script compilation failed, a completed result of an operation that evaluates rules (not the snapshot operations or RefreshAssetDatabase) carries a Caution: the rules used may be from before the latest edits. Ask a human to fix the compile errors first.";
        }

        private static IEnumerable<string> SafetyNotes()
        {
            yield return "A PlanId only proves that the state is unchanged since the preview. It is not a human's approval: show Summary.Text and Cautions to a human before executing.";
            yield return "If a preview reports Details.ExceedsConfiguredLimit=true, ask a human before executing. A confirmed (PlanId) execution is not stopped by MaxStaleRemovalsPerRun, "
                + "so the preview is the only place that limit is checked.";
            yield return "On PlanMismatch, do not retry automatically with the new PlanId. Present the new preview to a human.";
            yield return "Do not edit or delete AddressTeller's settings, label ledger or snapshot files yourself.";
        }

        private static AutomationResultFileDescription ResultFileDescription()
        {
            var file = new AutomationResultFileDescription
            {
                FileRelativePath = LastOperationResultFile.RelativePath,
                FileAbsolutePath = LastOperationResultFile.AbsolutePath,
            };

            file.Notes.Add("Receive a result as the return value of the call; that is the normal way. Choose a timeout of your execution mechanism that fits the operation.");
            file.Notes.Add("If your execution mechanism times out, the operation it started keeps running to the end. A call made meanwhile may be queued or may not run at all; wait and call again.");
            file.Notes.Add("If you lost a return value, call GetLastResultJson before calling the operation again. Only the executing call (the one with a planId) of a TwoStep operation writes the file; "
                + "previews, read operations, Describe, GetLastResultJson, RefreshAssetDatabase and snapshot saves do not, so a result you need to recover is never overwritten by them.");
            file.Notes.Add("Check that the recovered result is yours: its Operation and RequestedPlanId must match your request (PlanId alone can differ when a refusal carries a new plan).");
            file.Notes.Add("A result whose Outcome and FinishedAtUtc are empty is a run in progress. If its EditorPid differs from this Editor's EditorPid, the Editor stopped while writing: "
                + "show PreExecutionSnapshotPath to a human and check the state with Validate.");
            file.Notes.Add("Running the same PlanId again gives PlanMismatch or NoChanges, never a second application.");
            return file;
        }

        // ---------------------------------------------------------------------------------
        // 設定値
        // ---------------------------------------------------------------------------------

        private static AutomationSettingsDescription ReadSettings()
        {
            var settings = new AutomationSettingsDescription();
            var entries = new (string Name, Func<string> Read, string Meaning)[]
            {
                ("MaxStaleRemovalsPerRun", () => Text(AddressTellerSettings.MaxStaleRemovalsPerRun),
                    "Per-run limit on removing stale entries (0 = unlimited). It protects non-interactive runs (Auto-apply on import, CLI). A PlanId-confirmed execution is not stopped by it; check ExceedsConfiguredLimit in the preview."),
                ("CleanupStaleEntries", () => Text(AddressTellerSettings.CleanupStaleEntries),
                    "When true, applying removes entries of assets that no longer match any rule from groups AddressTeller owns."),
                ("RemoveStaleManagedLabels", () => Text(AddressTellerSettings.RemoveStaleManagedLabels),
                    "When true, applying removes labels AddressTeller wrote earlier that the rules no longer produce."),
                ("AutoSnapshotBeforeApplyAll", () => Text(AddressTellerSettings.AutoSnapshotBeforeApplyAll),
                    "When true, an apply from the menu (Apply All, Apply with Validate) or through this API first saves an automatic snapshot (SnapshotFolder/Auto) so the state before the run can be restored with UndoLastApply. "
                    + "Auto-apply on import and the CLI (ApplyAllCLI, ApplyWithValidateCLI) never take one, so those runs cannot be undone that way. When false, no apply takes one."),
                ("AutoSnapshotRetention", () => Text(AddressTellerSettings.AutoSnapshotRetention),
                    "Number of automatic snapshots kept; older ones are removed when a new one is saved."),
                ("AutoApplyOnImport", () => Text(AddressTellerSettings.PostprocessEnabled),
                    "When true, rules are applied automatically whenever assets are imported, outside this API and without a preview. RefreshAssetDatabase can trigger it."),
                ("AutoCreateMissingGroups", () => Text(AddressTellerSettings.AutoCreateMissingGroups),
                    "When true, a group a rule names that does not exist is created when applying. When false it is a problem (GroupNotFound) and nothing is created."),
                ("StrictRuleOverlaps", () => Text(AddressTellerSettings.StrictRuleOverlaps),
                    "When true, an undeclared overlap between rules that produce an address is a blocking problem."),
                ("SnapshotFolder", () => AddressTellerSettings.GetSnapshotFolderAbsolutePath(),
                    "Absolute path of the folder snapshots are saved under (Auto and Clear are subfolders). Snapshot paths passed to this API must be inside it."),
            };

            var gateError = SafeGateError();
            settings.Available = gateError == null;
            settings.Error = gateError ?? string.Empty;

            foreach (var (name, read, meaning) in entries)
            {
                var value = new AutomationSettingValue { Name = name, Meaning = meaning };
                if (settings.Available)
                {
                    try
                    {
                        value.Value = read();
                    }
                    catch (Exception e)
                    {
                        // 1 つの値が読めなくても Describe は返す。読めなかった値は空のままにして、全体の理由に足す。
                        settings.Error = string.IsNullOrEmpty(settings.Error)
                            ? $"{name}: {e.Message}"
                            : settings.Error + $" {name}: {e.Message}";
                    }
                }

                settings.Values.Add(value);
            }

            if (!string.IsNullOrEmpty(settings.Error)) settings.Available = false;
            return settings;
        }

        private static string SafeGateError()
        {
            try
            {
                return s_settingsGateError();
            }
            catch (Exception e)
            {
                return $"The AddressTeller settings could not be checked: {e.Message}";
            }
        }

        private static string Text(bool value) => value ? "true" : "false";

        private static string Text(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}

using System.Collections.Generic;

namespace AddressTeller.Editor
{
    /// <summary>
    /// <see cref="AddressTellerAutomation"/> の public メソッドを説明する表（Describe() の操作一覧の元）。
    /// 操作を足したり引数を変えたりしたら、ここも合わせる。メソッドとこの表の一致は、リフレクションで
    /// 公開メソッドを列挙して照合するテストが守る。
    /// </summary>
    internal static class AutomationOperationCatalog
    {
        internal const string CategoryRead = "Read";
        internal const string CategoryAppendOnly = "AppendOnly";
        internal const string CategoryTwoStep = "TwoStep";
        internal const string CategorySync = "Sync";

        internal const string ReturnsResult = "AddressTellerOperationResult";
        internal const string ReturnsString = "string";

        /// <summary>操作の分類の説明。</summary>
        internal static IReadOnlyList<AutomationVocabularyEntry> Categories { get; } = new[]
        {
            new AutomationVocabularyEntry
            {
                Name = CategoryRead,
                Meaning = "Reads only. Nothing is written to Addressables or to disk. An operation of this category that returns an AddressTellerOperationResult "
                    + "is refused in Play Mode, while compiling or importing, and while another operation runs; a completed one has Outcome \"Executed\". "
                    + "GetLastResultJson and Describe return text instead: they are not refused (they work in Play Mode and while compiling) and have no Outcome of their own.",
            },
            new AutomationVocabularyEntry
            {
                Name = CategoryAppendOnly,
                Meaning = "Only adds new files (for example a snapshot) and never changes or removes existing state.",
            },
            new AutomationVocabularyEntry
            {
                Name = CategoryTwoStep,
                Meaning = "Changes state in two steps. A call without a planId is a preview that writes nothing and returns a PlanId; "
                    + "a call with that PlanId re-computes the plan, checks it still matches, and only then writes.",
            },
            new AutomationVocabularyEntry
            {
                Name = CategorySync,
                Meaning = "A single-step operation that synchronizes the Editor with the files on disk. It is not planned beforehand.",
            },
        };

        /// <summary>全操作。Describe() に載せる順。</summary>
        internal static IReadOnlyList<AutomationOperationDescription> Operations { get; } = new[]
        {
            Op("RefreshAssetDatabase", CategorySync, ReturnsResult,
                "Refreshes the AssetDatabase so that files changed outside the Editor are imported. Run it first. "
                + "Details.CompilationStarted reports whether the refresh started a script compilation; "
                + "Details.AutoApplyOnImport reports whether Auto-apply on import is on, in which case the refresh itself may write entries."),

            Op("Validate", CategoryRead, ReturnsResult,
                "Evaluates every rule against every asset and reports problems and notices, and what applying the rules would change (PlannedChanges), without writing. "
                + "Details.CheckExitCode is the exit code CheckCLI would return for the same state: 0 no difference and no problems, "
                + "1 the rules would change Addressables, 2 problems (or, with failOnUnmatched, unmatched assets).",
                Param("failOnUnmatched", "bool", "false",
                    "When true, an asset under a folder some rule declared that no rule matched also makes Details.CheckExitCode 2."),
                DetailLimitParam()),

            Op("ListUnmatchedAssets", CategoryRead, ReturnsResult,
                "Lists assets under folders that rules declare but that no rule gave an address or a label.",
                DetailLimitParam()),

            Op("PreviewAssets", CategoryRead, ReturnsResult,
                "Shows what applying all enabled rules would change for the given assets (PlannedChanges), without writing. "
                + "This is a read-only preview; it returns no PlanId.",
                Param("paths", "IReadOnlyList<string>", "",
                    "Asset paths under Assets/ or Packages/, with '/' separators. A folder is expanded to the assets below it. "
                    + "Every path must exist in the AssetDatabase (call RefreshAssetDatabase after adding files)."),
                DetailLimitParam()),

            Op("PreviewGroup", CategoryRead, ReturnsResult,
                "Shows what applying all enabled rules would change for the current members of one Addressables group, without writing. "
                + "This is a read-only preview; it returns no PlanId.",
                Param("groupName", "string", "", "Name of an existing Addressables group (an unknown name is refused with InvalidArgument)."),
                DetailLimitParam()),

            Op("PreviewRule", CategoryRead, ReturnsResult,
                "Shows what applying only one rule class would change across the project, without writing. A disabled rule is previewed too. "
                + "This is a read-only preview; it returns no PlanId.",
                Param("ruleClassName", "string", "", "Full name (Type.FullName) of a rule class (an unknown name is refused with InvalidArgument)."),
                DetailLimitParam()),

            Op("Explain", CategoryRead, ReturnsResult,
                "Explains, for each asset, which rules matched or not and why, and the final verdict. Without writing.",
                Param("paths", "IReadOnlyList<string>", "",
                    "Asset paths under Assets/ or Packages/, with '/' separators. A folder is not expanded: it is explained as one asset itself, and the assets below it are not. Pass the assets themselves."),
                DetailLimitParam()),

            Op("ListSnapshots", CategoryRead, ReturnsResult,
                "Lists the snapshot files under the snapshot folder that follow the snapshot naming rule (AddressTellerSnapshot_*.json), newest first. "
                + "Each has a Kind: Manual, Auto (taken automatically before an apply) or Clear (taken before a clear). Every listed path is accepted by the Compare operations.",
                Param("includeAuto", "bool", "true", "When false, the automatic snapshots under SnapshotFolder/Auto are left out."),
                DetailLimitParam()),

            Op("CompareSnapshots", CategoryRead, ReturnsResult,
                "Compares two snapshot files. PlannedChanges is the change from the first snapshot to the second. Snapshots lists them in that order.",
                Param("beforePath", "string", "", "Absolute path of the earlier snapshot, as returned by ListSnapshots."),
                Param("afterPath", "string", "", "Absolute path of the later snapshot, as returned by ListSnapshots."),
                DetailLimitParam()),

            Op("CompareSnapshotWithCurrent", CategoryRead, ReturnsResult,
                "Compares a snapshot file with the current Addressables state. PlannedChanges is the change from the snapshot to the current state.",
                Param("snapshotPath", "string", "", "Absolute path of the snapshot, as returned by ListSnapshots."),
                DetailLimitParam()),

            Op("SaveSnapshot", CategoryAppendOnly, ReturnsResult,
                "Saves the current Addressables state as a new snapshot file (Kind Manual) under the snapshot folder and returns it in Snapshots. "
                + "It only adds a file and takes no planId: Addressables is not changed. Take one before work that cannot be undone, "
                + "and before UndoLastApply or an Exact restore. It does not write the last-result file.",
                DetailLimitParam()),

            Op("ApplyAll", CategoryTwoStep, ReturnsResult,
                "Applies all enabled rules to the whole project. Without planId it previews (nothing is written) and returns a PlanId with PlannedChanges and, in Details, "
                + "StaleRemovalCount, MaxStaleRemovalsPerRun, ExceedsConfiguredLimit and UndoAvailable. With that PlanId it computes the plan again and applies it only if it is the same, "
                + "then reports AppliedChanges and PlannedMatchesActual. When AutoSnapshotBeforeApplyAll is on it first saves an automatic snapshot (SnapshotFolder/Auto, Comment "
                + "\"AddressTellerAutomation.ApplyAll\", returned as PreExecutionSnapshotPath) that UndoLastApply can return to. Entries it would remove are in the preview: confirm them with a human first.",
                Param("planId", "string", "null", "The PlanId of a preview of this operation with the same validateFirst. null or empty previews."),
                Param("validateFirst", "bool", "true",
                    "When true, a blocking validation problem (the ones the Apply with Validate menu item stops for) makes the preview and the execution Refused with ValidationFailed. "
                    + "Pass false only when a human decided to apply despite such problems. It is part of the plan: a PlanId from a preview with another value is a PlanMismatch."),
                DetailLimitParam()),

            Op("UndoLastApply", CategoryTwoStep, ReturnsResult,
                "Returns Addressables to the latest automatic snapshot (SnapshotFolder/Auto, taken before the last apply). Without planId it previews (the target snapshot is in Snapshots) "
                + "and returns a PlanId; with that PlanId it computes the plan again and applies it only if it is the same. Entries added since are removed only from groups AddressTeller owns, "
                + "and labels added since may be removed. No snapshot is taken before it, so call SaveSnapshot first to keep the current state.",
                Param("planId", "string", "null", "The PlanId of a preview of this operation. null or empty previews."),
                DetailLimitParam()),

            Op("ClearAll", CategoryTwoStep, ReturnsResult,
                "Removes Addressables entries, and with them their addresses and labels. Without planId it previews (the entries to remove are in PlannedChanges) and returns a PlanId; "
                + "with that PlanId it computes the plan again and applies it only if it is the same. Before removing it saves a snapshot under SnapshotFolder/Clear "
                + "(returned as PreExecutionSnapshotPath) that RestoreSnapshot can return to; if that fails nothing is removed. "
                + "Scope Managed removes only entries in groups AddressTeller owns (Refused with OwnershipUnknown when a rule failed to configure); scope All removes every entry. Always confirm with a human first.",
                Param("planId", "string", "null", "The PlanId of a preview of this operation with the same scope. null or empty previews."),
                Param("scope", "ClearScope", "Managed",
                    "Managed: only entries in groups AddressTeller owns. All: every Addressables entry, including those AddressTeller does not own. It is part of the plan: a PlanId from a preview with another scope is a PlanMismatch."),
                DetailLimitParam()),

            Op("RestoreSnapshot", CategoryTwoStep, ReturnsResult,
                "Restores a snapshot file into the current Addressables state. Without planId it previews (what would be added or changed is in PlannedChanges, the snapshot entries it would skip are in Items with the reason) "
                + "and returns a PlanId; with that PlanId it computes the plan again and applies it only if it is the same. It never removes entries. "
                + "Both modes overwrite the address and group of the entries they restore. No snapshot is taken before it (PreExecutionSnapshotPath stays empty), so it cannot be undone through AddressTeller: call SaveSnapshot first. "
                + "Exact mode also removes labels that are not in the snapshot. Confirm with a human before executing, in either mode.",
                Param("path", "string", "", "Absolute path of the snapshot, as returned by ListSnapshots. It must be inside the snapshot folder and follow the snapshot file naming rule (otherwise PathOutOfScope)."),
                Param("mode", "SnapshotRestoreMode", "",
                    "Additive: add the snapshot's labels to the current ones. Exact: make the labels equal to the snapshot's. There is no default."),
                Param("planId", "string", "null", "The PlanId of a preview of this operation with the same path and mode. null or empty previews."),
                DetailLimitParam()),

            Op("RemoveUnusedManagedLabels", CategoryTwoStep, ReturnsResult,
                "Removes the definitions of labels AddressTeller wrote earlier that no entry uses now. Without planId it previews (the label definitions are in Items, kind UnusedLabel) and returns a PlanId; "
                + "with that PlanId it computes the plan again and applies it only if it is the same (the removed ones are in Items, kind RemovedLabel). "
                + "No entry changes, so PlannedChanges and AppliedChanges stay empty. No snapshot is taken before it, so it cannot be undone through AddressTeller. Label definitions AddressTeller did not write are never touched.",
                Param("planId", "string", "null", "The PlanId of a preview of this operation. null or empty previews."),
                DetailLimitParam()),

            Op("RemoveEntriesForMissingAssets", CategoryTwoStep, ReturnsResult,
                "Removes the entries whose asset no longer exists. Without planId it previews (the entries are in PlannedChanges, each with its cached Path, which may be empty, and a Note: UnderAssets, UnderPackages or NoCachedPath; "
                + "Details has PendingImportCount and PackageCheck) and returns a PlanId; with that PlanId it computes the plan again and applies it only if it is the same. "
                + "Refused with UnresolvedPackages when a package in the manifest is not resolved, because assets inside it look missing. "
                + "Before removing it saves a snapshot under SnapshotFolder/Clear (returned as PreExecutionSnapshotPath) that RestoreSnapshot can return to; an entry whose asset came back or is waiting to be imported is kept (Items KeptBecauseExists, KeptBecausePendingImport). "
                + "An asset may only be temporarily unavailable: always confirm with a human first.",
                Param("planId", "string", "null", "The PlanId of a preview of this operation. null or empty previews."),
                DetailLimitParam()),

            Op("DeleteSnapshot", CategoryTwoStep, ReturnsResult,
                "Deletes one snapshot file. Without planId it previews (the file is in Snapshots) and returns a PlanId; with that PlanId it computes the plan again "
                + "(the path and the file's content) and deletes the file only if it is the same. Addressables is not changed, so PlannedChanges and AppliedChanges stay empty, "
                + "and no snapshot is taken before it (PreExecutionSnapshotPath stays empty): the deletion cannot be undone, so always confirm with a human first. "
                + "A path that is not a snapshot file inside the snapshot folder is refused with PathOutOfScope; an automatic snapshot (SnapshotFolder/Auto) is refused with AutoSnapshotProtected, "
                + "because AddressTeller rotates them. A Clear snapshot (SnapshotFolder/Clear) is the way back from a Clear or a Missing repair: the preview says so in Cautions. "
                + "A file that does not exist is NoChanges. When the snapshot folder is inside Assets the .meta file is deleted too and the AssetDatabase is not refreshed: call RefreshAssetDatabase afterwards.",
                Param("path", "string", "", "Absolute path of the snapshot, as returned by ListSnapshots. It must be inside the snapshot folder and follow the snapshot file naming rule (otherwise PathOutOfScope)."),
                Param("planId", "string", "null", "The PlanId of a preview of this operation with the same path. null or empty previews."),
                DetailLimitParam()),

            Op("GetLastResultJson", CategoryRead, ReturnsString,
                "Returns the contents of the last-result file as is, so a result whose return value was lost can be recovered. "
                + "An empty string means no result has been recorded. A file that cannot be read is reported as a Failed result in the text. "
                + "It is not refused: it works in Play Mode and while compiling."),

            Op("Describe", CategoryRead, ReturnsString,
                "Returns this description as JSON. It never refuses (it works in Play Mode and while compiling): values that cannot be read are left empty with the reason."),
        };

        private static AutomationOperationDescription Op(string name, string category, string returns, string summary, params AutomationParameterDescription[] parameters)
            => new AutomationOperationDescription
            {
                Name = name,
                Category = category,
                Returns = returns,
                Summary = summary,
                Parameters = new List<AutomationParameterDescription>(parameters),
            };

        private static AutomationParameterDescription Param(string name, string type, string defaultValue, string description)
            => new AutomationParameterDescription { Name = name, Type = type, Default = defaultValue, Description = description };

        private static AutomationParameterDescription DetailLimitParam()
            => Param("detailLimit", "int?", "null",
                "Maximum number of elements in each detail array of the result. null uses the default "
                + $"({AddressTellerOperationResult.DefaultDetailLimit}). Counts in Summary are always totals; Truncated is true when an array was cut.");
    }
}

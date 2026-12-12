using System;
using System.Collections.Generic;

namespace AddressTeller.Editor
{
    // JsonUtility はフィールド名をそのままキーにし、継承も null も扱えない。そのため、操作ごとに型を分けず、
    // どの操作でも同じ形の部品（変更・項目・問題・スナップショット）を組み合わせる。キー名は契約（compatibility.md）。

    /// <summary>Counts and a one-line description of an operation result. Counts are always totals, even when detail arrays are truncated.</summary>
    [Serializable]
    public sealed class AddressTellerResultSummary
    {
        /// <summary>One-line English description of the result, meant to be shown to a human as is.</summary>
        public string Text = "";

        /// <summary>Number of problems (<see cref="AddressTellerResultIssue.Ok"/> is false) in <see cref="AddressTellerOperationResult.Issues"/>, before truncation.</summary>
        public int IssueCount;

        /// <summary>Number of report-only notices (<see cref="AddressTellerResultIssue.Ok"/> is true) in <see cref="AddressTellerOperationResult.Issues"/>, before truncation.</summary>
        public int NoticeCount;

        /// <summary>
        /// Total number of elements of the main array of the operation before truncation: <see cref="AddressTellerOperationResult.Items"/>,
        /// <see cref="AddressTellerOperationResult.Snapshots"/> or <see cref="AddressTellerOperationResult.ExplainAssets"/>, whichever the
        /// operation fills. <see cref="ItemCounts"/> breaks down <see cref="AddressTellerOperationResult.Items"/> only.
        /// </summary>
        public int ItemCount;

        /// <summary>Number of <see cref="AddressTellerOperationResult.Items"/> (only those, not the other main arrays) per <see cref="AddressTellerResultItem.Kind"/>, before truncation, in Ordinal order of kind.</summary>
        public List<AddressTellerResultCount> ItemCounts = new();
    }

    /// <summary>A named count.</summary>
    [Serializable]
    public sealed class AddressTellerResultCount
    {
        /// <summary>What is counted (for <see cref="AddressTellerResultSummary.ItemCounts"/>, an item kind).</summary>
        public string Name = "";

        /// <summary>The count.</summary>
        public int Count;
    }

    /// <summary>
    /// Address, group and labels of one entry. Empty for the side of a change where the entry does not exist
    /// (the <c>Before</c> of an addition, the <c>After</c> of a removal).
    /// </summary>
    [Serializable]
    public sealed class AddressTellerEntryState
    {
        /// <summary>Address of the entry.</summary>
        public string Address = "";

        /// <summary>Name of the group the entry belongs to.</summary>
        public string GroupName = "";

        /// <summary>Labels of the entry, in Ordinal order.</summary>
        public List<string> Labels = new();
    }

    /// <summary>
    /// One entry-level change an operation plans to make (<see cref="AddressTellerOperationResult.PlannedChanges"/>)
    /// or made (<see cref="AddressTellerOperationResult.AppliedChanges"/>).
    /// This is not the <c>Drift</c> of the CheckCLI report, which is the not-yet-applied difference between the rules and Addressables.
    /// </summary>
    [Serializable]
    public sealed class AddressTellerEntryChange
    {
        /// <summary>GUID of the asset.</summary>
        public string Guid = "";

        /// <summary>Asset path at the time the result was built. Empty when it cannot be resolved (for example a deleted asset).</summary>
        public string Path = "";

        /// <summary>"Added", "Removed" or "Changed".</summary>
        public string ChangeType = "";

        /// <summary>State before the change.</summary>
        public AddressTellerEntryState Before = new();

        /// <summary>State after the change.</summary>
        public AddressTellerEntryState After = new();

        /// <summary>
        /// Free-form hint set by some operations, empty otherwise. For <c>RemoveEntriesForMissingAssets</c> it is
        /// "UnderAssets", "UnderPackages" or "NoCachedPath", classifying the entry's cached asset path (<see cref="Path"/>).
        /// </summary>
        public string Note = "";
    }

    /// <summary>
    /// Entry-level changes of one stage (planned or applied).
    /// The counts are totals; <see cref="Entries"/> may be truncated (see <see cref="AddressTellerOperationResult.Truncated"/>).
    /// </summary>
    [Serializable]
    public sealed class AddressTellerChangeSet
    {
        /// <summary>Number of added entries, before truncation.</summary>
        public int AddedCount;

        /// <summary>Number of removed entries, before truncation.</summary>
        public int RemovedCount;

        /// <summary>Number of changed entries, before truncation.</summary>
        public int ChangedCount;

        /// <summary>
        /// The changes, removals first, then changes, then additions, each by GUID in Ordinal order,
        /// so that truncation keeps the most consequential ones.
        /// </summary>
        public List<AddressTellerEntryChange> Entries = new();
    }

    /// <summary>
    /// One affected thing that is not an entry change. What <see cref="Kind"/> and the other fields mean
    /// depends on the operation; see the Automation API Result JSON section of the Compatibility Policy.
    /// </summary>
    [Serializable]
    public sealed class AddressTellerResultItem
    {
        /// <summary>
        /// What this item is (open vocabulary): "RestoreSkipped", "RestoreIssue", "UnusedLabel", "RemovedLabel", "GroupToCreate",
        /// "KeptBecauseExists", "KeptBecausePendingImport", "UnmatchedAsset".
        /// </summary>
        public string Kind = "";

        /// <summary>Identifier of the item: a GUID, a label name, a group name or an asset path, depending on <see cref="Kind"/>.</summary>
        public string Id = "";

        /// <summary>Display name, usually the address. Empty when there is none.</summary>
        public string Name = "";

        /// <summary>Name of the group involved. Empty when there is none.</summary>
        public string GroupName = "";

        /// <summary>Asset path, when known. Empty otherwise.</summary>
        public string Path = "";

        /// <summary>Short machine-readable reason (for "RestoreSkipped": InvalidEntry, GroupNotFound, Missing or PendingImport).</summary>
        public string Reason = "";

        /// <summary>Human-readable detail. Empty when there is none.</summary>
        public string Detail = "";

        /// <summary>Labels of the entry, in Ordinal order. Empty when not applicable.</summary>
        public List<string> Labels = new();
    }

    /// <summary>
    /// One validation problem or notice. Mirrors the semantics of
    /// <see cref="ValidationResult.IsOk"/> and <see cref="ValidationResult.IsBlocking"/>.
    /// </summary>
    [Serializable]
    public sealed class AddressTellerResultIssue
    {
        /// <summary>Asset path the issue is about. Empty for issues that are not about one asset.</summary>
        public string Path = "";

        /// <summary>Name of the <see cref="ValidationStatus"/> value.</summary>
        public string Status = "";

        /// <summary>Human-readable description.</summary>
        public string Message = "";

        /// <summary>True when the issue should abort a write (<see cref="ValidationResult.IsBlocking"/>).</summary>
        public bool Blocking;

        /// <summary>False when the issue is a problem, true for a notice (<see cref="ValidationResult.IsOk"/>).</summary>
        public bool Ok;
    }

    /// <summary>A snapshot file.</summary>
    [Serializable]
    public sealed class AddressTellerSnapshotInfo
    {
        /// <summary>Absolute path of the snapshot file.</summary>
        public string Path = "";

        /// <summary>File name.</summary>
        public string FileName = "";

        /// <summary>"Manual" (directly under the snapshot folder), "Auto" or "Clear" (the reserved subfolders).</summary>
        public string Kind = "";

        /// <summary>Capture time (UTC, ISO 8601). Empty when unknown.</summary>
        public string CapturedAtIso = "";

        /// <summary>Comment stored in the snapshot. Empty when none.</summary>
        public string Comment = "";

        /// <summary>Number of entries in the snapshot. 0 when the file could not be read.</summary>
        public int EntryCount;

        /// <summary>Why the file could not be read. Empty when it could.</summary>
        public string LoadError = "";
    }

    /// <summary>Whether packages listed in the manifest are resolved (see <c>RemoveEntriesForMissingAssets</c>).</summary>
    [Serializable]
    public sealed class AddressTellerPackageCheckInfo
    {
        /// <summary>True when the check could be performed. When false, "no unresolved package" cannot be concluded and <see cref="Error"/> says why.</summary>
        public bool Checked;

        /// <summary>Names of packages listed in the manifest but not resolved, in Ordinal order.</summary>
        public List<string> Names = new();

        /// <summary>Why the check could not be performed. Empty when it could.</summary>
        public string Error = "";
    }

    /// <summary>
    /// Operation-specific scalar facts. Each field is set only by the operation named in its documentation and
    /// is left at its default by every other operation.
    /// </summary>
    [Serializable]
    public sealed class AddressTellerOperationDetails
    {
        /// <summary>ApplyAll preview: number of entries the apply would remove as stale.</summary>
        public int StaleRemovalCount;

        /// <summary>ApplyAll preview: the configured per-run limit on stale removals (0 means unlimited).</summary>
        public int MaxStaleRemovalsPerRun;

        /// <summary>ApplyAll preview: true when <see cref="StaleRemovalCount"/> exceeds the configured limit. Confirm with a human before executing.</summary>
        public bool ExceedsConfiguredLimit;

        /// <summary>ApplyAll preview: true when the state before the run can be restored with <c>UndoLastApply</c>.</summary>
        public bool UndoAvailable;

        /// <summary>Validate: the exit code <c>CheckCLI</c> would produce for the same state.</summary>
        public int CheckExitCode;

        /// <summary>RefreshAssetDatabase: true when the refresh started a script compilation.</summary>
        public bool CompilationStarted;

        /// <summary>RefreshAssetDatabase: true when Auto-apply on import is on, so the refresh may write entries.</summary>
        public bool AutoApplyOnImport;

        /// <summary>SaveSnapshot, RestoreSnapshot: number of entries in the snapshot.</summary>
        public int SnapshotEntryCount;

        /// <summary>RemoveEntriesForMissingAssets: number of entries skipped because their asset is on disk but not imported yet.</summary>
        public int PendingImportCount;

        /// <summary>RemoveEntriesForMissingAssets: result of the unresolved-package check.</summary>
        public AddressTellerPackageCheckInfo PackageCheck = new();
    }
}

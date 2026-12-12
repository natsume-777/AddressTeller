using System;
using System.Collections.Generic;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// The result of an automation operation, serialized with <see cref="JsonUtility"/> (the JSON keys are exactly
    /// the C# field names). One type serves every operation: operation-specific information goes into the shared
    /// parts (<see cref="PlannedChanges"/>, <see cref="Items"/>, <see cref="Issues"/>, <see cref="Snapshots"/>,
    /// <see cref="Details"/>), because <see cref="JsonUtility"/> cannot serialize subclasses and cannot omit empty
    /// objects. A part an operation does not use is left empty (empty list, zero counts, empty strings).
    /// </summary>
    [Serializable]
    public sealed class AddressTellerOperationResult
    {
        /// <summary>Currently supported schema version of this result. See <see cref="SchemaVersion"/>.</summary>
        public const int CurrentSchemaVersion = 1;

        /// <summary>Default limit on the number of elements of each detail array (<see cref="Truncated"/>).</summary>
        public static readonly int DefaultDetailLimit = 200;

        /// <summary>Schema version of this result. Increases when a JSON key is removed or renamed.</summary>
        public int SchemaVersion = CurrentSchemaVersion;

        /// <summary>AddressTeller package version that produced the result. Empty if it could not be determined.</summary>
        public string PackageVersion = "";

        /// <summary>Name of the operation (for example "ApplyAll").</summary>
        public string Operation = "";

        /// <summary>One of the <see cref="AddressTellerOutcomes"/> values.</summary>
        public string Outcome = "";

        /// <summary>One of the <see cref="AddressTellerRefusalReasons"/> values when <see cref="Outcome"/> is "Refused". Empty otherwise.</summary>
        public string RefusalReason = "";

        /// <summary>Human-readable explanation of a "Refused" or "Failed" outcome. Empty otherwise.</summary>
        public string Message = "";

        /// <summary>Unique identifier of this call, for matching it with log lines.</summary>
        public string OperationId = "";

        /// <summary>
        /// Identifier of the plan the result is about. A preview returns it; passing it back executes exactly that plan.
        /// Empty when there is no plan to confirm (<c>NoChanges</c>, most refusals). The format is not part of the contract.
        /// A <c>PlanId</c> only proves that the state is unchanged; it is not a human approval.
        /// </summary>
        public string PlanId = "";

        /// <summary>
        /// The <c>planId</c> the caller passed to an executing call, returned unchanged so the result can be matched with the
        /// request (together with <see cref="Operation"/>). Empty for previews and read-only operations. It can differ from
        /// <see cref="PlanId"/>: a refusal because the state changed carries the new plan's id there.
        /// </summary>
        public string RequestedPlanId = "";

        /// <summary>When the call started (UTC, ISO 8601).</summary>
        public string StartedAtUtc = "";

        /// <summary>When the call finished (UTC, ISO 8601). Empty while it is still running.</summary>
        public string FinishedAtUtc = "";

        /// <summary>Process id of the Editor that produced the result.</summary>
        public int EditorPid;

        /// <summary>
        /// True when the operation started writing to Addressables. Operations that write somewhere else (for example the
        /// snapshot file of SaveSnapshot) leave it false.
        /// </summary>
        public bool WriteStarted;

        /// <summary>
        /// True when the operation was cancelled or threw after <see cref="WriteStarted"/>, so only part of its
        /// changes were applied (<see cref="AppliedChanges"/> lists what was). The outcome is then "Failed".
        /// </summary>
        public bool PartiallyApplied;

        /// <summary>Absolute path of the snapshot taken before the writes, to restore from. Empty when none was taken.</summary>
        public string PreExecutionSnapshotPath = "";

        /// <summary>
        /// After an execution: true when <see cref="AppliedChanges"/> equals <see cref="PlannedChanges"/> (and the
        /// planned items equal the applied ones). Meaningless for results that executed nothing.
        /// </summary>
        public bool PlannedMatchesActual;

        /// <summary>True when any detail array was cut at the detail limit. Counts in <see cref="Summary"/> and the change sets are still totals.</summary>
        public bool Truncated;

        /// <summary>Counts and a one-line description. Show <see cref="AddressTellerResultSummary.Text"/> together with <see cref="Cautions"/> to a human.</summary>
        public AddressTellerResultSummary Summary = new();

        /// <summary>
        /// Things a human should know before confirming a plan (for example that an operation cannot be undone, or that
        /// some entries will be skipped until <c>RefreshAssetDatabase</c> is called).
        /// </summary>
        public List<string> Cautions = new();

        /// <summary>Validation problems and notices found while computing the result, problems first.</summary>
        public List<AddressTellerResultIssue> Issues = new();

        /// <summary>Entry changes the operation plans to make.</summary>
        public AddressTellerChangeSet PlannedChanges = new();

        /// <summary>Entry changes the operation actually made, measured after the execution.</summary>
        public AddressTellerChangeSet AppliedChanges = new();

        /// <summary>Affected things that are not entry changes (skipped entries, labels, groups to create, ...).</summary>
        public List<AddressTellerResultItem> Items = new();

        /// <summary>Snapshot files involved (a listing, the snapshot an undo returns to, or the snapshot just saved).</summary>
        public List<AddressTellerSnapshotInfo> Snapshots = new();

        /// <summary>Explain output for the requested assets (the <c>Explain</c> operation only).</summary>
        public List<AddressTellerExplainAsset> ExplainAssets = new();

        /// <summary>How the new plan differs from the previous one. Set only when <see cref="RefusalReason"/> is "PlanMismatch".</summary>
        public AddressTellerPlanMismatch PlanMismatch = new();

        /// <summary>Operation-specific scalar facts.</summary>
        public AddressTellerOperationDetails Details = new();

        /// <summary>Serializes this result to pretty-printed JSON via <see cref="JsonUtility"/>.</summary>
        public string ToJson() => JsonUtility.ToJson(this, true);

        /// <summary>
        /// Deserializes a result previously produced by <see cref="ToJson"/>. Returns <c>null</c> (and logs a warning
        /// naming only the version numbers) when the <see cref="SchemaVersion"/> is greater than
        /// <see cref="CurrentSchemaVersion"/>. Malformed JSON propagates whatever exception <see cref="JsonUtility"/> throws.
        /// </summary>
        public static AddressTellerOperationResult FromJson(string json)
        {
            var result = JsonUtility.FromJson<AddressTellerOperationResult>(json);
            if (result == null) return null;

            if (result.SchemaVersion > CurrentSchemaVersion)
            {
                Debug.LogWarning($"[AddressTeller] Operation result schema version ({result.SchemaVersion}) is not supported (current: {CurrentSchemaVersion}).");
                return null;
            }

            return result;
        }
    }

    /// <summary>
    /// How a freshly computed plan differs from the plan a caller previewed earlier, returned with a
    /// "PlanMismatch" refusal. It is a signal that the state changed: present it to a human, and do not
    /// retry automatically with the new <c>PlanId</c>.
    /// </summary>
    [Serializable]
    public sealed class AddressTellerPlanMismatch
    {
        /// <summary>The <c>PlanId</c> the caller passed. Empty when the result is not a plan mismatch.</summary>
        public string PreviousPlanId = "";

        /// <summary>The <c>PlanId</c> of the newly computed plan (also the result's own <c>PlanId</c>).</summary>
        public string CurrentPlanId = "";

        /// <summary>
        /// True when the previous plan's content was still known, so the counts below are meaningful.
        /// False when it was not (for example after a domain reload); the counts are then 0.
        /// </summary>
        public bool PreviousPlanAvailable;

        /// <summary>
        /// False when either plan was truncated at the detail limit, so the counts below only cover the elements
        /// that were included and are lower bounds.
        /// </summary>
        public bool Complete = true;

        /// <summary>Number of elements (entry changes and items) present in the new plan but not in the previous one.</summary>
        public int AppearedCount;

        /// <summary>Number of elements present in the previous plan but no longer in the new one.</summary>
        public int DisappearedCount;

        /// <summary>Number of elements present in both plans whose content differs.</summary>
        public int ModifiedCount;

        /// <summary>A few representative differences: up to <see cref="AddressTellerPlanMismatchExample.MaxPerChange"/> of each change kind, fewer when the detail limit is smaller.</summary>
        public List<AddressTellerPlanMismatchExample> Examples = new();
    }

    /// <summary>One representative difference between two plans.</summary>
    [Serializable]
    public sealed class AddressTellerPlanMismatchExample
    {
        /// <summary>Maximum number of examples listed per <see cref="Change"/> kind.</summary>
        public static readonly int MaxPerChange = 3;

        /// <summary>"Appeared", "Disappeared" or "Modified".</summary>
        public string Change = "";

        /// <summary>"Entry" for an entry change, otherwise the <see cref="AddressTellerResultItem.Kind"/> of the item.</summary>
        public string Kind = "";

        /// <summary>GUID of the entry, or <see cref="AddressTellerResultItem.Id"/> of the item.</summary>
        public string Id = "";

        /// <summary>Asset path when known. Empty otherwise.</summary>
        public string Path = "";

        /// <summary>Short English description of the difference.</summary>
        public string Description = "";
    }
}

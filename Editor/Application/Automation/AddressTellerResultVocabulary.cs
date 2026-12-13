namespace AddressTeller.Editor
{
    /// <summary>
    /// Values of <see cref="AddressTellerOperationResult.Outcome"/>. The field is a string (not an enum) because
    /// <see cref="UnityEngine.JsonUtility"/> writes enums as numbers. This is an open vocabulary: new values may be
    /// added in a minor release, so a consumer must treat an unrecognized value as a problem rather than as success
    /// (see the Compatibility Policy).
    /// </summary>
    public static class AddressTellerOutcomes
    {
        /// <summary>Nothing was written. The result describes what would happen and carries a <c>PlanId</c> to confirm it with.</summary>
        public const string Previewed = "Previewed";

        /// <summary>There was nothing to do. No <c>PlanId</c> is returned.</summary>
        public const string NoChanges = "NoChanges";

        /// <summary>The operation ran to completion.</summary>
        public const string Executed = "Executed";

        /// <summary>A precondition was not met and nothing was written. <see cref="AddressTellerOperationResult.RefusalReason"/> says why.</summary>
        public const string Refused = "Refused";

        /// <summary>The operation threw or was cancelled. If <see cref="AddressTellerOperationResult.WriteStarted"/> is true it may have been applied partially.</summary>
        public const string Failed = "Failed";

        internal static readonly string[] All = { Previewed, NoChanges, Executed, Refused, Failed };
    }

    /// <summary>
    /// Values of <see cref="AddressTellerOperationResult.RefusalReason"/>. The field is a string (not an enum) because
    /// <see cref="UnityEngine.JsonUtility"/> writes enums as numbers. This is an open vocabulary: new values may be
    /// added in a minor release, so a consumer must treat an unrecognized value as a problem rather than as success
    /// (see the Compatibility Policy).
    /// </summary>
    public static class AddressTellerRefusalReasons
    {
        /// <summary>The Editor is in Play Mode. Ask a human to stop it.</summary>
        public const string PlayMode = "PlayMode";

        /// <summary>The Editor is compiling. Wait and retry.</summary>
        public const string Compiling = "Compiling";

        /// <summary>The Editor is importing assets (<c>EditorApplication.isUpdating</c>). Wait and retry.</summary>
        public const string Updating = "Updating";

        /// <summary>
        /// No Addressables settings exist in the project, or, for an operation that evaluates rules (preview or execution),
        /// the settings have no writable group. Ask a human to set Addressables up or to create a writable group.
        /// </summary>
        public const string AddressablesNotConfigured = "AddressablesNotConfigured";

        /// <summary>The AddressTeller settings file could not be loaded. Needs a human to repair it.</summary>
        public const string SettingsLoadFailed = "SettingsLoadFailed";

        /// <summary>The label ledger file could not be loaded. Needs a human to repair it.</summary>
        public const string LedgerLoadFailed = "LedgerLoadFailed";

        /// <summary>A rule's <c>Configure()</c> threw (an exception in the rule's code, or inconsistent settings). Needs a human.</summary>
        public const string RuleConfigureFailed = "RuleConfigureFailed";

        /// <summary><c>validateFirst</c> found a blocking problem. Show the <c>Validate</c> result to a human.</summary>
        public const string ValidationFailed = "ValidationFailed";

        /// <summary>The same asset has an entry in two or more groups. Needs a human (Missing repair or manual cleanup).</summary>
        public const string DuplicateAssetEntry = "DuplicateAssetEntry";

        /// <summary>A snapshot could not be saved. Ask a human to check the snapshot folder.</summary>
        public const string SnapshotSaveFailed = "SnapshotSaveFailed";

        /// <summary>A snapshot file could not be read. Ask a human to check the file.</summary>
        public const string SnapshotLoadFailed = "SnapshotLoadFailed";

        /// <summary>There is no automatic snapshot to undo to. Do nothing and tell a human.</summary>
        public const string NoUndoTarget = "NoUndoTarget";

        /// <summary>A path argument is outside the allowed folder, does not exist, or does not match the snapshot naming rule. Fix the argument.</summary>
        public const string PathOutOfScope = "PathOutOfScope";

        /// <summary>An argument names something that does not exist (a group, a rule class, or an enum value). Fix the argument.</summary>
        public const string InvalidArgument = "InvalidArgument";

        /// <summary>Group ownership could not be determined for a managed clear. Ask a human to confirm.</summary>
        public const string OwnershipUnknown = "OwnershipUnknown";

        /// <summary>
        /// The state changed after the preview. Present the new preview to a human again;
        /// do not loop on the new <c>PlanId</c> automatically.
        /// </summary>
        public const string PlanMismatch = "PlanMismatch";

        /// <summary>An AddressTeller operation is already running (re-entrant call). Wait and retry.</summary>
        public const string Reentrant = "Reentrant";

        /// <summary>
        /// Packages listed in the manifest are not resolved, so missing assets may only look missing.
        /// Ask a human to install or repair the packages, then start again from <c>RefreshAssetDatabase</c>.
        /// </summary>
        public const string UnresolvedPackages = "UnresolvedPackages";

        /// <summary>Automatic snapshots are rotated by AddressTeller and cannot be deleted through the API. Do nothing.</summary>
        public const string AutoSnapshotProtected = "AutoSnapshotProtected";

        internal static readonly string[] All =
        {
            PlayMode, Compiling, Updating, AddressablesNotConfigured, SettingsLoadFailed, LedgerLoadFailed,
            RuleConfigureFailed, ValidationFailed, DuplicateAssetEntry, SnapshotSaveFailed, SnapshotLoadFailed,
            NoUndoTarget, PathOutOfScope, InvalidArgument, OwnershipUnknown, PlanMismatch, Reentrant, UnresolvedPackages,
            AutoSnapshotProtected,
        };
    }
}

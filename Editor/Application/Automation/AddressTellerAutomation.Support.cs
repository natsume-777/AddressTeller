namespace AddressTeller.Editor
{
    // 自己記述・結果の回収・AssetDatabase の同期。
    public static partial class AddressTellerAutomation
    {
        /// <summary>
        /// Returns a JSON description of this API for the caller to read first: the operations with their parameters,
        /// defaults and categories (Read, AppendOnly, TwoStep, Sync), the vocabulary of Outcome and RefusalReason with the
        /// recommended action for each, the recommended workflow, how to read and receive results (including the path of the
        /// last-result file), safety notes, and the settings that affect decisions (for example MaxStaleRemovalsPerRun,
        /// AutoSnapshotBeforeApplyAll and Auto-apply on import). The text is English only.
        /// </summary>
        /// <remarks>
        /// This never refuses and never throws: it works in Play Mode, while compiling, and when the settings are broken.
        /// A setting that cannot be read has an empty value, and <c>Settings.Error</c> says why. The JSON is meant to be read
        /// by a person or an agent; keys may be added in later versions.
        /// </remarks>
        public static string Describe() => AutomationDescriptionBuilder.BuildJson();

        /// <summary>
        /// Returns the contents of the last-result file (<c>Library/AddressTeller/LastOperationResult.json</c>) as is, for recovering
        /// a result whose return value was lost, for example after the caller's execution mechanism timed out. The text is the JSON of an
        /// <see cref="AddressTellerOperationResult"/>; check that its Operation and RequestedPlanId match your request.
        /// A result whose Outcome and FinishedAtUtc are empty is a run that has not finished.
        /// </summary>
        /// <returns>
        /// The JSON text; an empty string when no result has been recorded; or, when the file cannot be read or is not a result,
        /// the JSON of a "Failed" result saying why. It never throws and is never refused: it works in Play Mode and while compiling.
        /// </returns>
        public static string GetLastResultJson() => LastOperationResultFile.ReadJson();

        /// <summary>
        /// Refreshes the AssetDatabase so that files added or changed outside the Editor (a Git checkout, a file written by a tool)
        /// are imported. It is a single-step operation: it cannot be planned beforehand, because the import itself may
        /// trigger Auto-apply on import. Call it first, and again before executing a plan if you touched files after previewing.
        /// <see cref="AddressTellerOperationResult.Details"/>.CompilationStarted is true when the refresh started a script
        /// compilation; operations are then refused with <c>Compiling</c> until it finishes and the domain reloads.
        /// <see cref="AddressTellerOperationResult.Details"/>.AutoApplyOnImport is true when Auto-apply on import is on, in which
        /// case the refresh itself may have written Addressables entries.
        /// </summary>
        /// <remarks>
        /// Refused while the Editor is in Play Mode, compiling or already importing, or while another operation is running.
        /// It does not write the last-result file.
        /// </remarks>
        public static AddressTellerOperationResult RefreshAssetDatabase()
            => AutomationGuard.Run(nameof(RefreshAssetDatabase), AutomationRequirements.None, ctx =>
            {
                AutomationGuard.s_refresh();

                var result = AutomationResultConverter.Begin(nameof(RefreshAssetDatabase));
                result.Details.CompilationStarted = AutomationGuard.s_isCompiling();
                result.Details.AutoApplyOnImport = ReadAutoApplyOnImport(result);

                if (result.Details.CompilationStarted)
                    result.Cautions.Add("Scripts are compiling. Operations are refused with Compiling until compilation finishes and the domain reloads; wait, then continue.");
                if (result.Details.AutoApplyOnImport)
                    result.Cautions.Add("Auto-apply on import is on, so the refresh may have applied rules and written Addressables entries. Check the state before continuing.");

                result.Outcome = AddressTellerOutcomes.Executed;
                result.Summary.Text = result.Details.CompilationStarted
                    ? "RefreshAssetDatabase: refreshed; script compilation started."
                    : "RefreshAssetDatabase: refreshed.";
                return AutomationResultConverter.Finish(result);
            });

        /// <summary>
        /// Auto-apply on import が ON か。設定が読めないときは Postprocessor も何もしないので false として、理由を Cautions に残す。
        /// </summary>
        private static bool ReadAutoApplyOnImport(AddressTellerOperationResult result)
        {
            var gate = AddressTellerSettingsAsset.EnsureLoaded();
            if (!gate.Success)
            {
                result.Cautions.Add($"The AddressTeller settings could not be loaded, so Auto-apply on import does not run until they are repaired: {gate.Error}");
                return false;
            }

            return AddressTellerSettings.PostprocessEnabled;
        }
    }
}

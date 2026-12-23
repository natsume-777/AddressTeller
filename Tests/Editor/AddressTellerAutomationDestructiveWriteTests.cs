using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 自動化 API の変更系の後半（ClearAll / RestoreSnapshot / RemoveUnusedManagedLabels / RemoveEntriesForMissingAssets）。
    /// 変更系に共通の契約（プレビューは何も書かない、planId の照合、再実行の安全、結果ファイルの Running と最終結果、保存の範囲、
    /// ログ、UI を開かない、Refused の条件）を 4 操作すべてに同じ検査でかけ、そのあとに操作ごとの振る舞いを確かめる。
    /// Editor の状態・Addressables 設定・ルール・パッケージの照合・結果ファイルの場所は、書き込み系の既存テストと同じシームで差し替える。
    /// </summary>
    public class AddressTellerAutomationDestructiveWriteTests : AddressTellerOperationDialogFixture
    {
        private const string ClearAllOp = nameof(AddressTellerAutomation.ClearAll);
        private const string RestoreOp = nameof(AddressTellerAutomation.RestoreSnapshot);
        private const string LabelsOp = nameof(AddressTellerAutomation.RemoveUnusedManagedLabels);
        private const string MissingOp = nameof(AddressTellerAutomation.RemoveEntriesForMissingAssets);

        // 引数で挙動が変わる操作は、引数ごとに別のケースとして共通の検査にかける。
        private const string ClearAllScopeAllCase = "ClearAll(All)";
        private const string RestoreAdditiveCase = "RestoreSnapshot(Additive)";

        public static readonly string[] AllOperations = { ClearAllOp, RestoreOp, LabelsOp, MissingOp };

        /// <summary>共通の契約をかけるケース（4 操作と、引数で挙動が変わる 2 つ）。</summary>
        public static readonly string[] ContractCases = { ClearAllOp, ClearAllScopeAllCase, RestoreOp, RestoreAdditiveCase, LabelsOp, MissingOp };

        /// <summary>1 つの操作を、共通の検査にかけるための足場。操作ごとの準備（<see cref="Build"/>）が作る。</summary>
        private sealed class OpCase
        {
            public string Name;

            /// <summary>結果の <c>Operation</c> に入る、ファサードのメソッド名。</summary>
            public string OperationName;

            /// <summary>(planId, detailLimit) で操作を呼ぶ。</summary>
            public Func<string, int?, AddressTellerOperationResult> Call;

            /// <summary>操作が適用された状態か（適用前は false）。</summary>
            public Func<bool> IsApplied;

            /// <summary>プレビューの後に状態を変えて、Plan が変わるようにする。</summary>
            public Action Disturb;

            /// <summary>実行前に Clear フォルダへスナップショットを取る操作か。</summary>
            public bool TakesPreSnapshot;

            /// <summary>実行中に既存の層が出す Warning の目印と、期待する件数（出さない操作は null）。</summary>
            public string WarningFragment;
            public int WarningCount;
        }

        private bool _playing;
        private bool _updating;
        private IReadOnlyList<AddressRuleBase> _allRules = Array.Empty<AddressRuleBase>();
        private UnresolvedPackageCheck _packageCheck;
        private string _resultFilePath;

        private Func<bool> _originalIsPlaying;
        private Func<bool> _originalIsUpdating;
        private Func<AddressableAssetSettings> _originalGetSettings;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectEnabled;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectAll;
        private Func<UnresolvedPackageCheck> _originalFindPackages;
        private string _originalResultFileOverride;
        private Action<UnityEngine.Object> _originalSaveAssetIfDirty;

        [SetUp]
        public void SetUpAutomation()
        {
            _originalIsPlaying = AutomationGuard.s_isPlaying;
            _originalIsUpdating = AutomationGuard.s_isUpdating;
            _originalGetSettings = AutomationGuard.s_getAddressableSettings;
            _originalCollectEnabled = AutomationGuard.s_collectEnabledRules;
            _originalCollectAll = AutomationGuard.s_collectAllRules;
            _originalFindPackages = AutomationGuard.s_findUnresolvedPackages;
            _originalResultFileOverride = LastOperationResultFile.s_pathOverride;
            _originalSaveAssetIfDirty = AutomationAssetSaver.s_saveAssetIfDirty;

            _playing = false;
            _updating = false;
            _allRules = Array.Empty<AddressRuleBase>();
            _packageCheck = UnresolvedPackageCheck.Succeeded(Array.Empty<string>());
            AutomationPlanMemory.Clear();

            _resultFilePath = Path.Combine(Path.GetTempPath(), $"AddressTellerAutomationDestructiveTests_{Guid.NewGuid():N}.json");

            AutomationGuard.s_isPlaying = () => _playing;
            AutomationGuard.s_isUpdating = () => _updating;
            AutomationGuard.s_getAddressableSettings = () => Settings;
            AutomationGuard.s_collectEnabledRules = () => _allRules;
            AutomationGuard.s_collectAllRules = () => _allRules;
            AutomationGuard.s_findUnresolvedPackages = () => _packageCheck;
            LastOperationResultFile.s_pathOverride = _resultFilePath;
        }

        [TearDown]
        public void TearDownAutomation()
        {
            AutomationGuard.s_isPlaying = _originalIsPlaying;
            AutomationGuard.s_isUpdating = _originalIsUpdating;
            AutomationGuard.s_getAddressableSettings = _originalGetSettings;
            AutomationGuard.s_collectEnabledRules = _originalCollectEnabled;
            AutomationGuard.s_collectAllRules = _originalCollectAll;
            AutomationGuard.s_findUnresolvedPackages = _originalFindPackages;
            AutomationGuard.s_afterWriteStarted = null;
            LastOperationResultFile.s_pathOverride = _originalResultFileOverride;
            AutomationAssetSaver.s_saveAssetIfDirty = _originalSaveAssetIfDirty;
            AutomationPlanMemory.Clear();
            LogAssert.ignoreFailingMessages = false;

            if (_resultFilePath != null && File.Exists(_resultFilePath)) File.Delete(_resultFilePath);
        }

        // ---------------------------------------------------------------------------------
        // 準備
        // ---------------------------------------------------------------------------------

        private string Prefab(string name) => CreatePrefab(name);

        private bool EntryExists(string assetPath) => Settings.FindAssetEntry(GuidOf(assetPath)) != null;

        private static AddressTellerOperationResult ReadResultFile(string path)
            => AddressTellerOperationResult.FromJson(File.ReadAllText(path));

        private OpCase Build(string operation)
        {
            switch (operation)
            {
                case ClearAllOp: return BuildClearAll(ClearScope.Managed);
                case ClearAllScopeAllCase: return BuildClearAll(ClearScope.All);
                case RestoreOp: return BuildRestore(SnapshotRestoreMode.Exact);
                case RestoreAdditiveCase: return BuildRestore(SnapshotRestoreMode.Additive);
                case LabelsOp: return BuildLabels();
                case MissingOp: return BuildMissing();
                default: throw new ArgumentException(operation);
            }
        }

        /// <summary>StubGroup（所有）に Owned、OtherGroup（所有外）に Unowned がある。All は所有外も消える。</summary>
        private OpCase BuildClearAll(ClearScope scope)
        {
            _allRules = new AddressRuleBase[] { new OwnStubGroupRule() };
            var ownedPath = Prefab("Owned.prefab");
            AddEntry(GuidOf(ownedPath), StubGroup, "Owned", "tag");
            var unownedPath = Prefab("Unowned.prefab");
            AddEntry(GuidOf(unownedPath), OtherGroup, "Unowned");
            var all = scope == ClearScope.All;
            return new OpCase
            {
                Name = all ? ClearAllScopeAllCase : ClearAllOp,
                OperationName = ClearAllOp,
                Call = (planId, limit) => AddressTellerAutomation.ClearAll(planId, scope, limit),
                IsApplied = () => !EntryExists(ownedPath) && (!all || !EntryExists(unownedPath)),
                Disturb = () => AddEntry(GuidOf(Prefab("Extra.prefab")), StubGroup, "Extra"),
                TakesPreSnapshot = true,
                WarningFragment = "Cleared entry:",
                WarningCount = all ? 2 : 1,
            };
        }

        private string _restoreSnapshotPath;
        private string _restoreGuid;

        /// <summary>スナップショットでは Foo が address=Foo・label=keep。現在は address=Changed・label=keep,extra。</summary>
        private OpCase BuildRestore(SnapshotRestoreMode mode = SnapshotRestoreMode.Exact)
        {
            var path = Prefab("Foo.prefab");
            _restoreGuid = GuidOf(path);
            var entry = AddEntry(_restoreGuid, StubGroup, "Foo", "keep");
            _restoreSnapshotPath = WriteSnapshotFile(Capture(), "AddressTellerSnapshot_Destructive.json").Path;
            entry.SetAddress("Changed");
            entry.SetLabel("extra", true);

            var guid = _restoreGuid;
            return new OpCase
            {
                Name = mode == SnapshotRestoreMode.Exact ? RestoreOp : RestoreAdditiveCase,
                OperationName = RestoreOp,
                Call = (planId, limit) => AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, mode, planId, limit),
                IsApplied = () =>
                {
                    var current = Settings.FindAssetEntry(guid);
                    // 方式の違いは、スナップショットに無いラベル（extra）の扱い。Additive は残し、Exact は外す。
                    return current != null && current.address == "Foo" && current.labels.Contains("extra") == (mode == SnapshotRestoreMode.Additive);
                },
                Disturb = () => Settings.FindAssetEntry(guid).SetAddress("Changed2"),
                TakesPreSnapshot = false,
                // 外したラベルは 1 件ずつ Warning（Exact だけ。Additive は外さないので 0 件）。
                WarningFragment = "Removed label from entry",
                WarningCount = mode == SnapshotRestoreMode.Exact ? 1 : 0,
            };
        }

        /// <summary>AddressTeller が書いた未使用のラベル定義 unusedA / unusedB がある。</summary>
        private OpCase BuildLabels()
        {
            AddressTellerLabelLedger.Record(new[] { "unusedA", "unusedB" });
            Settings.AddLabel("unusedA", false);
            Settings.AddLabel("unusedB", false);
            return new OpCase
            {
                Name = LabelsOp,
                OperationName = LabelsOp,
                Call = (planId, limit) => AddressTellerAutomation.RemoveUnusedManagedLabels(planId, limit),
                IsApplied = () => !Settings.GetLabels().Contains("unusedA") && !AddressTellerLabelLedger.IsManaged("unusedA"),
                Disturb = () =>
                {
                    AddressTellerLabelLedger.Record(new[] { "unusedC" });
                    Settings.AddLabel("unusedC", false);
                },
                TakesPreSnapshot = false,
                WarningFragment = "Removing unused label definition",
                WarningCount = 2,
            };
        }

        /// <summary>StubGroup と OtherGroup に、アセットが存在しないエントリが 1 件ずつある。</summary>
        private OpCase BuildMissing()
        {
            AddEntry(FakeGuid(1), StubGroup, "Gone1");
            AddEntry(FakeGuid(2), OtherGroup, "Gone2");
            return new OpCase
            {
                Name = MissingOp,
                OperationName = MissingOp,
                Call = (planId, limit) => AddressTellerAutomation.RemoveEntriesForMissingAssets(planId, limit),
                IsApplied = () => Settings.FindAssetEntry(FakeGuid(1)) == null && Settings.FindAssetEntry(FakeGuid(2)) == null,
                Disturb = () => AddEntry(FakeGuid(3), StubGroup, "Gone3"),
                TakesPreSnapshot = true,
                WarningFragment = "Removed entry for missing asset",
                WarningCount = 2,
            };
        }

        private static AddressTellerOperationResult Preview(OpCase c)
        {
            var preview = c.Call(null, null);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, $"{c.Name}: {preview.Message}");
            Assert.IsNotEmpty(preview.PlanId, c.Name);
            return preview;
        }

        private static AddressTellerOperationResult Execute(OpCase c)
            => c.Call(Preview(c).PlanId, null);

        private static void CaptureLogs(Action action, out List<string> logs, out List<string> warnings)
        {
            var capturedLogs = new List<string>();
            var capturedWarnings = new List<string>();
            Application.LogCallback capture = (message, _, type) =>
            {
                if (type == LogType.Log) capturedLogs.Add(message);
                else if (type == LogType.Warning) capturedWarnings.Add(message);
            };
            Application.logMessageReceived += capture;
            try
            {
                action();
            }
            finally
            {
                Application.logMessageReceived -= capture;
            }

            logs = capturedLogs;
            warnings = capturedWarnings;
        }

        // ---------------------------------------------------------------------------------
        // 共通の契約（4 操作すべて）
        // ---------------------------------------------------------------------------------

        [TestCaseSource(nameof(ContractCases))]
        public void Preview_WritesNothing_LeavesNoResultFile_AndOpensNoDialog(string operation)
        {
            var c = Build(operation);

            var preview = Preview(c);

            Assert.AreEqual(c.OperationName, preview.Operation);
            Assert.IsFalse(preview.WriteStarted, operation);
            Assert.IsFalse(c.IsApplied(), $"{operation}: プレビューは Addressables へ書かない。");
            Assert.IsEmpty(FilesIn("Clear"), $"{operation}: プレビューは Clear スナップショットを作らない。");
            Assert.IsEmpty(FilesIn("Auto"), operation);
            Assert.IsFalse(File.Exists(_resultFilePath), $"{operation}: プレビュー（planId なし）は結果ファイルを書かない。");
            Assert.AreEqual(0, preview.AppliedChanges.AddedCount + preview.AppliedChanges.RemovedCount + preview.AppliedChanges.ChangedCount, operation);
            AssertNoDialogs();
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_WithThePreviewedPlanId_Applies_AndRecordsTheFinalResult(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);

            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{operation}: {result.Message}");
            Assert.AreEqual(c.OperationName, result.Operation);
            Assert.AreEqual(preview.PlanId, result.RequestedPlanId);
            Assert.IsTrue(result.WriteStarted, operation);
            Assert.IsTrue(c.IsApplied(), operation);
            Assert.IsNotEmpty(result.OperationId, operation);

            var onDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Executed, onDisk.Outcome, $"{operation}: Running ではなく最終結果で上書きされている。");
            Assert.AreEqual(result.OperationId, onDisk.OperationId, operation);
            Assert.IsNotEmpty(onDisk.FinishedAtUtc, operation);
            StringAssert.Contains(result.OperationId, AddressTellerAutomation.GetLastResultJson());
            AssertNoDialogs();
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_TakesTheClearSnapshotOnlyWhereItHasOne(string operation)
        {
            var c = Build(operation);

            var result = Execute(c);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{operation}: {result.Message}");
            Assert.IsEmpty(FilesIn("Auto"), operation);
            if (c.TakesPreSnapshot)
            {
                Assert.IsNotEmpty(result.PreExecutionSnapshotPath, operation);
                Assert.IsTrue(File.Exists(result.PreExecutionSnapshotPath), operation);
                CollectionAssert.Contains(FilesIn("Clear").Select(Path.GetFullPath).ToList(), Path.GetFullPath(result.PreExecutionSnapshotPath), operation);
                Assert.AreEqual(1, FilesIn("Clear").Length, operation);
                Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(result.PreExecutionSnapshotPath, out var snapshot, out var error), error);
                Assert.IsNotEmpty(snapshot.Entries, $"{operation}: 削除前の状態が入っている。");
            }
            else
            {
                Assert.IsEmpty(result.PreExecutionSnapshotPath, $"{operation}: 戻す先を持たない（現行仕様）。");
                Assert.IsEmpty(FilesIn("Clear"), operation);
            }
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_WhenTheStateChangedSincePreview_IsPlanMismatch_AndWritesNothing(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            c.Disturb();
            var hookCalled = false;
            AutomationGuard.s_afterWriteStarted = () => hookCalled = true;

            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, operation);
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason, operation);
            Assert.AreEqual(preview.PlanId, result.PlanMismatch.PreviousPlanId, operation);
            Assert.AreNotEqual(preview.PlanId, result.PlanMismatch.CurrentPlanId, operation);
            Assert.IsFalse(result.WriteStarted, operation);
            Assert.IsFalse(c.IsApplied(), operation);
            Assert.IsEmpty(FilesIn("Clear"), $"{operation}: 照合で止まったら実行前スナップショットを取らない。");
            Assert.IsFalse(hookCalled, $"{operation}: 照合で止まった呼び出しは Running を書かない。");

            var onDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Refused, onDisk.Outcome, $"{operation}: 最終結果だけを書く（Running ではない）。");
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, onDisk.RefusalReason, operation);
            Assert.IsFalse(onDisk.WriteStarted, operation);
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_TheSamePlanIdTwice_NeverAppliesTwice(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            Assert.AreEqual(AddressTellerOutcomes.Executed, c.Call(preview.PlanId, null).Outcome, operation);
            var clearFiles = FilesIn("Clear").Length;

            var second = c.Call(preview.PlanId, null);

            Assert.That(second.Outcome, Is.EqualTo(AddressTellerOutcomes.NoChanges).Or.EqualTo(AddressTellerOutcomes.Refused), $"{operation}: 2 回目は変更なしか PlanMismatch。");
            if (second.Outcome == AddressTellerOutcomes.Refused)
                Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, second.RefusalReason, operation);
            Assert.IsFalse(second.WriteStarted, operation);
            Assert.AreEqual(clearFiles, FilesIn("Clear").Length, $"{operation}: 2 回目は実行前スナップショットを取らない。");
            Assert.IsTrue(c.IsApplied(), operation);
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_RunningResultIsWrittenAfterTheSnapshot_AndBeforeTheFirstWrite(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);

            string runningJson = null;
            var clearFilesAtRunning = -1;
            var appliedAtRunning = true;
            AutomationGuard.s_afterWriteStarted = () =>
            {
                runningJson = File.Exists(_resultFilePath) ? File.ReadAllText(_resultFilePath) : null;
                clearFilesAtRunning = FilesIn("Clear").Length;
                appliedAtRunning = c.IsApplied();
            };

            var result = c.Call(preview.PlanId, null);

            Assert.IsNotNull(runningJson, $"{operation}: 書き込みの直前に結果ファイルがある。");
            var running = AddressTellerOperationResult.FromJson(runningJson);
            Assert.IsEmpty(running.Outcome, $"{operation}: Running は Outcome が空");
            Assert.IsEmpty(running.FinishedAtUtc, operation);
            Assert.IsTrue(running.WriteStarted, operation);
            Assert.AreEqual(preview.PlanId, running.PlanId, operation);
            Assert.AreEqual(preview.PlanId, running.RequestedPlanId, operation);
            Assert.AreEqual(result.OperationId, running.OperationId, operation);
            Assert.AreEqual(AutomationResultConverter.EditorPid, running.EditorPid, operation);
            Assert.IsFalse(appliedAtRunning, $"{operation}: Running を書いた時点では、まだ何も書いていない。");
            if (c.TakesPreSnapshot)
            {
                Assert.AreEqual(1, clearFilesAtRunning, $"{operation}: Running の時点で実行前スナップショットは保存済み。");
                Assert.IsNotEmpty(running.PreExecutionSnapshotPath, operation);
                Assert.AreEqual(result.PreExecutionSnapshotPath, running.PreExecutionSnapshotPath, operation);
            }
            else
            {
                Assert.AreEqual(0, clearFilesAtRunning, operation);
                Assert.IsEmpty(running.PreExecutionSnapshotPath, operation);
            }
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_WhenAnExceptionOccursAfterWritingStarted_ReplacesTheRunningFileWithAFailedResult(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            AutomationGuard.s_afterWriteStarted = () => throw new InvalidOperationException("failed before the first write");
            LogAssert.ignoreFailingMessages = true;

            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome, operation);
            StringAssert.Contains("failed before the first write", result.Message);
            Assert.IsTrue(result.WriteStarted, operation);
            Assert.IsFalse(result.PartiallyApplied, $"{operation}: 実測の差分が空なら部分適用ではない。");
            Assert.IsFalse(c.IsApplied(), operation);
            if (c.TakesPreSnapshot)
                Assert.IsNotEmpty(result.PreExecutionSnapshotPath, $"{operation}: 戻す先を結果に残す。");

            var onDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Failed, onDisk.Outcome, $"{operation}: Running が Failed で上書きされている。");
            Assert.IsTrue(onDisk.WriteStarted, operation);
            Assert.IsNotEmpty(onDisk.FinishedAtUtc, operation);
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_InPlayModeOrWhileImporting_IsRefused_WithoutTouchingTheResultFile(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);

            _playing = true;
            var playMode = c.Call(preview.PlanId, null);
            _playing = false;
            _updating = true;
            var updating = c.Call(preview.PlanId, null);
            _updating = false;

            Assert.AreEqual(AddressTellerRefusalReasons.PlayMode, playMode.RefusalReason, operation);
            Assert.AreEqual(AddressTellerRefusalReasons.Updating, updating.RefusalReason, operation);
            Assert.IsFalse(File.Exists(_resultFilePath), $"{operation}: ガードが止めた拒否は結果ファイルを書かない。");
            Assert.IsFalse(c.IsApplied(), operation);
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_WhenTheSettingsFileIsBroken_IsRefused_WithoutTouchingTheResultFile(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            File.WriteAllText(AddressTellerSettingsAsset.AbsoluteFilePath, "not a settings file");
            AddressTellerSettingsAsset.ResetInMemoryState();

            var previewAgain = c.Call(null, null);
            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, previewAgain.RefusalReason, operation);
            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason, operation);
            Assert.IsFalse(File.Exists(_resultFilePath), operation);
            Assert.IsFalse(c.IsApplied(), operation);
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_SavesOnlyTheSettingsAndTheGroups(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            var saved = new List<UnityEngine.Object>();
            AutomationAssetSaver.s_saveAssetIfDirty = saved.Add;

            c.Call(preview.PlanId, null);

            CollectionAssert.Contains(saved, Settings, operation);
            foreach (var asset in saved)
                Assert.IsTrue(asset == Settings || (asset is AddressableAssetGroup group && Settings.groups.Contains(group)),
                    $"{operation}: 保存してよいのは Addressables の設定とグループだけ。{asset}");
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_LogsOneSummaryLine_AndTheRemovalsOneByOne(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            AddressTellerOperationResult result = null;

            CaptureLogs(() => result = c.Call(preview.PlanId, null), out var logs, out var warnings);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{operation}: {result.Message}");
            Assert.AreEqual(1, logs.Count(l => l.Contains($"[AddressTeller] {c.OperationName} Executed (operation ")), $"{operation}: 実行ごとに要約は 1 行。");
            Assert.IsTrue(logs.Any(l => l.Contains($"plan {preview.PlanId}")), operation);
            if (c.WarningFragment != null)
                Assert.AreEqual(c.WarningCount, warnings.Count(w => w.Contains(c.WarningFragment)), $"{operation}: 削除は対象ごとに Warning を 1 件ずつ。");
            // 既存の層とファサードの両方が出すと、同じ Warning が 2 回出る。対象ごとに文面が違うので、重複があれば二重出力。
            Assert.AreEqual(warnings.Count, warnings.Distinct().Count(), $"{operation}: 同じ Warning を二重に出さない。");
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_NotifiesAnOpenSnapshotManagerWindow_OnlyWhenASnapshotWasSaved(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            var raised = 0;
            Action handler = () => raised++;
            SnapshotFilesChanged.Raised += handler;
            try
            {
                c.Call(preview.PlanId, null);
            }
            finally
            {
                SnapshotFilesChanged.Raised -= handler;
            }

            Assert.AreEqual(c.TakesPreSnapshot ? 1 : 0, raised, operation);
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Plan_IsNotMistakenForEmpty_WhenTheDetailLimitIsZero(string operation)
        {
            var c = Build(operation);

            var preview = c.Call(null, 0);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, $"{operation}: {preview.Message}");
            var result = c.Call(preview.PlanId, 0);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{operation}: 配列を切り詰めても、差分が無いとは判定しない。{result.Message}");
            Assert.IsTrue(c.IsApplied(), operation);
        }

        [TestCaseSource(nameof(ContractCases))]
        public void Execute_OpensNoDialogOrWindow(string operation)
        {
            var c = Build(operation);
            var windowsBefore = Resources.FindObjectsOfTypeAll<EditorWindow>().Length;

            Execute(c);

            AssertNoDialogs();
            Assert.AreEqual(windowsBefore, Resources.FindObjectsOfTypeAll<EditorWindow>().Length, operation);
        }

        private string UseSnapshotFolderInsideAssets()
        {
            var folder = Path.Combine(Application.dataPath, "_AddressTellerTestTemp", "DestructiveTestsSnapshots_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            AddressTellerSettings.SnapshotFolder = folder;
            return folder;
        }

        private void CleanUpInsideAssets(string folder)
        {
            AddressTellerSettings.SnapshotFolder = SnapshotRoot;
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            if (File.Exists(folder + ".meta")) File.Delete(folder + ".meta");
        }

        [TestCase(ClearAllOp)]
        [TestCase(MissingOp)]
        public void Execute_InsideAssets_TheClearSnapshotIsNotImported_AndACautionPointsToRefreshAssetDatabase(string operation)
        {
            var c = Build(operation);
            var folder = UseSnapshotFolderInsideAssets();
            try
            {
                var result = Execute(c);

                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{operation}: {result.Message}");
                var assetPath = "Assets" + result.PreExecutionSnapshotPath.Substring(Application.dataPath.Length).Replace('\\', '/');
                Assert.IsEmpty(AssetDatabase.AssetPathToGUID(assetPath), $"{operation}: Refresh を呼ばないので、まだ取り込まれていない。");
                Assert.IsTrue(result.Cautions.Any(x => x.Contains("RefreshAssetDatabase")), operation);
            }
            finally
            {
                CleanUpInsideAssets(folder);
            }
        }

        [TestCase(ClearAllOp)]
        [TestCase(MissingOp)]
        public void Execute_WhenTheClearSnapshotCannotBeSaved_IsRefusedWithSnapshotSaveFailed_AndRemovesNothing(string operation)
        {
            var c = Build(operation);
            var preview = Preview(c);
            // Clear フォルダの場所をファイルで塞ぎ、保存を失敗させる。
            File.WriteAllText(Path.Combine(SnapshotRoot, "Clear"), "blocker");
            LogAssert.ignoreFailingMessages = true;
            var hookCalled = false;
            AutomationGuard.s_afterWriteStarted = () => hookCalled = true;

            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, operation);
            Assert.AreEqual(AddressTellerRefusalReasons.SnapshotSaveFailed, result.RefusalReason, operation);
            Assert.IsFalse(result.WriteStarted, operation);
            Assert.IsFalse(c.IsApplied(), $"{operation}: 戻せない削除はしない。");
            Assert.IsFalse(hookCalled, $"{operation}: スナップショットが取れなければ Running は書かない。");
            Assert.AreEqual(AddressTellerOutcomes.Refused, ReadResultFile(_resultFilePath).Outcome, operation);
        }

        [TestCase(ClearAllOp)]
        [TestCase(RestoreOp)]
        [TestCase(MissingOp)]
        public void Preview_WithAnAssetInTwoGroups_IsRefusedAsDuplicateAssetEntry(string operation)
        {
            var c = Build(operation);
            var guid = operation == RestoreOp ? _restoreGuid : GuidOf(Prefab("Dup.prefab"));
            if (operation != RestoreOp) AddEntry(guid, StubGroup, "Dup");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, guid, "Dup2");

            var result = c.Call(null, null);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, operation);
            Assert.AreEqual(AddressTellerRefusalReasons.DuplicateAssetEntry, result.RefusalReason, operation);
            Assert.IsEmpty(result.PlanId, operation);
        }

        // ---------------------------------------------------------------------------------
        // ClearAll
        // ---------------------------------------------------------------------------------

        [Test]
        public void ClearAll_DefaultScopeIsManaged_AndOnlyOwnedEntriesAreListed()
        {
            Build(ClearAllOp);

            var preview = AddressTellerAutomation.ClearAll();

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.AreEqual(1, preview.PlannedChanges.RemovedCount);
            Assert.IsTrue(preview.Cautions.Any(x => x.Contains("Clear folder")), "戻し先のスナップショットを注意として添える。");
            Assert.IsFalse(preview.Cautions.Any(x => x.Contains("every Addressables entry")));
        }

        [Test]
        public void ClearAll_ScopeAll_RemovesUnownedEntriesToo_AndSaysSoInCautions()
        {
            Build(ClearAllOp);
            var preview = AddressTellerAutomation.ClearAll(null, ClearScope.All);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.AreEqual(2, preview.PlannedChanges.RemovedCount);
            Assert.IsTrue(preview.Cautions.Any(x => x.Contains("every Addressables entry")));

            var result = AddressTellerAutomation.ClearAll(preview.PlanId, ClearScope.All);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.AreEqual(2, result.AppliedChanges.RemovedCount);
            Assert.IsTrue(result.PlannedMatchesActual);
            Assert.IsEmpty(Settings.groups.SelectMany(g => g.entries).ToList());
        }

        [Test]
        public void ClearAll_ManagedKeepsEntriesInGroupsAddressTellerDoesNotOwn()
        {
            var c = Build(ClearAllOp);

            var result = Execute(c);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.AreEqual(1, result.AppliedChanges.RemovedCount);
            Assert.IsTrue(result.PlannedMatchesActual);
            Assert.AreEqual("Unowned", Settings.groups.SelectMany(g => g.entries).Single().address, "所有外のグループのエントリは残る。");
        }

        [Test]
        public void ClearAll_SavesOnlyTheGroupItChanged()
        {
            var c = Build(ClearAllOp);
            var preview = Preview(c);
            var saved = new List<UnityEngine.Object>();
            AutomationAssetSaver.s_saveAssetIfDirty = saved.Add;

            c.Call(preview.PlanId, null);

            CollectionAssert.AreEquivalent(new UnityEngine.Object[] { Settings, StubGroup }, saved, "変えていないグループ（所有外）は保存しない。");
        }

        [Test]
        public void ClearAll_ScopeIsPartOfThePlan_APlanIdFromAnotherScopeIsPlanMismatch()
        {
            var c = Build(ClearAllOp);
            var preview = AddressTellerAutomation.ClearAll();

            var result = AddressTellerAutomation.ClearAll(preview.PlanId, ClearScope.All);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
            Assert.IsFalse(c.IsApplied());
        }

        [Test]
        public void ClearAll_Managed_WithAConfigureFailure_IsRefusedWithOwnershipUnknown_AndNothingIsRemoved()
        {
            var c = Build(ClearAllOp);
            _allRules = new AddressRuleBase[] { new ThrowingConfigureRule() };
            LogAssert.ignoreFailingMessages = true;

            var preview = AddressTellerAutomation.ClearAll();
            var executing = AddressTellerAutomation.ClearAll("some-plan-id");

            Assert.AreEqual(AddressTellerOutcomes.Refused, preview.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.OwnershipUnknown, preview.RefusalReason);
            Assert.IsEmpty(preview.PlanId);
            Assert.AreEqual(AddressTellerRefusalReasons.OwnershipUnknown, executing.RefusalReason);
            Assert.IsFalse(executing.WriteStarted);
            Assert.IsFalse(c.IsApplied());
            Assert.IsEmpty(FilesIn("Clear"));
        }

        [Test]
        public void ClearAll_ScopeAll_DoesNotNeedGroupOwnership()
        {
            Build(ClearAllOp);
            _allRules = new AddressRuleBase[] { new ThrowingConfigureRule() };
            LogAssert.ignoreFailingMessages = true;

            var preview = AddressTellerAutomation.ClearAll(null, ClearScope.All);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
        }

        [Test]
        public void ClearAll_AnUnknownScope_IsRefusedAsInvalidArgument()
        {
            var c = Build(ClearAllOp);

            var result = AddressTellerAutomation.ClearAll(null, (ClearScope)99);

            Assert.AreEqual(AddressTellerRefusalReasons.InvalidArgument, result.RefusalReason);
            Assert.IsFalse(c.IsApplied());
        }

        [Test]
        public void ClearAll_NothingToClear_IsNoChanges_WithoutAPlanId_AndWithoutASnapshot()
        {
            _allRules = new AddressRuleBase[] { new OwnStubGroupRule() };

            var preview = AddressTellerAutomation.ClearAll();
            var executing = AddressTellerAutomation.ClearAll("some-plan-id");

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, preview.Outcome);
            Assert.IsEmpty(preview.PlanId);
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, executing.Outcome);
            Assert.IsEmpty(FilesIn("Clear"));
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, ReadResultFile(_resultFilePath).Outcome);
        }

        [Test]
        public void ClearAll_TheClearSnapshotCanBeRestoredThroughRestoreSnapshot()
        {
            var c = Build(ClearAllOp);
            var cleared = Execute(c);
            Assert.IsTrue(c.IsApplied(), "前提: 消えている。");

            var restorePreview = AddressTellerAutomation.RestoreSnapshot(cleared.PreExecutionSnapshotPath, SnapshotRestoreMode.Additive);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, restorePreview.Outcome, restorePreview.Message);
            var restored = AddressTellerAutomation.RestoreSnapshot(cleared.PreExecutionSnapshotPath, SnapshotRestoreMode.Additive, restorePreview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, restored.Outcome, restored.Message);
            Assert.IsFalse(c.IsApplied(), "Clear スナップショットから戻せる。");
            Assert.IsTrue(Settings.groups.SelectMany(g => g.entries).Single(e => e.address == "Owned").labels.Contains("tag"));
        }

        // ---------------------------------------------------------------------------------
        // RestoreSnapshot
        // ---------------------------------------------------------------------------------

        [Test]
        public void RestoreSnapshot_APathOutsideTheSnapshotFolder_IsRefusedAsPathOutOfScope()
        {
            BuildRestore();
            var outside = Path.Combine(Path.GetTempPath(), "AddressTellerSnapshot_outside.json");

            var result = AddressTellerAutomation.RestoreSnapshot(outside, SnapshotRestoreMode.Additive);

            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void RestoreSnapshot_AFileNotFollowingTheNamingRule_IsRefusedAsPathOutOfScope()
        {
            BuildRestore();
            var notASnapshot = Path.Combine(SnapshotRoot, "notes.json");
            File.WriteAllText(notASnapshot, "{}");

            var result = AddressTellerAutomation.RestoreSnapshot(notASnapshot, SnapshotRestoreMode.Additive);

            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason);
        }

        [Test]
        public void RestoreSnapshot_AnEmptyPath_IsRefusedAsPathOutOfScope()
        {
            var result = AddressTellerAutomation.RestoreSnapshot(null, SnapshotRestoreMode.Additive);

            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason);
        }

        [Test]
        public void RestoreSnapshot_AMissingFileInsideTheFolder_IsRefusedAsSnapshotLoadFailed()
        {
            var result = AddressTellerAutomation.RestoreSnapshot(
                Path.Combine(SnapshotRoot, "AddressTellerSnapshot_missing.json"), SnapshotRestoreMode.Additive);

            Assert.AreEqual(AddressTellerRefusalReasons.SnapshotLoadFailed, result.RefusalReason);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void RestoreSnapshot_AnUnknownMode_IsRefusedAsInvalidArgument()
        {
            var c = BuildRestore();

            var result = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, (SnapshotRestoreMode)99);

            Assert.AreEqual(AddressTellerRefusalReasons.InvalidArgument, result.RefusalReason);
            Assert.IsFalse(c.IsApplied());
        }

        [Test]
        public void RestoreSnapshot_PreviewOfEitherMode_SaysItCannotBeUndone_AndToSaveASnapshotAndConfirmFirst()
        {
            BuildRestore();

            foreach (var mode in new[] { SnapshotRestoreMode.Exact, SnapshotRestoreMode.Additive })
            {
                var preview = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, mode);

                Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, $"{mode}: {preview.Message}");
                var caution = preview.Cautions.Single(x => x.Contains("cannot be undone"));
                StringAssert.Contains("overwrites the address and group", caution, mode.ToString());
                StringAssert.Contains("Call SaveSnapshot first", caution, mode.ToString());
                StringAssert.Contains("Confirm with a human before executing", caution, mode.ToString());
                Assert.AreEqual(mode == SnapshotRestoreMode.Exact, caution.Contains("removes the labels"), $"{mode}: ラベルを外すのは Exact だけ。");
            }
        }

        [Test]
        public void RestoreSnapshot_ModeIsPartOfThePlan_APlanIdFromAnotherModeIsPlanMismatch()
        {
            var c = BuildRestore();
            var exact = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Exact);

            var result = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Additive, exact.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(c.IsApplied());
        }

        [Test]
        public void RestoreSnapshot_Exact_RemovesLabelsAddedSince_Additive_KeepsThem()
        {
            BuildRestore();
            var additivePreview = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Additive);
            var additive = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Additive, additivePreview.PlanId);
            Assert.AreEqual(AddressTellerOutcomes.Executed, additive.Outcome, additive.Message);
            var entry = Settings.FindAssetEntry(_restoreGuid);
            Assert.AreEqual("Foo", entry.address);
            CollectionAssert.AreEquivalent(new[] { "keep", "extra" }, entry.labels, "Additive は現在のラベルを残す。");

            var exactPreview = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Exact);
            var exact = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Exact, exactPreview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, exact.Outcome, exact.Message);
            CollectionAssert.AreEquivalent(new[] { "keep" }, Settings.FindAssetEntry(_restoreGuid).labels, "Exact はスナップショットに無いラベルを外す。");
        }

        [Test]
        public void RestoreSnapshot_NeverRemovesEntries_AndAddsTheOnesTheSnapshotHas()
        {
            // スナップショットには Keep と Gone がある。そのあと Gone を消し、スナップショットに無い Extra を足す。
            AddEntry(GuidOf(Prefab("Keep.prefab")), StubGroup, "Keep");
            var goneGuid = GuidOf(Prefab("Gone.prefab"));
            var goneEntry = AddEntry(goneGuid, StubGroup, "Gone");
            var snapshotPath = WriteSnapshotFile(Capture(), "AddressTellerSnapshot_NeverRemoves.json").Path;
            StubGroup.RemoveAssetEntry(goneEntry);
            var extraGuid = GuidOf(Prefab("Extra.prefab"));
            AddEntry(extraGuid, StubGroup, "Extra");

            var preview = AddressTellerAutomation.RestoreSnapshot(snapshotPath, SnapshotRestoreMode.Exact);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            var result = AddressTellerAutomation.RestoreSnapshot(snapshotPath, SnapshotRestoreMode.Exact, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsNotNull(Settings.FindAssetEntry(extraGuid), "復元は、スナップショットに無いエントリを消さない。");
            Assert.IsNotNull(Settings.FindAssetEntry(goneGuid), "スナップショットにあるエントリは作られる。");
            Assert.AreEqual(0, result.AppliedChanges.RemovedCount);
            Assert.AreEqual(1, result.AppliedChanges.AddedCount);
        }

        [Test]
        public void RestoreSnapshot_PreviewListsSkippedEntriesWithTheirReason()
        {
            BuildRestore();
            var snapshot = Capture();
            snapshot.Entries.Add(SnapEntry(FakeGuid(9), "ghost", StubGroupName));
            var file = WriteSnapshotFile(snapshot, "AddressTellerSnapshot_Skip.json");
            // スキップだけでは差分にならず NoChanges になる。復元で変わるエントリを 1 件作っておく。
            Settings.FindAssetEntry(_restoreGuid).SetAddress("ChangedAfterSnapshot");

            var preview = AddressTellerAutomation.RestoreSnapshot(file.Path, SnapshotRestoreMode.Additive);

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            var skipped = preview.Items.Single(i => i.Kind == "RestoreSkipped");
            Assert.AreEqual(FakeGuid(9), skipped.Id);
            Assert.AreEqual(nameof(AddressTellerSnapshotService.RestoreSkipReason.Missing), skipped.Reason);
        }

        [Test]
        public void RestoreSnapshot_RewritingTheSnapshotAfterPreview_IsPlanMismatch()
        {
            var c = BuildRestore();
            var preview = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Exact);

            // 同じパスのまま、中身（戻す先の状態）を書き換える。
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(_restoreSnapshotPath, out var snapshot, out _));
            snapshot.Entries[0].Address = "RewrittenAddress";
            File.WriteAllText(_restoreSnapshotPath, snapshot.ToJson());

            var result = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Exact, preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
            Assert.IsFalse(c.IsApplied());
        }

        [Test]
        public void RestoreSnapshot_WhenTheStateAlreadyMatches_IsNoChanges()
        {
            var c = BuildRestore();
            Assert.AreEqual(AddressTellerOutcomes.Executed, Execute(c).Outcome);

            var again = c.Call(null, null);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, again.Outcome);
            Assert.IsEmpty(again.PlanId);
        }

        // ---------------------------------------------------------------------------------
        // RemoveUnusedManagedLabels
        // ---------------------------------------------------------------------------------

        [Test]
        public void RemoveUnusedManagedLabels_PreviewListsTheDefinitions_AndSaysItCannotBeUndone()
        {
            BuildLabels();

            var preview = AddressTellerAutomation.RemoveUnusedManagedLabels();

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            CollectionAssert.AreEqual(new[] { "unusedA", "unusedB" }, preview.Items.Where(i => i.Kind == "UnusedLabel").Select(i => i.Id).ToList());
            Assert.AreEqual(0, preview.PlannedChanges.AddedCount + preview.PlannedChanges.RemovedCount + preview.PlannedChanges.ChangedCount, "エントリは変わらない。");
            Assert.IsTrue(preview.Cautions.Any(x => x.Contains("cannot be undone")));
            Assert.IsTrue(Settings.GetLabels().Contains("unusedA"), "プレビューは消さない。");
        }

        [Test]
        public void RemoveUnusedManagedLabels_Execution_RemovesTheDefinitionsAndForgetsThemInTheLedger()
        {
            var c = BuildLabels();
            AddressTellerOperationResult result = null;

            CaptureLogs(() => result = Execute(c), out var logs, out _);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            CollectionAssert.AreEqual(new[] { "unusedA", "unusedB" }, result.Items.Where(i => i.Kind == "RemovedLabel").Select(i => i.Id).ToList());
            Assert.IsTrue(result.PlannedMatchesActual);
            Assert.AreEqual(0, result.AppliedChanges.RemovedCount, "消すのはラベル定義で、エントリではない。");
            Assert.IsFalse(Settings.GetLabels().Contains("unusedA"));
            Assert.IsFalse(Settings.GetLabels().Contains("unusedB"));
            CollectionAssert.IsEmpty(AddressTellerLabelLedger.GetAll());
            Assert.IsTrue(logs.Any(l => l.Contains("2 label definitions removed")), "要約の行に、消した定義の数が入る。");
        }

        [Test]
        public void RemoveUnusedManagedLabels_NeverTouchesLabelsAddressTellerDidNotWrite()
        {
            var c = BuildLabels();
            Settings.AddLabel("handmade", false);

            Execute(c);

            Assert.IsTrue(Settings.GetLabels().Contains("handmade"), "台帳に無いラベルは誰も使っていなくても消さない。");
        }

        [Test]
        public void RemoveUnusedManagedLabels_ALabelInUseIsNotListed()
        {
            BuildLabels();
            AddEntry(GuidOf(Prefab("Foo.prefab")), StubGroup, "Foo", "unusedA");

            var preview = AddressTellerAutomation.RemoveUnusedManagedLabels();

            CollectionAssert.AreEqual(new[] { "unusedB" }, preview.Items.Where(i => i.Kind == "UnusedLabel").Select(i => i.Id).ToList());
        }

        [Test]
        public void RemoveUnusedManagedLabels_WithNothingToRemove_IsNoChanges_WithoutAPlanId()
        {
            var preview = AddressTellerAutomation.RemoveUnusedManagedLabels();
            var executing = AddressTellerAutomation.RemoveUnusedManagedLabels("some-plan-id");

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, preview.Outcome);
            Assert.IsEmpty(preview.PlanId);
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, executing.Outcome);
            Assert.IsFalse(executing.WriteStarted);
        }

        [Test]
        public void RemoveUnusedManagedLabels_WithADetailLimitOfZero_ReportsTheTotalButListsNothing()
        {
            BuildLabels();

            var preview = AddressTellerAutomation.RemoveUnusedManagedLabels(null, 0);

            Assert.IsEmpty(preview.Items);
            Assert.AreEqual(2, preview.Summary.ItemCount, "件数は常に全件。");
            Assert.IsTrue(preview.Truncated);
        }

        // ---------------------------------------------------------------------------------
        // RemoveEntriesForMissingAssets
        // ---------------------------------------------------------------------------------

        [Test]
        public void RemoveEntriesForMissingAssets_PreviewListsTheEntriesWithAClassification_AndThePackageCheck()
        {
            BuildMissing();

            var preview = AddressTellerAutomation.RemoveEntriesForMissingAssets();

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.AreEqual(2, preview.PlannedChanges.RemovedCount);
            foreach (var entry in preview.PlannedChanges.Entries)
                Assert.AreEqual(AutomationResultConverter.MissingEntryHint(entry.Path), entry.Note, "Path は Addressables がキャッシュした旧パスで、Note はその分類。");
            Assert.IsTrue(preview.Details.PackageCheck.Checked);
            Assert.IsEmpty(preview.Details.PackageCheck.Names);
            Assert.AreEqual(0, preview.Details.PendingImportCount);
            Assert.IsTrue(preview.Cautions.Any(x => x.Contains("temporarily unavailable")), "一時的に無いだけの可能性を、人間に確認する注意として添える。");
        }

        [Test]
        public void RemoveEntriesForMissingAssets_WithAnUnresolvedPackage_IsRefused_AtPreviewAndAtExecution_AndWritesNothing()
        {
            var c = BuildMissing();
            _packageCheck = UnresolvedPackageCheck.Succeeded(new[] { "com.example.pkg" });

            var preview = AddressTellerAutomation.RemoveEntriesForMissingAssets();
            var executing = AddressTellerAutomation.RemoveEntriesForMissingAssets("some-plan-id");

            Assert.AreEqual(AddressTellerOutcomes.Refused, preview.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.UnresolvedPackages, preview.RefusalReason);
            Assert.IsEmpty(preview.PlanId);
            CollectionAssert.AreEqual(new[] { "com.example.pkg" }, preview.Details.PackageCheck.Names);
            Assert.AreEqual(AddressTellerRefusalReasons.UnresolvedPackages, executing.RefusalReason);
            Assert.IsFalse(executing.WriteStarted);
            Assert.IsFalse(c.IsApplied());
            Assert.IsEmpty(FilesIn("Clear"));
        }

        [Test]
        public void RemoveEntriesForMissingAssets_APackageThatBecomesUnresolvedAfterPreview_IsRefusedAtExecution()
        {
            var c = BuildMissing();
            var preview = Preview(c);

            _packageCheck = UnresolvedPackageCheck.Succeeded(new[] { "com.example.pkg" });
            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerRefusalReasons.UnresolvedPackages, result.RefusalReason, "実行時にも未解決パッケージを再判定する。");
            Assert.IsFalse(c.IsApplied());
            Assert.IsEmpty(FilesIn("Clear"));
        }

        [Test]
        public void RemoveEntriesForMissingAssets_AnUnresolvedPackageWithoutMissingEntries_IsNoChanges()
        {
            _packageCheck = UnresolvedPackageCheck.Succeeded(new[] { "com.example.pkg" });

            var preview = AddressTellerAutomation.RemoveEntriesForMissingAssets();

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, preview.Outcome, "Missing が無ければ、未解決パッケージがあっても止めない。");
        }

        [Test]
        public void RemoveEntriesForMissingAssets_AMissingEntryCachedUnderPackages_IsRemoved_WhenNoPackageIsUnresolved()
        {
            // Addressables がキャッシュしている旧パスを Packages/ 配下にする（実在の Packages/ を触らずに作る手段が、非公開フィールドの設定だけ）。
            const string cachedPath = "Packages/com.example.pkg/Gone.prefab";
            var entry = AddEntry(FakeGuid(7), StubGroup, "PackageGone");
            var cacheField = typeof(AddressableAssetEntry).GetField("m_cachedAssetPath", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            // 見つからない・反映されないのは Addressables の版差（内部実装の変更）。隠さず失敗にして、直す場所を示す。
            if (cacheField == null) Assert.Fail("AddressableAssetEntry.m_cachedAssetPath（非公開フィールド）が見つからない。この Addressables の版ではキャッシュの持ち方が変わっている。" +
                "AddressableAssetEntry.AssetPath のソースを見て、Packages/ 配下のキャッシュパスを作る手段をこのテストで直すこと。");
            cacheField.SetValue(entry, cachedPath);
            if (entry.AssetPath != cachedPath) Assert.Fail($"m_cachedAssetPath を設定しても AssetPath に反映されなかった（AssetPath = '{entry.AssetPath}'）。" +
                "この Addressables の版では AssetPath の求め方が変わっている。AddressableAssetEntry.AssetPath のソースを見て、このテストのキャッシュパスの作り方を直すこと。");

            // 未解決パッケージは無い（照合は成功し、Names が空）。
            _packageCheck = UnresolvedPackageCheck.Succeeded(Array.Empty<string>());

            var preview = AddressTellerAutomation.RemoveEntriesForMissingAssets();

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            var row = preview.PlannedChanges.Entries.Single();
            Assert.AreEqual(cachedPath, row.Path);
            Assert.AreEqual("UnderPackages", row.Note);

            var result = AddressTellerAutomation.RemoveEntriesForMissingAssets(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsNull(Settings.FindAssetEntry(FakeGuid(7)), "未解決パッケージが無ければ、Packages/ 配下の Missing も削除される。");
            Assert.AreEqual(1, result.AppliedChanges.RemovedCount);
        }

        [Test]
        public void RemoveEntriesForMissingAssets_WhenThePackageCheckCannotBePerformed_IsNotRefused_AndCarriesTheError()
        {
            var c = BuildMissing();
            _packageCheck = UnresolvedPackageCheck.Failed("manifest unreadable");

            var preview = AddressTellerAutomation.RemoveEntriesForMissingAssets();

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.IsFalse(preview.Details.PackageCheck.Checked);
            Assert.AreEqual("manifest unreadable", preview.Details.PackageCheck.Error);
            Assert.IsTrue(preview.Cautions.Any(x => x.Contains("manifest unreadable")), "照合できなかった理由を Caution に必ず含める。");

            var result = c.Call(preview.PlanId, null);
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, "照合できなくても修復を封鎖しない。");
        }

        [Test]
        public void RemoveEntriesForMissingAssets_EntriesWaitingToBeImported_AreLeftOutOfThePlan()
        {
            BuildMissing();
            var pending = CreatePendingImportGuid("Pending.txt");
            AddEntry(pending, StubGroup, "Pending");

            var preview = AddressTellerAutomation.RemoveEntriesForMissingAssets();

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.AreEqual(1, preview.Details.PendingImportCount);
            Assert.IsTrue(preview.Cautions.Any(x => x.Contains("RefreshAssetDatabase")));
            Assert.IsFalse(preview.PlannedChanges.Entries.Any(e => e.Guid == pending));

            var result = AddressTellerAutomation.RemoveEntriesForMissingAssets(preview.PlanId);
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsNotNull(Settings.FindAssetEntry(pending), "取り込み待ちのエントリは消さない。");
        }

        [Test]
        public void RemoveEntriesForMissingAssets_AnAssetThatComesBackBeforeTheRemoval_IsKeptAndReported()
        {
            var c = BuildMissing();
            var comingBack = Guid.NewGuid().ToString("N");
            AddEntry(comingBack, StubGroup, "Back");
            var preview = Preview(c);
            Assert.AreEqual(3, preview.PlannedChanges.RemovedCount, "前提: 3 件とも Missing。");
            // 書き込みの直前（Running を書いた後）にアセットが戻った状態を作る。
            AutomationGuard.s_afterWriteStarted = () =>
            {
                WriteToDisk(StubFolder + "/Back.txt", comingBack);
                AssetDatabase.ImportAsset(StubFolder + "/Back.txt", ImportAssetOptions.ForceSynchronousImport);
            };

            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.AreEqual(2, result.AppliedChanges.RemovedCount);
            Assert.IsFalse(result.PlannedMatchesActual);
            var kept = result.Items.Single(i => i.Kind == "KeptBecauseExists");
            Assert.AreEqual(comingBack, kept.Id);
            Assert.IsNotNull(Settings.FindAssetEntry(comingBack));
            Assert.IsTrue(c.IsApplied());
        }

        [Test]
        public void RemoveEntriesForMissingAssets_AnAssetWaitingToBeImportedAtTheRemoval_IsKeptAndReported()
        {
            var c = BuildMissing();
            // 一度も取り込まれていない GUID はパスが引けず Missing 扱いになる（取り込み待ちとは別）。
            // 「プレビュー時は Missing、書き込み直前には取り込み待ち」にするため、フィクスチャが作る取り込み待ち
            // （一度取り込んで消し、旧パスだけが残る状態）のファイルをディスクから消して、Missing に戻す。
            var arriving = CreatePendingImportGuid("Arriving.txt");
            var arrivingPath = StubFolder + "/Arriving.txt";
            var arrivingFull = Path.GetFullPath(arrivingPath);
            File.Delete(arrivingFull);
            File.Delete(arrivingFull + ".meta");
            AddEntry(arriving, StubGroup, "Arriving");
            var preview = Preview(c);
            Assert.AreEqual(3, preview.PlannedChanges.RemovedCount, "前提: プレビューの時点では 3 件とも Missing。");
            AutomationGuard.s_afterWriteStarted = () => WriteToDisk(arrivingPath, arriving);

            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            var kept = result.Items.Single(i => i.Kind == "KeptBecausePendingImport");
            Assert.AreEqual(arriving, kept.Id);
            Assert.IsNotNull(Settings.FindAssetEntry(arriving));
        }

        [Test]
        public void RemoveEntriesForMissingAssets_TheDeletionSnapshotHoldsTheRemovedEntries()
        {
            var c = BuildMissing();

            var result = Execute(c);

            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(result.PreExecutionSnapshotPath, out var snapshot, out var error), error);
            CollectionAssert.IsSubsetOf(new[] { FakeGuid(1), FakeGuid(2) }, snapshot.Entries.Select(e => e.Guid).ToList());
        }

        // ---------------------------------------------------------------------------------
        // 途中で終わったときの記録・結果の定義
        // ---------------------------------------------------------------------------------

        /// <summary>最初の「エントリを消した」通知で例外を投げる（1 件消えた時点で止める）。</summary>
        private sealed class ThrowAfterFirstRemoval : IDisposable
        {
            private readonly AddressableAssetSettings _settings;
            private bool _thrown;

            public ThrowAfterFirstRemoval(AddressableAssetSettings settings)
            {
                _settings = settings;
                _settings.OnModification += Handler;
            }

            private void Handler(AddressableAssetSettings settings, AddressableAssetSettings.ModificationEvent e, object data)
            {
                if (e != AddressableAssetSettings.ModificationEvent.EntryRemoved || _thrown) return;
                _thrown = true;
                throw new InvalidOperationException("failed halfway through the removal");
            }

            public void Dispose() => _settings.OnModification -= Handler;
        }

        [TestCase(ClearAllOp, "Cleared entry:")]
        [TestCase(MissingOp, "Removed entry for missing asset")]
        public void Execute_WhenItFailsHalfwayThroughTheRemoval_LogsOnlyTheEntriesThatAreGone(string operation, string fragment)
        {
            var c = Build(operation);
            if (operation == ClearAllOp) AddEntry(GuidOf(Prefab("Owned2.prefab")), StubGroup, "Owned2");
            var preview = Preview(c);
            LogAssert.ignoreFailingMessages = true;
            AddressTellerOperationResult result = null;
            List<string> warnings;

            using (new ThrowAfterFirstRemoval(Settings))
                CaptureLogs(() => result = c.Call(preview.PlanId, null), out _, out warnings);

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome, $"{operation}: {result.Message}");
            Assert.IsTrue(result.WriteStarted, operation);
            Assert.AreEqual(1, result.AppliedChanges.RemovedCount, $"{operation}: 実測では 1 件だけ消えている。");
            Assert.IsTrue(result.PartiallyApplied, operation);
            var removedLines = warnings.Where(w => w.Contains(fragment)).ToList();
            Assert.AreEqual(1, removedLines.Count, $"{operation}: 消えた分だけを Warning にする（消えていないエントリは出さない）。");
            StringAssert.Contains(result.AppliedChanges.Entries.Single().Guid, removedLines[0], operation);
        }

        [Test]
        public void RemoveEntriesForMissingAssets_WhenEveryEntryIsKeptAtTheLastMoment_IsNoChanges_ButWriteStartedStaysTrue()
        {
            var comingBack = Guid.NewGuid().ToString("N");
            AddEntry(comingBack, StubGroup, "Back");
            var preview = AddressTellerAutomation.RemoveEntriesForMissingAssets();
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            AutomationGuard.s_afterWriteStarted = () =>
            {
                WriteToDisk(StubFolder + "/Back.txt", comingBack);
                AssetDatabase.ImportAsset(StubFolder + "/Back.txt", ImportAssetOptions.ForceSynchronousImport);
            };

            var result = AddressTellerAutomation.RemoveEntriesForMissingAssets(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome, result.Message);
            Assert.IsTrue(result.WriteStarted, "Running を書いた時点で true。結果が NoChanges でも変わらない。");
            Assert.IsNotEmpty(result.PreExecutionSnapshotPath, "スナップショットは取ったので、結果に残す。");
            Assert.AreEqual("KeptBecauseExists", result.Items.Single().Kind);
            Assert.AreEqual(0, result.AppliedChanges.RemovedCount);
            var onDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, onDisk.Outcome);
            Assert.IsTrue(onDisk.WriteStarted, "結果ファイルの最終結果も同じ。");
            Assert.IsNotNull(Settings.FindAssetEntry(comingBack));
        }

        [Test]
        public void RestoreSnapshot_Exact_LogsEachLabelItTakesOff_AndEachIssueTheRestoreReports()
        {
            BuildRestore();
            // 現在のグループに無いグループのエントリをスナップショットに足す（スキップされ、issue として報告される）。
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(_restoreSnapshotPath, out var snapshot, out _));
            snapshot.Entries.Add(SnapEntry(FakeGuid(9), "ghost", "NoSuchGroup"));
            File.WriteAllText(_restoreSnapshotPath, snapshot.ToJson());
            var preview = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Exact);
            var skippedDetail = preview.Items.Single(i => i.Kind == "RestoreSkipped").Detail;
            AddressTellerOperationResult result = null;

            CaptureLogs(() => result = AddressTellerAutomation.RestoreSnapshot(_restoreSnapshotPath, SnapshotRestoreMode.Exact, preview.PlanId), out _, out var warnings);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.AreEqual(1, warnings.Count(w => w.Contains("Removed label from entry") && w.Contains("label='extra'") && w.Contains(_restoreGuid)));
            Assert.AreEqual(1, warnings.Count(w => w == "[AddressTeller] " + skippedDetail), "管理ウィンドウの Restore と同じく、issue を 1 件ずつ Warning にする。");
        }

        // ---------------------------------------------------------------------------------
        // 要求の違い・台帳
        // ---------------------------------------------------------------------------------

        [Test]
        public void ClearAll_ScopeAll_DoesNotCollectRules_AndDoesNotWarnAboutStaleRules()
        {
            Build(ClearAllOp);
            var originalFailed = AutomationGuard.s_scriptCompilationFailed;
            AutomationGuard.s_scriptCompilationFailed = () => true;
            AutomationGuard.s_collectAllRules = () => throw new InvalidOperationException("rules must not be collected for scope All");
            try
            {
                var all = AddressTellerAutomation.ClearAll(null, ClearScope.All);
                Assert.AreEqual(AddressTellerOutcomes.Previewed, all.Outcome, all.Message);
                Assert.IsFalse(all.Cautions.Any(x => x.Contains("script compilation failed")), "All はルールを評価しないので、古いルールの注意は付けない。");

                AutomationGuard.s_collectAllRules = () => _allRules;
                var managed = AddressTellerAutomation.ClearAll();
                Assert.AreEqual(AddressTellerOutcomes.Previewed, managed.Outcome, managed.Message);
                Assert.IsTrue(managed.Cautions.Any(x => x.Contains("script compilation failed")), "Managed は所有権にルールを使うので、注意を付ける。");
            }
            finally
            {
                AutomationGuard.s_scriptCompilationFailed = originalFailed;
            }
        }

        [Test]
        public void RemoveUnusedManagedLabels_WhenTheLedgerIsBroken_IsRefusedAsLedgerLoadFailed_AndWritesNothing()
        {
            var c = BuildLabels();
            var preview = Preview(c);
            File.WriteAllText(AddressTellerLabelLedger.AbsoluteFilePath, "not a ledger");
            AddressTellerLabelLedger.ResetInMemoryState();

            var previewAgain = c.Call(null, null);
            var result = c.Call(preview.PlanId, null);

            Assert.AreEqual(AddressTellerRefusalReasons.LedgerLoadFailed, previewAgain.RefusalReason);
            Assert.AreEqual(AddressTellerRefusalReasons.LedgerLoadFailed, result.RefusalReason);
            Assert.IsFalse(File.Exists(_resultFilePath), "ガードが止めた拒否は結果ファイルを書かない。");
            Assert.IsTrue(Settings.GetLabels().Contains("unusedA"));
        }

        // ---------------------------------------------------------------------------------
        // 部品・自己記述
        // ---------------------------------------------------------------------------------

        [Test]
        public void HasNoPlannedChanges_IsTrueOnlyWhenNothingIsAddedRemovedOrChanged()
        {
            Assert.IsTrue(AutomationResultConverter.HasNoPlannedChanges(null));
            Assert.IsTrue(AutomationResultConverter.HasNoPlannedChanges(new AddressTellerOperationResult()));
            Assert.IsFalse(AutomationResultConverter.HasNoPlannedChanges(new AddressTellerOperationResult { PlannedChanges = new AddressTellerChangeSet { AddedCount = 1 } }));
            Assert.IsFalse(AutomationResultConverter.HasNoPlannedChanges(new AddressTellerOperationResult { PlannedChanges = new AddressTellerChangeSet { RemovedCount = 1 } }));
            Assert.IsFalse(AutomationResultConverter.HasNoPlannedChanges(new AddressTellerOperationResult { PlannedChanges = new AddressTellerChangeSet { ChangedCount = 1 } }));
        }

        [Test]
        public void Describe_ListsTheFourOperationsAsTwoStepOperationsTakingAPlanId()
        {
            var description = JsonUtility.FromJson<AutomationDescription>(AddressTellerAutomation.Describe());

            foreach (var operation in AllOperations)
            {
                var described = description.Operations.Single(o => o.Name == operation);
                Assert.AreEqual(AutomationOperationCatalog.CategoryTwoStep, described.Category, operation);
                Assert.IsTrue(described.Parameters.Any(p => p.Name == "planId"), operation);
            }

            Assert.AreEqual("Managed", description.Operations.Single(o => o.Name == ClearAllOp).Parameters.Single(p => p.Name == "scope").Default);
        }
    }
}

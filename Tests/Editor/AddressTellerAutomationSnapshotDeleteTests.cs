using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 自動化 API のスナップショット削除（DeleteSnapshot）と、管理ウィンドウの削除処理。
    /// 2 段階の契約（プレビューは何も書かない、planId の照合、再実行の安全、結果ファイル、ログ、UI を開かない）に加え、
    /// 削除できる範囲（命名規則・スナップショットフォルダ内・Auto は API から保護）、Clear の注意、Assets 配下の .meta、
    /// 管理ウィンドウへの通知を確かめる。スナップショットは fixture が用意する一時フォルダに置き、実プロジェクトのフォルダには触れない。
    /// </summary>
    public class AddressTellerAutomationSnapshotDeleteTests : AddressTellerOperationDialogFixture
    {
        private const string DeleteOp = nameof(AddressTellerAutomation.DeleteSnapshot);

        private bool _playing;
        private string _resultFilePath;

        private Func<bool> _originalIsPlaying;
        private Func<UnityEditor.AddressableAssets.Settings.AddressableAssetSettings> _originalGetSettings;
        private string _originalResultFileOverride;
        private Action<UnityEngine.Object> _originalSaveAssetIfDirty;

        [SetUp]
        public void SetUpAutomation()
        {
            _originalIsPlaying = AutomationGuard.s_isPlaying;
            _originalGetSettings = AutomationGuard.s_getAddressableSettings;
            _originalResultFileOverride = LastOperationResultFile.s_pathOverride;
            _originalSaveAssetIfDirty = AutomationAssetSaver.s_saveAssetIfDirty;

            _playing = false;
            AutomationPlanMemory.Clear();
            _resultFilePath = Path.Combine(Path.GetTempPath(), $"AddressTellerAutomationDeleteTests_{Guid.NewGuid():N}.json");

            AutomationGuard.s_isPlaying = () => _playing;
            AutomationGuard.s_getAddressableSettings = () => Settings;
            LastOperationResultFile.s_pathOverride = _resultFilePath;
        }

        [TearDown]
        public void TearDownAutomation()
        {
            AutomationGuard.s_isPlaying = _originalIsPlaying;
            AutomationGuard.s_getAddressableSettings = _originalGetSettings;
            AutomationGuard.s_afterWriteStarted = null;
            AutomationAssetSaver.s_saveAssetIfDirty = _originalSaveAssetIfDirty;
            LastOperationResultFile.s_pathOverride = _originalResultFileOverride;
            AutomationPlanMemory.Clear();

            if (_resultFilePath != null && File.Exists(_resultFilePath)) File.Delete(_resultFilePath);
        }

        // ---------------------------------------------------------------------------------
        // 準備
        // ---------------------------------------------------------------------------------

        /// <summary>現在の状態のスナップショットを、SnapshotRoot（または直下のサブフォルダ）へ書いてパスを返す。</summary>
        private string WriteSnapshot(string subFolder, string fileName)
        {
            AddEntry(FakeGuid(1), StubGroup, "A");
            var folder = subFolder == null ? SnapshotRoot : Path.Combine(SnapshotRoot, subFolder);
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, fileName);
            File.WriteAllText(path, Capture().ToJson());
            return path;
        }

        private static AddressTellerOperationResult ReadResultFile(string path)
            => AddressTellerOperationResult.FromJson(File.ReadAllText(path));

        private static AddressTellerOperationResult Preview(string path)
        {
            var preview = AddressTellerAutomation.DeleteSnapshot(path);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.IsNotEmpty(preview.PlanId);
            return preview;
        }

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

        private string UseSnapshotFolderInsideAssets()
        {
            var folder = Path.Combine(Application.dataPath, "_AddressTellerTestTemp", "DeleteTestsSnapshots_" + Guid.NewGuid().ToString("N"));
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

        // ---------------------------------------------------------------------------------
        // 2 段階
        // ---------------------------------------------------------------------------------

        [Test]
        public void Preview_WritesNothing_AndReturnsAPlanId_WithTheFileInSnapshots()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Preview.json");

            var preview = Preview(path);

            Assert.IsTrue(File.Exists(path), "プレビューは消さない。");
            Assert.IsFalse(File.Exists(_resultFilePath), "プレビューは結果ファイルを書かない。");
            var info = preview.Snapshots.Single();
            Assert.AreEqual(path, info.Path);
            Assert.AreEqual("Manual", info.Kind);
            Assert.IsFalse(preview.WriteStarted);
            Assert.IsTrue(preview.Cautions.Any(c => c.Contains("cannot be undone")));
            Assert.IsTrue(preview.Cautions.Any(c => c.Contains("Confirm with a human")), "人間に確認してから実行する注意。");
            Assert.IsTrue(preview.Cautions.Any(c => c.Contains("no snapshot is taken first")), "実行前スナップショットは取らないことを伝える。");
            Assert.AreEqual(0, preview.PlannedChanges.AddedCount + preview.PlannedChanges.RemovedCount + preview.PlannedChanges.ChangedCount);
        }

        [Test]
        public void Execute_WithThePreviewedPlanId_DeletesTheFile_AndWritesTheResultFile()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Exec.json");
            var preview = Preview(path);

            var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsFalse(File.Exists(path));
            Assert.IsTrue(result.WriteStarted, "削除に着手した。");
            Assert.AreEqual(preview.PlanId, result.PlanId);
            Assert.AreEqual(preview.PlanId, result.RequestedPlanId);
            Assert.IsEmpty(result.PreExecutionSnapshotPath, "消す対象がスナップショットなので、実行前スナップショットは取らない。");
            Assert.AreEqual(0, result.AppliedChanges.AddedCount + result.AppliedChanges.RemovedCount + result.AppliedChanges.ChangedCount, "Addressables は変えない。");
            Assert.IsNotNull(Settings.FindAssetEntry(FakeGuid(1)), "エントリは消えない。");
            Assert.IsEmpty(FilesIn("Clear"), "Clear スナップショットも取らない。");
            Assert.IsEmpty(FilesIn("Auto"));

            var recorded = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Executed, recorded.Outcome);
            Assert.AreEqual(DeleteOp, recorded.Operation);
            Assert.IsNotEmpty(recorded.FinishedAtUtc);
            Assert.AreEqual(result.OperationId, recorded.OperationId);
        }

        [Test]
        public void Execute_WritesRunningJustBeforeTheFileIsDeleted()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Running.json");
            var preview = Preview(path);
            var existedAtRunning = false;
            AddressTellerOperationResult running = null;
            AutomationGuard.s_afterWriteStarted = () =>
            {
                existedAtRunning = File.Exists(path);
                running = ReadResultFile(_resultFilePath);
            };

            AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.IsTrue(existedAtRunning, "Running は削除の前に書く。");
            Assert.IsTrue(running.WriteStarted);
            Assert.IsEmpty(running.Outcome);
            Assert.IsEmpty(running.FinishedAtUtc);
            Assert.AreEqual(preview.PlanId, running.PlanId);
            Assert.IsFalse(File.Exists(path));
        }

        [Test]
        public void Execute_WhenTheFileChangedAfterPreview_IsPlanMismatch_AndKeepsTheFile()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Changed.json");
            var preview = Preview(path);

            // 同じパスのまま、中身を書き換える。
            File.WriteAllText(path, File.ReadAllText(path) + " ");

            var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsTrue(File.Exists(path));
            Assert.IsFalse(result.WriteStarted);
            Assert.AreNotEqual(preview.PlanId, result.PlanId, "新しい Plan を返す。");
        }

        [Test]
        public void Execute_WithAPlanIdOfAnotherPath_IsPlanMismatch()
        {
            var first = WriteSnapshot(null, "AddressTellerSnapshot_First.json");
            var second = WriteSnapshot(null, "AddressTellerSnapshot_Second.json");
            var preview = Preview(first);

            var result = AddressTellerAutomation.DeleteSnapshot(second, preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsTrue(File.Exists(first));
            Assert.IsTrue(File.Exists(second));
        }

        [Test]
        public void Execute_TheSamePlanIdTwice_NeverDeletesTwice_AndTheSecondIsNoChanges()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Twice.json");
            var preview = Preview(path);
            Assert.AreEqual(AddressTellerOutcomes.Executed, AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId).Outcome);

            var second = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, second.Outcome, "ファイルが無ければ、再試行は何もしない。");
            Assert.IsEmpty(second.PlanId);
            Assert.AreEqual(preview.PlanId, second.RequestedPlanId);
        }

        [Test]
        public void Preview_OfAFileThatDoesNotExist_IsNoChanges_WithoutAPlanId()
        {
            var result = AddressTellerAutomation.DeleteSnapshot(Path.Combine(SnapshotRoot, "AddressTellerSnapshot_Gone.json"));

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
            StringAssert.Contains("does not exist", result.Message);
        }

        [Test]
        public void Execute_WhenTheFileIsDeletedBetweenPreviewAndExecution_IsNoChanges()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Vanish.json");
            var preview = Preview(path);
            File.Delete(path);

            var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsFalse(result.WriteStarted, "照合の段階で止まったので、書き込みには着手していない。");
        }

        [Test]
        public void ACorruptSnapshotFile_CanBePreviewedAndDeleted_WithItsLoadError()
        {
            var path = Path.Combine(SnapshotRoot, "AddressTellerSnapshot_Corrupt.json");
            // 読めるJSONだが、未対応のスキーマ版（決定的に読み込みエラーになる）。
            File.WriteAllText(path, "{\"SchemaVersion\": 999, \"Entries\": []}");

            var preview = Preview(path);

            Assert.IsNotEmpty(preview.Snapshots.Single().LoadError);
            Assert.IsTrue(preview.Cautions.Any(c => c.Contains("cannot be read as a snapshot")));
            Assert.AreEqual(AddressTellerOutcomes.Executed, AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId).Outcome);
            Assert.IsFalse(File.Exists(path));
        }

        // ---------------------------------------------------------------------------------
        // 範囲
        // ---------------------------------------------------------------------------------

        [Test]
        public void APathOutsideTheSnapshotFolder_IsRefused_AsPathOutOfScope()
        {
            var outside = Path.Combine(Path.GetTempPath(), $"AddressTellerSnapshot_Outside_{Guid.NewGuid():N}.json");
            File.WriteAllText(outside, "{}");
            try
            {
                var preview = AddressTellerAutomation.DeleteSnapshot(outside);
                var executing = AddressTellerAutomation.DeleteSnapshot(outside, "some-plan-id");

                Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, preview.RefusalReason);
                Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, executing.RefusalReason);
                Assert.IsTrue(File.Exists(outside));
            }
            finally
            {
                File.Delete(outside);
            }
        }

        [Test]
        public void APathThatBreaksTheNamingRule_IsRefused_AsPathOutOfScope()
        {
            var notSnapshot = Path.Combine(SnapshotRoot, "notes.json");
            var wrongExtension = Path.Combine(SnapshotRoot, "AddressTellerSnapshot_X.txt");
            File.WriteAllText(notSnapshot, "{}");
            File.WriteAllText(wrongExtension, "{}");

            foreach (var path in new[] { notSnapshot, wrongExtension })
            {
                var result = AddressTellerAutomation.DeleteSnapshot(path);
                Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason, path);
                Assert.IsTrue(File.Exists(path), path);
            }
        }

        [Test]
        public void ATraversalOutOfTheSnapshotFolder_IsRefused_AsPathOutOfScope()
        {
            var outside = Path.Combine(Path.GetTempPath(), $"AddressTellerSnapshot_Traversal_{Guid.NewGuid():N}.json");
            File.WriteAllText(outside, "{}");
            try
            {
                var viaTraversal = Path.Combine(SnapshotRoot, "..", Path.GetFileName(outside));

                var result = AddressTellerAutomation.DeleteSnapshot(viaTraversal);

                Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason);
                Assert.IsTrue(File.Exists(outside));
            }
            finally
            {
                File.Delete(outside);
            }
        }

        [Test]
        public void AnEmptyPath_IsRefused_AsPathOutOfScope()
        {
            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, AddressTellerAutomation.DeleteSnapshot(null).RefusalReason);
            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, AddressTellerAutomation.DeleteSnapshot("  ").RefusalReason);
        }

        [Test]
        public void AnAutoSnapshot_IsRefused_AsAutoSnapshotProtected_AtPreviewAndExecution()
        {
            var path = WriteSnapshot("Auto", "AddressTellerSnapshot_Auto.json");

            var preview = AddressTellerAutomation.DeleteSnapshot(path);
            var executing = AddressTellerAutomation.DeleteSnapshot(path, "some-plan-id");

            Assert.AreEqual(AddressTellerOutcomes.Refused, preview.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.AutoSnapshotProtected, preview.RefusalReason);
            Assert.IsEmpty(preview.PlanId);
            Assert.AreEqual(AddressTellerRefusalReasons.AutoSnapshotProtected, executing.RefusalReason);
            Assert.IsFalse(executing.WriteStarted);
            Assert.IsTrue(File.Exists(path), "Auto はローテーションに任せ、API からは消さない。");
        }

        [Test]
        public void AClearSnapshot_PreviewCarriesACautionAboutTheWayBack_AndCanBeDeleted()
        {
            var path = WriteSnapshot("Clear", "AddressTellerSnapshot_Clear.json");

            var preview = Preview(path);

            Assert.AreEqual("Clear", preview.Snapshots.Single().Kind);
            Assert.IsTrue(preview.Cautions.Any(c => c.Contains("Clear snapshot") && c.Contains("way back")), "Missing 修復・Clear の復旧用であることを伝える。");

            var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsFalse(File.Exists(path));
        }

        [Test]
        public void AManualSnapshot_PreviewHasNoClearCaution()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Manual.json");

            var preview = Preview(path);

            Assert.IsFalse(preview.Cautions.Any(c => c.Contains("Clear snapshot")));
        }

        [Test]
        public void APathWithAFolderEndingInADotOrASpace_IsRefused_AsPathOutOfScope_AndDoesNotReachTheAutoSnapshot()
        {
            // Windows は区間の末尾のドット・空白を無視するので、"Auto." や "Auto " が Auto フォルダを指して保護をすり抜けうる。
            var auto = WriteSnapshot("Auto", "AddressTellerSnapshot_AutoDot.json");

            foreach (var folderName in new[] { "Auto.", "Auto ", "Auto..", "Clear.", "Sub ", "Auto::$INDEX_ALLOCATION", "Auto:stream" })
            {
                var viaTrailing = Path.Combine(SnapshotRoot, folderName, "AddressTellerSnapshot_AutoDot.json");

                var preview = AddressTellerAutomation.DeleteSnapshot(viaTrailing);
                var executing = AddressTellerAutomation.DeleteSnapshot(viaTrailing, "some-plan-id");

                Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, preview.RefusalReason, folderName);
                Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, executing.RefusalReason, folderName);
            }

            Assert.IsTrue(File.Exists(auto));
        }

        [Test]
        public void TryResolveSnapshotPath_RefusesANameEndingInADotOrASpace_ButAcceptsDotsInsideANameAndDotSegments()
        {
            var file = "AddressTellerSnapshot_X.json";

            Assert.IsFalse(AutomationPaths.TryResolveSnapshotPath(Path.Combine(SnapshotRoot, "Auto.", file), SnapshotRoot, out _, out var error));
            StringAssert.Contains("ends with a dot or a space", error);
            Assert.IsFalse(AutomationPaths.TryResolveSnapshotPath(SnapshotRoot + "/Auto /" + file, SnapshotRoot, out _, out _));
            Assert.IsFalse(AutomationPaths.TryResolveSnapshotPath(SnapshotRoot + "\\Auto.\\" + file, SnapshotRoot, out _, out _));

            Assert.IsFalse(AutomationPaths.TryResolveSnapshotPath(SnapshotRoot + "/Auto::$INDEX_ALLOCATION/" + file, SnapshotRoot, out _, out error));
            StringAssert.Contains("contains ':'", error);
            Assert.IsFalse(AutomationPaths.TryResolveSnapshotPath(SnapshotRoot + "/" + file + ":stream", SnapshotRoot, out _, out _));

            // 先頭のドライブ指定の ":" は許す（SnapshotRoot が "C:\\..." のとき）。
            Assert.IsTrue(AutomationPaths.TryResolveSnapshotPath(Path.Combine(SnapshotRoot, "Auto", file), SnapshotRoot, out _, out _));
            Assert.IsTrue(AutomationPaths.TryResolveSnapshotPath(Path.Combine(SnapshotRoot, "a.b", file), SnapshotRoot, out _, out _));
            Assert.IsTrue(AutomationPaths.TryResolveSnapshotPath(Path.Combine(SnapshotRoot, ".", "x", "..", file), SnapshotRoot, out _, out _), "'.' と '..' は区間として別に扱う。");
        }

        [Test]
        public void Execute_WhenTheFileChangedToTheSameSize_IsStillPlanMismatch_AndKeepsTheFile()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_SameSize.json");
            var preview = Preview(path);

            // サイズを変えずに、中身だけを書き換える（指紋がサイズだけに頼っていないこと）。
            var sizeBefore = new FileInfo(path).Length;
            var original = File.ReadAllText(path);
            var changed = original.Replace("\"A\"", "\"B\"");
            Assert.AreNotEqual(original, changed, "前提: 書き換えが効いている。");
            File.WriteAllText(path, changed);
            Assert.AreEqual(sizeBefore, new FileInfo(path).Length, "前提: 同じサイズ。");

            var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsTrue(File.Exists(path));
            Assert.IsFalse(result.WriteStarted);
        }

        // ---------------------------------------------------------------------------------
        // 共通の契約
        // ---------------------------------------------------------------------------------

        [Test]
        public void ItIsRefusedInPlayMode_WithoutDeleting_AndWithoutTouchingTheResultFile()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Play.json");
            _playing = true;

            var result = AddressTellerAutomation.DeleteSnapshot(path, "some-plan-id");

            Assert.AreEqual(AddressTellerRefusalReasons.PlayMode, result.RefusalReason);
            Assert.IsTrue(File.Exists(path));
            Assert.IsFalse(File.Exists(_resultFilePath));
        }

        [Test]
        public void Execute_LogsOneSummaryLine_AndOneWarningForTheDeletedFile()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Log.json");
            var preview = Preview(path);
            AddressTellerOperationResult result = null;

            CaptureLogs(() => result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId), out var logs, out var warnings);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.AreEqual(1, logs.Count(l => l.Contains($"[AddressTeller] {DeleteOp} Executed (operation ")), "実行ごとに要約は 1 行。");
            Assert.IsTrue(logs.Any(l => l.Contains($"plan {preview.PlanId}")));
            Assert.AreEqual(1, warnings.Count(w => w.Contains("Deleted snapshot file") && w.Contains(path)), "削除したファイルを Warning で 1 件ログする。");
        }

        [Test]
        public void Execute_NotifiesAnOpenSnapshotManagerWindow_OnlyWhenTheFileWasDeleted()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Notify.json");
            var raised = 0;
            Action handler = () => raised++;
            SnapshotFilesChanged.Raised += handler;
            try
            {
                var preview = Preview(path);
                Assert.AreEqual(0, raised, "プレビューは知らせない。");

                AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);
                Assert.AreEqual(1, raised, "削除したら、開いている管理ウィンドウへ知らせる。");

                AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);
                Assert.AreEqual(1, raised, "消さなかった再実行は知らせない。");
            }
            finally
            {
                SnapshotFilesChanged.Raised -= handler;
            }
        }

        [Test]
        public void Execute_OpensNoDialogOrWindow()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_NoUi.json");
            var windowsBefore = Resources.FindObjectsOfTypeAll<UnityEditor.EditorWindow>().Length;

            AddressTellerAutomation.DeleteSnapshot(path, Preview(path).PlanId);

            AssertNoDialogs();
            Assert.AreEqual(windowsBefore, Resources.FindObjectsOfTypeAll<UnityEditor.EditorWindow>().Length);
        }

        [Test]
        public void Execute_DoesNotSaveAnyAddressablesAsset_SoUnsavedSettingsStayUnsaved()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_NoSave.json");
            var preview = Preview(path);
            var saved = new List<UnityEngine.Object>();
            AutomationAssetSaver.s_saveAssetIfDirty = saved.Add;

            var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsEmpty(saved, "Addressables を触らない操作は、設定もグループも保存しない。");
        }

        [Test]
        public void ItWorksWithoutAnAddressablesSettings_BecauseItNeitherReadsNorChangesAddressables()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_NoAddressables.json");
            var preview = Preview(path);
            AutomationGuard.s_getAddressableSettings = () => null;

            var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsFalse(File.Exists(path));
        }

        // 削除を失敗させるため、Running を書いた直後（削除の直前）に、削除を許さない共有モードでファイルを開いたままにする。
        // Windows だけで成り立つ（他の OS は開いたままのファイルも消せる）。
        private static FileStream HoldOpenWithoutDeleteShare(string path)
            => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        // 開いたままのファイルを消せないのは Windows の挙動なので、他の OS では前提が成り立たない。理由つきで Ignore する
        // （Assume は Inconclusive になり、終了コードが失敗扱いになるため使わない）。
        private static void IgnoreUnlessWindows()
        {
            if (Application.platform != RuntimePlatform.WindowsEditor)
                Assert.Ignore("開いたままのファイルを消せないのは Windows の挙動。Windows 以外ではこのテストの前提（削除に失敗する状態）を作れない。");
        }

        [Test]
        public void Execute_WhenTheDeletionFails_IsFailed_WithRunningThenFailedInTheResultFile_AndSavesNothing()
        {
            IgnoreUnlessWindows();
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Locked.json");
            var preview = Preview(path);
            var saved = new List<UnityEngine.Object>();
            AutomationAssetSaver.s_saveAssetIfDirty = saved.Add;
            FileStream held = null;
            AddressTellerOperationResult running = null;
            AutomationGuard.s_afterWriteStarted = () =>
            {
                running = ReadResultFile(_resultFilePath);
                held = HoldOpenWithoutDeleteShare(path);
            };
            AddressTellerOperationResult result = null;

            LogAssert.Expect(LogType.Error, new Regex(Regex.Escape($"[AddressTeller] {DeleteOp} Failed (operation ")));
            try
            {
                result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);
            }
            finally
            {
                held?.Dispose();
            }

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            Assert.IsTrue(result.WriteStarted, "削除に着手した後の失敗。");
            Assert.IsFalse(result.PartiallyApplied, "Addressables は変えていない。");
            Assert.IsTrue(File.Exists(path), "消せなかったファイルは残る。");
            Assert.IsEmpty(saved, "失敗しても、無関係な保存はしない。");

            Assert.IsEmpty(running.Outcome, "Running: 最終結果の前は Outcome が空。");
            Assert.IsTrue(running.WriteStarted);
            var recorded = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Failed, recorded.Outcome, "Running が最終の Failed に置き換わる。");
            Assert.IsTrue(recorded.WriteStarted);
            Assert.IsNotEmpty(recorded.FinishedAtUtc);
            Assert.AreEqual(result.OperationId, recorded.OperationId);
        }

        [Test]
        public void Execute_WhenOnlyTheMetaFileCannotBeDeleted_StillLogsTheDeletedFile_AndIsFailed()
        {
            IgnoreUnlessWindows();
            var folder = UseSnapshotFolderInsideAssets();
            FileStream held = null;
            try
            {
                AddEntry(FakeGuid(1), StubGroup, "A");
                var path = Path.Combine(folder, "AddressTellerSnapshot_MetaLocked.json");
                File.WriteAllText(path, Capture().ToJson());
                File.WriteAllText(path + ".meta", "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\nTextScriptImporter:\n  externalObjects: {}\n");
                var preview = Preview(path);
                AutomationGuard.s_afterWriteStarted = () => held = HoldOpenWithoutDeleteShare(path + ".meta");
                AddressTellerOperationResult result = null;

                LogAssert.Expect(LogType.Error, new Regex(Regex.Escape($"[AddressTeller] {DeleteOp} Failed (operation ")));
                CaptureLogs(() => result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId), out _, out var warnings);

                Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
                Assert.IsFalse(File.Exists(path), "本体は消えた。");
                Assert.IsTrue(File.Exists(path + ".meta"));
                Assert.AreEqual(1, result.Snapshots.Count, "消えた対象は Snapshots に載せる。");
                Assert.AreEqual(Path.GetFileName(path), result.Snapshots[0].FileName);
                Assert.IsTrue(result.Cautions.Any(c => c.Contains(".meta") && c.Contains("RefreshAssetDatabase")), "残った .meta の後始末を案内する。");
                // ファサードは GetFullPath で正規化したパス（Windows では区切りが "\\"）をログに出す。Application.dataPath 由来の "/" 区切りとは文字列が違う。
                var fullPath = Path.GetFullPath(path);
                Assert.AreEqual(1, warnings.Count(w => w.Contains("Deleted snapshot file") && w.Contains(fullPath)), "本体を消したことは、失敗でも Warning に残す。");
            }
            finally
            {
                held?.Dispose();
                CleanUpInsideAssets(folder);
            }
        }

        [Test]
        public void Describe_ListsItAsATwoStepOperationTakingAPath()
        {
            var description = AutomationDescriptionBuilder.Build();

            var described = description.Operations.Single(o => o.Name == DeleteOp);
            Assert.AreEqual(AutomationOperationCatalog.CategoryTwoStep, described.Category);
            CollectionAssert.AreEqual(new[] { "path", "planId", "detailLimit" }, described.Parameters.Select(p => p.Name).ToList());
            StringAssert.Contains("AutoSnapshotProtected", described.Summary);
        }

        // ---------------------------------------------------------------------------------
        // Assets 配下
        // ---------------------------------------------------------------------------------

        [Test]
        public void Execute_InsideAssets_DeletesTheMetaFileToo_WithoutRefreshing_AndPointsToRefreshAssetDatabase()
        {
            var folder = UseSnapshotFolderInsideAssets();
            try
            {
                AddEntry(FakeGuid(1), StubGroup, "A");
                var path = Path.Combine(folder, "AddressTellerSnapshot_Meta.json");
                File.WriteAllText(path, Capture().ToJson());
                File.WriteAllText(path + ".meta", "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\nTextScriptImporter:\n  externalObjects: {}\n");
                var preview = Preview(path);
                Assert.IsTrue(preview.Cautions.Any(c => c.Contains(".meta")), "プレビューで .meta も消えることを伝える。");

                var result = AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
                Assert.IsFalse(File.Exists(path));
                Assert.IsFalse(File.Exists(path + ".meta"), "Assets 配下では .meta も消す。");
                Assert.IsTrue(result.Cautions.Any(c => c.Contains("RefreshAssetDatabase")));
            }
            finally
            {
                CleanUpInsideAssets(folder);
            }
        }

        [Test]
        public void Execute_OutsideAssets_DoesNotTouchAMetaFileNextToIt()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_NoMeta.json");
            File.WriteAllText(path + ".meta", "not ours");
            var preview = Preview(path);
            Assert.IsFalse(preview.Cautions.Any(c => c.Contains(".meta")));

            AddressTellerAutomation.DeleteSnapshot(path, preview.PlanId);

            Assert.IsFalse(File.Exists(path));
            Assert.IsTrue(File.Exists(path + ".meta"), "Assets の外のファイルの隣にある .meta は、AddressTeller のものではない。");
        }

        // ---------------------------------------------------------------------------------
        // 管理ウィンドウの削除（確認ダイアログつき。Auto も消せる）
        // ---------------------------------------------------------------------------------

        private static SnapshotFileInfo InfoOf(string path) => new SnapshotFileInfo { Path = path, FileName = Path.GetFileName(path) };

        [Test]
        public void Window_Delete_WhenTheHumanCancels_KeepsTheFile()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Cancel.json");
            ConfirmAnswer = false;

            var changed = AddressTellerSnapshotManagerWindow.DeleteSnapshot(InfoOf(path));

            Assert.IsFalse(changed);
            Assert.IsTrue(File.Exists(path));
            Assert.AreEqual(1, ConfirmCalls.Count);
            Assert.AreEqual("Delete Snapshot", ConfirmCalls[0].Title);
            StringAssert.Contains("AddressTellerSnapshot_Cancel.json", ConfirmCalls[0].Message);
            Assert.AreEqual("Delete", ConfirmCalls[0].Ok);
            Assert.AreEqual("Cancel", ConfirmCalls[0].Cancel);
        }

        [Test]
        public void Window_Delete_WhenConfirmed_DeletesTheFile_AndLogsOneWarning()
        {
            var path = WriteSnapshot(null, "AddressTellerSnapshot_Confirm.json");
            ConfirmAnswer = true;
            var changed = false;

            CaptureLogs(() => changed = AddressTellerSnapshotManagerWindow.DeleteSnapshot(InfoOf(path)), out _, out var warnings);

            Assert.IsTrue(changed, "一覧を作り直すべき。");
            Assert.IsFalse(File.Exists(path));
            Assert.AreEqual(1, warnings.Count(w => w.Contains("Deleted snapshot file") && w.Contains(path)));
            Assert.AreEqual(1, ConfirmCalls.Count);
            Assert.AreEqual(0, NoticeCalls.Count);
        }

        [Test]
        public void Window_Delete_CanDeleteAnAutoSnapshot_BecauseItIsAHumanAction()
        {
            var path = WriteSnapshot("Auto", "AddressTellerSnapshot_AutoByHuman.json");
            ConfirmAnswer = true;

            var changed = AddressTellerSnapshotManagerWindow.DeleteSnapshot(InfoOf(path));

            Assert.IsTrue(changed);
            Assert.IsFalse(File.Exists(path));
            StringAssert.Contains("automatic snapshot", ConfirmCalls.Single().Message);
            StringAssert.Contains("older snapshot", ConfirmCalls.Single().Message, "最新の Auto を消すと Undo の戻り先が古くなることを伝える。");
        }

        [Test]
        public void Window_Delete_WhenOnlyTheMetaFileCannotBeDeleted_StillLogsTheDeletedFile()
        {
            IgnoreUnlessWindows();
            var folder = UseSnapshotFolderInsideAssets();
            FileStream held = null;
            try
            {
                AddEntry(FakeGuid(1), StubGroup, "A");
                var path = Path.Combine(folder, "AddressTellerSnapshot_WindowMetaLocked.json");
                File.WriteAllText(path, Capture().ToJson());
                File.WriteAllText(path + ".meta", "fileFormatVersion: 2\nguid: " + Guid.NewGuid().ToString("N") + "\nTextScriptImporter:\n  externalObjects: {}\n");
                held = HoldOpenWithoutDeleteShare(path + ".meta");
                ConfirmAnswer = true;
                var changed = false;

                LogAssert.Expect(LogType.Error, new Regex(Regex.Escape("[AddressTeller] Delete Snapshot: Failed to delete the snapshot")));
                CaptureLogs(() => changed = AddressTellerSnapshotManagerWindow.DeleteSnapshot(InfoOf(path)), out _, out var warnings);

                Assert.IsTrue(changed, "ファイル本体は消えたので、一覧は作り直す。");
                Assert.IsFalse(File.Exists(path));
                Assert.AreEqual(1, warnings.Count(w => w.Contains("Deleted snapshot file") && w.Contains(path)));
                Assert.AreEqual(1, NoticeCalls.Count, "失敗は人に知らせる。");
            }
            finally
            {
                held?.Dispose();
                CleanUpInsideAssets(folder);
            }
        }

        [Test]
        public void Window_Delete_OfAClearSnapshot_WarnsAboutTheWayBackInTheConfirmation()
        {
            var path = WriteSnapshot("Clear", "AddressTellerSnapshot_ClearByHuman.json");
            ConfirmAnswer = false;

            AddressTellerSnapshotManagerWindow.DeleteSnapshot(InfoOf(path));

            StringAssert.Contains("Clear snapshot", ConfirmCalls.Single().Message);
            Assert.IsTrue(File.Exists(path));
        }

        [Test]
        public void Window_Delete_OfAFileThatIsAlreadyGone_NotifiesAndAsksForARefresh()
        {
            var path = Path.Combine(SnapshotRoot, "AddressTellerSnapshot_AlreadyGone.json");

            var changed = AddressTellerSnapshotManagerWindow.DeleteSnapshot(InfoOf(path));

            Assert.IsTrue(changed, "一覧にはまだ載っているので、作り直す。");
            Assert.AreEqual(0, ConfirmCalls.Count);
            StringAssert.Contains("no longer exists", NoticeCalls.Single().Message);
        }
    }
}

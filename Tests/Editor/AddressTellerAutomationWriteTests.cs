using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 自動化 API の書き込み系（SaveSnapshot / ApplyAll / UndoLastApply）。プレビューが何も書かないこと、planId の照合
    /// （PlanMismatch と差分要約、再実行の安全）、実行時の実測の差分、実行前スナップショット、結果ファイル（Running と最終結果）、
    /// 保存の範囲、ログ、UI を開かないこと、AutoCreateMissingGroups の計画と実行のそろえ方を確かめる。
    /// Editor の状態・Addressables 設定・ルール・結果ファイルの場所は、読み取り系のテストと同じシームで差し替える。
    /// </summary>
    public class AddressTellerAutomationWriteTests : AddressTellerOperationDialogFixture
    {
        /// <summary>StubFolder 配下のアセットを StubGroup へ、ファイル名をアドレスにして入れるルール。</summary>
        private sealed class StubFolderRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group(StubGroupName)
                    .Where(Match.InFolder(StubFolder))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>StubGroup を所有し、名前が "Match" で始まるアセットだけにアドレスを付けるルール（それ以外の StubGroup のエントリは stale になる）。</summary>
        private sealed class MatchPrefixRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group(StubGroupName)
                    .Where(Match.InFolder(StubFolder).And(ctx => ctx.FileNameWithoutExtension.StartsWith("Match", StringComparison.Ordinal)))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>StubFolder 配下のアセットを、存在しないグループへ入れようとするルール（検証が止める GroupNotFound を出す）。</summary>
        private sealed class MissingGroupRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("NoSuchGroup")
                    .Where(Match.InFolder(StubFolder))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>名前が "Other" で始まるアセットを StubGroup へ入れるルール（別のルールとして、無効化の再現に使う）。</summary>
        private sealed class OtherPrefixRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group(StubGroupName)
                    .Where(Match.InFolder(StubFolder).And(ctx => ctx.FileNameWithoutExtension.StartsWith("Other", StringComparison.Ordinal)))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>存在しない名前の新しいグループへ入れるルール（AutoCreateMissingGroups で作られる）。</summary>
        private sealed class NewGroupRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("AutoCreatedGroup")
                    .Where(Match.InFolder(StubFolder))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        private bool _playing;
        private bool _updating;
        private IReadOnlyList<AddressRuleBase> _rules = Array.Empty<AddressRuleBase>();
        private IReadOnlyList<AddressRuleBase> _allRules;
        private string _resultFilePath;

        private Func<bool> _originalIsPlaying;
        private Func<bool> _originalIsUpdating;
        private Func<UnityEditor.AddressableAssets.Settings.AddressableAssetSettings> _originalGetSettings;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectEnabled;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectAll;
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
            _originalResultFileOverride = LastOperationResultFile.s_pathOverride;
            _originalSaveAssetIfDirty = AutomationAssetSaver.s_saveAssetIfDirty;

            _playing = false;
            _updating = false;
            _rules = Array.Empty<AddressRuleBase>();
            _allRules = null;
            AutomationPlanMemory.Clear();

            _resultFilePath = Path.Combine(Path.GetTempPath(), $"AddressTellerAutomationWriteTests_{Guid.NewGuid():N}.json");

            AutomationGuard.s_isPlaying = () => _playing;
            AutomationGuard.s_isUpdating = () => _updating;
            AutomationGuard.s_getAddressableSettings = () => Settings;
            AutomationGuard.s_collectEnabledRules = () => _rules;
            AutomationGuard.s_collectAllRules = () => _allRules ?? _rules;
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
            LastOperationResultFile.s_pathOverride = _originalResultFileOverride;
            AutomationAssetSaver.s_saveAssetIfDirty = _originalSaveAssetIfDirty;
            AutomationGuard.s_afterWriteStarted = null;
            AutomationPlanMemory.Clear();
            LogAssert.ignoreFailingMessages = false;

            if (_resultFilePath != null && File.Exists(_resultFilePath)) File.Delete(_resultFilePath);
        }

        // ---------------------------------------------------------------------------------
        // ヘルパー
        // ---------------------------------------------------------------------------------

        private string Prefab(string name) => CreatePrefab(name);

        private bool EntryExists(string assetPath) => Settings.FindAssetEntry(GuidOf(assetPath)) != null;

        private static AddressTellerOperationResult ReadResultFile(string path)
            => AddressTellerOperationResult.FromJson(File.ReadAllText(path));

        private AddressTellerOperationResult PreviewApply(bool validateFirst = true)
        {
            var preview = AddressTellerAutomation.ApplyAll(null, validateFirst);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.IsNotEmpty(preview.PlanId);
            return preview;
        }

        // ---------------------------------------------------------------------------------
        // ApplyAll: プレビュー
        // ---------------------------------------------------------------------------------

        [Test]
        public void ApplyAll_WithoutPlanId_PreviewsAndWritesNothing()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            var path = Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;

            var preview = PreviewApply();

            Assert.AreEqual(1, preview.PlannedChanges.AddedCount);
            Assert.IsFalse(preview.WriteStarted);
            Assert.IsFalse(EntryExists(path), "プレビューは Addressables へ書かない。");
            Assert.IsEmpty(FilesIn("Auto"), "プレビューは自動スナップショットも作らない。");
            Assert.IsFalse(File.Exists(_resultFilePath), "プレビュー（planId なし）は結果ファイルを書かない。");
        }

        [Test]
        public void ApplyAll_PreviewOfAnEmptyPlan_IsNoChangesWithoutPlanId()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.ApplyAll();

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, result.Outcome);
            Assert.IsEmpty(result.PlanId);
        }

        [Test]
        public void ApplyAll_ValidateFirstDefaultsToTrue_AndRefusesBlockingProblems()
        {
            _rules = new AddressRuleBase[] { new MissingGroupRule() };
            Prefab("Foo.prefab");

            var preview = AddressTellerAutomation.ApplyAll();

            Assert.AreEqual(AddressTellerOutcomes.Refused, preview.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.ValidationFailed, preview.RefusalReason);
            Assert.IsEmpty(preview.PlanId);
            Assert.IsNotEmpty(preview.Issues);
        }

        [Test]
        public void ApplyAll_ValidateFirstFalse_PreviewsDespiteBlockingProblems()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule(), new MissingGroupRule() };
            Prefab("Foo.prefab");

            var withoutValidation = AddressTellerAutomation.ApplyAll(null, false);
            var withValidation = AddressTellerAutomation.ApplyAll(null, true);

            Assert.AreEqual(AddressTellerOutcomes.Refused, withValidation.Outcome, "同じ状態でも validateFirst=true は止まる。");
            Assert.AreEqual(AddressTellerRefusalReasons.ValidationFailed, withValidation.RefusalReason);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, withoutValidation.Outcome, "validateFirst=false は blocking 問題があってもプレビューする。");
            Assert.IsNotEmpty(withoutValidation.PlanId);
            Assert.IsTrue(withoutValidation.Issues.Any(i => i.Blocking));
        }

        [Test]
        public void ApplyAll_ValidateFirstIsPartOfThePlan_APlanIdFromAnotherValueIsPlanMismatch()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            var path = Prefab("Foo.prefab");
            var previewWithoutValidation = AddressTellerAutomation.ApplyAll(null, false);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, previewWithoutValidation.Outcome);

            var result = AddressTellerAutomation.ApplyAll(previewWithoutValidation.PlanId, true);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(EntryExists(path));
        }

        [Test]
        public void ApplyAll_WithThePreviewedPlanId_AppliesAndReportsTheMeasuredChanges()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            var path = Prefab("Foo.prefab");
            var preview = PreviewApply();

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.AreEqual(preview.PlanId, result.RequestedPlanId);
            Assert.IsTrue(result.WriteStarted);
            Assert.AreEqual(1, result.AppliedChanges.AddedCount);
            Assert.IsTrue(result.PlannedMatchesActual);
            Assert.IsTrue(EntryExists(path));
            Assert.IsNotEmpty(result.OperationId);
        }

        [Test]
        public void ApplyAll_RunningTheSamePlanIdTwice_NeverAppliesTwice()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            Assert.AreEqual(AddressTellerOutcomes.Executed, AddressTellerAutomation.ApplyAll(preview.PlanId).Outcome);

            var second = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, second.Outcome, "適用済みなら、再実行は変更なし。");
            Assert.IsFalse(second.WriteStarted);
            Assert.IsEmpty(second.PlanId, "作り直した Plan がすでに変更なしなら、PlanId は空。");
            Assert.AreEqual(preview.PlanId, second.RequestedPlanId, "結果と要求の対応は RequestedPlanId で取る。");
        }

        [Test]
        public void ApplyAll_WhenTheStateChangedSincePreview_IsPlanMismatchWithADifferenceSummary_AndWritesNothing()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            var added = Prefab("Bar.prefab");

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.AreEqual(preview.PlanId, result.PlanMismatch.PreviousPlanId);
            Assert.AreNotEqual(preview.PlanId, result.PlanMismatch.CurrentPlanId);
            Assert.IsTrue(result.PlanMismatch.PreviousPlanAvailable, "同じドメインでプレビューした Plan は覚えている。");
            Assert.AreEqual(1, result.PlanMismatch.AppearedCount, "新しく増えた変更");
            Assert.IsFalse(result.WriteStarted);
            Assert.IsFalse(EntryExists(added));
            Assert.IsEmpty(FilesIn("Auto"));
        }

        [Test]
        public void ApplyAll_PlanMismatchWithoutARememberedPreview_SaysThePreviousPlanIsUnknown()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");

            var result = AddressTellerAutomation.ApplyAll("deadbeef");

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(result.PlanMismatch.PreviousPlanAvailable);
            Assert.IsNotEmpty(result.PlanId, "新しい Plan を返す。");
        }

        [Test]
        public void ApplyAll_ChangingTheCleanupSettingAfterPreview_IsPlanMismatch()
        {
            // StubGroup に、ルールが一致しない既存アセットのエントリ（stale）を置く。Cleanup が OFF なら残り、ON なら削除予定になる。
            _rules = new AddressRuleBase[] { new MatchPrefixRule() };
            Prefab("Match1.prefab");
            AddEntry(GuidOf(Prefab("Stale.prefab")), StubGroup, "Stale");
            AddressTellerSettings.CleanupStaleEntries = false;
            var preview = PreviewApply();

            AddressTellerSettings.CleanupStaleEntries = true;
            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
        }

        [Test]
        public void ApplyAll_RefusalsAtExecution_UseTheCommonReasons_AndDoNotWriteTheResultFile()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();

            _playing = true;
            var playMode = AddressTellerAutomation.ApplyAll(preview.PlanId);
            _playing = false;
            _updating = true;
            var updating = AddressTellerAutomation.ApplyAll(preview.PlanId);
            _updating = false;

            Assert.AreEqual(AddressTellerRefusalReasons.PlayMode, playMode.RefusalReason);
            Assert.AreEqual(AddressTellerOutcomes.Refused, updating.Outcome);
            Assert.IsFalse(File.Exists(_resultFilePath), "ガードが止めた拒否は結果ファイルを書かない（実行中の Running を上書きしない）。");
        }

        [Test]
        public void ApplyAll_WithAConfigureFailure_IsRefusedAndNothingIsWritten()
        {
            _rules = new AddressRuleBase[] { new ThrowingConfigureRule() };
            Prefab("Foo.prefab");
            LogAssert.ignoreFailingMessages = true;

            var result = AddressTellerAutomation.ApplyAll();

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.RuleConfigureFailed, result.RefusalReason);
        }

        [Test]
        public void ApplyAll_WhenTheOperationThrows_ReturnsFailed_AndRecordsItInTheResultFile()
        {
            Prefab("Foo.prefab");
            AutomationGuard.s_collectEnabledRules = () => throw new InvalidOperationException("collect failed");
            LogAssert.ignoreFailingMessages = true;

            var result = AddressTellerAutomation.ApplyAll("some-plan-id");

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            StringAssert.Contains("collect failed", result.Message);
            Assert.IsTrue(File.Exists(_resultFilePath));
            Assert.AreEqual(AddressTellerOutcomes.Failed, ReadResultFile(_resultFilePath).Outcome);
        }

        [Test]
        public void ApplyAll_ReentrantCall_IsRefused_WithoutTouchingTheResultFile()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            AddressTellerOperationResult inner = null;
            AutomationGuard.s_collectEnabledRules = () =>
            {
                inner = AddressTellerAutomation.ApplyAll("x");
                return _rules;
            };

            AddressTellerAutomation.ApplyAll();

            Assert.AreEqual(AddressTellerRefusalReasons.Reentrant, inner.RefusalReason);
            Assert.IsFalse(File.Exists(_resultFilePath));
        }

        // ---------------------------------------------------------------------------------
        // ApplyAll: 実行前スナップショット・結果ファイル・保存・ログ・UI
        // ---------------------------------------------------------------------------------

        [Test]
        public void ApplyAll_WithAutoSnapshotOn_SavesATaggedSnapshotBeforeWriting_AndReturnsItsPath()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = PreviewApply();

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsTrue(File.Exists(result.PreExecutionSnapshotPath));
            Assert.AreEqual(1, FilesIn("Auto").Length);
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(result.PreExecutionSnapshotPath, out var snapshot, out _));
            Assert.AreEqual("AddressTellerAutomation.ApplyAll", snapshot.Comment);
        }

        [Test]
        public void ApplyAll_WithAutoSnapshotOff_TakesNoSnapshot()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = false;
            var preview = PreviewApply();

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsEmpty(result.PreExecutionSnapshotPath);
            Assert.IsEmpty(FilesIn("Auto"));
        }

        [Test]
        public void ApplyAll_WhenTheSnapshotCannotBeSaved_IsRefusedWithSnapshotSaveFailed_AndWritesNothing()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            var path = Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = PreviewApply();

            // Auto フォルダの場所をファイルで塞ぎ、保存を失敗させる。
            File.WriteAllText(Path.Combine(SnapshotRoot, "Auto"), "blocker");
            LogAssert.ignoreFailingMessages = true;

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.SnapshotSaveFailed, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
            Assert.IsFalse(EntryExists(path));
        }

        [Test]
        public void ApplyAll_Execution_WritesTheFinalResultToTheLastResultFile_AndGetLastResultJsonReturnsIt()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            var onDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Executed, onDisk.Outcome, "Running ではなく最終結果で上書きされている。");
            Assert.AreEqual(result.OperationId, onDisk.OperationId);
            Assert.IsNotEmpty(onDisk.FinishedAtUtc);
            StringAssert.Contains(result.OperationId, AddressTellerAutomation.GetLastResultJson());
        }

        [Test]
        public void ApplyAll_RunningResultIsWrittenAfterTheSnapshotAndBeforeTheWrites()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            var path = Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = PreviewApply();

            // 書き込みの直前（保存済みのスナップショットの後）に、最初の保存の呼び出しが来るまで待てないため、
            // 結果ファイルの途中状態は、実行中に呼ばれる Addressables への書き込みの代わりにルールの評価で観測する。
            string runningJson = null;
            var snapshotFilesAtRunning = -1;
            var entryExistedAtRunning = true;
            AutomationGuard.s_collectEnabledRules = () =>
            {
                // Plan を作り直す段階（書き込みの前）では、まだ Running はない。
                Assert.IsFalse(File.Exists(_resultFilePath));
                return _rules;
            };
            AutomationAssetSaver.s_saveAssetIfDirty = _ =>
            {
                // 保存は書き込みの後。ここでは Running が最終結果で上書きされる前なので読める。
                runningJson = File.Exists(_resultFilePath) ? File.ReadAllText(_resultFilePath) : null;
                snapshotFilesAtRunning = FilesIn("Auto").Length;
                entryExistedAtRunning = EntryExists(path);
            };

            AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.IsNotNull(runningJson, "保存の時点で結果ファイルがある。");
            var running = AddressTellerOperationResult.FromJson(runningJson);
            Assert.IsEmpty(running.Outcome, "Running は Outcome が空");
            Assert.IsEmpty(running.FinishedAtUtc);
            Assert.IsTrue(running.WriteStarted);
            Assert.AreEqual(preview.PlanId, running.PlanId);
            Assert.AreEqual(1, snapshotFilesAtRunning, "Running の時点で実行前スナップショットは保存済み。");
            Assert.IsTrue(entryExistedAtRunning, "Running の後で書き込みが行われた。");
            Assert.IsNotEmpty(running.PreExecutionSnapshotPath);
        }

        [Test]
        public void ApplyAll_NoChangesAndPlanMismatchAndPreview_DoNotLeaveARunningResult()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            // プレビュー（NoChanges）と読み取りは結果ファイルを書かない。
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, AddressTellerAutomation.ApplyAll().Outcome);
            Assert.IsFalse(File.Exists(_resultFilePath));

            // planId ありの NoChanges は最終結果だけを書く。
            var noChanges = AddressTellerAutomation.ApplyAll("stale");
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, noChanges.Outcome);
            var onDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, onDisk.Outcome);
            Assert.IsNotEmpty(onDisk.FinishedAtUtc);

            // 実際の PlanMismatch も最終結果だけ（Running ではない）。
            File.Delete(_resultFilePath);
            Prefab("Foo.prefab");
            var mismatch = AddressTellerAutomation.ApplyAll("stale");
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, mismatch.RefusalReason);
            var mismatchOnDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Refused, mismatchOnDisk.Outcome, "Running（Outcome が空）ではなく最終結果");
            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, mismatchOnDisk.RefusalReason);
            Assert.IsFalse(mismatchOnDisk.WriteStarted);
            Assert.IsNotEmpty(mismatchOnDisk.FinishedAtUtc);
        }

        [Test]
        public void ApplyAll_ASavingFailureDoesNotChangeTheResult_ButIsReportedInCautions()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            AutomationAssetSaver.s_saveAssetIfDirty = _ => throw new IOException("disk full");

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("disk full")));
        }

        [Test]
        public void ApplyAll_SavesOnlyTheSettingsAndTheGroupsItChanged()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            var saved = new List<UnityEngine.Object>();
            AutomationAssetSaver.s_saveAssetIfDirty = saved.Add;

            AddressTellerAutomation.ApplyAll(preview.PlanId);

            CollectionAssert.AreEquivalent(new UnityEngine.Object[] { Settings, StubGroup }, saved,
                "Addressables の設定と、変えたグループだけを保存する（無関係なアセット・変えていないグループは保存しない）。");
        }

        [Test]
        public void ApplyAll_DoesNotSaveAnUnrelatedDirtyAsset()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var unrelated = new AnimationClip();
            try
            {
                AssetDatabase.CreateAsset(unrelated, StubFolder + "/Unrelated.anim");
                EditorUtility.SetDirty(unrelated);
                var preview = PreviewApply();

                AddressTellerAutomation.ApplyAll(preview.PlanId);

                Assert.IsTrue(EditorUtility.IsDirty(unrelated), "SaveAssets を呼ばないので、無関係な未保存のアセットは未保存のまま。");
            }
            finally
            {
                AssetDatabase.DeleteAsset(StubFolder + "/Unrelated.anim");
            }
        }

        [Test]
        public void ApplyAll_LogsOneSummaryLine_AndOneWarningPerRemovedEntry()
        {
            _rules = new AddressRuleBase[] { new MatchPrefixRule() };
            Prefab("Match1.prefab");
            AddEntry(GuidOf(Prefab("Stale.prefab")), StubGroup, "Stale");
            AddressTellerSettings.CleanupStaleEntries = true;
            var preview = PreviewApply();

            var warnings = new List<string>();
            var logs = new List<string>();
            Application.LogCallback capture = (message, _, type) =>
            {
                if (type == LogType.Warning) warnings.Add(message);
                else if (type == LogType.Log) logs.Add(message);
            };
            Application.logMessageReceived += capture;
            AddressTellerOperationResult result;
            try
            {
                result = AddressTellerAutomation.ApplyAll(preview.PlanId);
            }
            finally
            {
                Application.logMessageReceived -= capture;
            }

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.AreEqual(1, result.AppliedChanges.RemovedCount);
            Assert.AreEqual(1, warnings.Count(w => w.Contains("Removing stale entry")), "削除の Warning は書き込みを行う既存の層が 1 件につき 1 回だけ出す。");
            Assert.AreEqual(0, warnings.Count(w => w.Contains("removed an Addressables entry")), "ファサード側では二重に出さない。");
            Assert.AreEqual(1, logs.Count(l => l.Contains("[AddressTeller] ApplyAll Executed (operation ")));
        }

        [Test]
        public void ApplyAll_OpensNoDialogOrWindow()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var windowsBefore = Resources.FindObjectsOfTypeAll<EditorWindow>().Length;
            var preview = PreviewApply();

            AddressTellerAutomation.ApplyAll(preview.PlanId);

            AssertNoDialogs();
            Assert.AreEqual(windowsBefore, Resources.FindObjectsOfTypeAll<EditorWindow>().Length);
        }

        // ---------------------------------------------------------------------------------
        // 書き込み可能なグループが 0 件: プレビューも実行も断り、何も書かない
        // ---------------------------------------------------------------------------------

        [Test]
        public void ApplyAll_WithNoWritableGroup_RefusesThePreview_AndWritesNothing()
        {
            foreach (var group in Settings.groups.ToList()) Settings.RemoveGroup(group);
            AddressTellerSettings.AutoCreateMissingGroups = true;
            _rules = new AddressRuleBase[] { new NewGroupRule() };
            var path = Prefab("Foo.prefab");

            var preview = AddressTellerAutomation.ApplyAll();

            Assert.AreEqual(AddressTellerOutcomes.Refused, preview.Outcome, preview.Message);
            Assert.AreEqual(AddressTellerRefusalReasons.AddressablesNotConfigured, preview.RefusalReason);
            StringAssert.Contains("writable group", preview.Message);
            Assert.AreEqual(0, Settings.groups.Count, "グループを作らない。");
            Assert.IsFalse(EntryExists(path));
        }

        [Test]
        public void ApplyAll_WhenTheLastWritableGroupIsGoneBeforeExecution_RefusesTheExecution_AndWritesNothing()
        {
            AddressTellerSettings.AutoCreateMissingGroups = true;
            _rules = new AddressRuleBase[] { new NewGroupRule() };
            var path = Prefab("Foo.prefab");
            var preview = PreviewApply(validateFirst: false);

            // プレビューの後で、書き込み可能なグループが無くなる。2 段階の実行でも前提を確かめ直す。
            foreach (var group in Settings.groups.ToList()) Settings.RemoveGroup(group);
            var result = AddressTellerAutomation.ApplyAll(preview.PlanId, validateFirst: false);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, result.Message);
            Assert.AreEqual(AddressTellerRefusalReasons.AddressablesNotConfigured, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
            Assert.AreEqual(0, Settings.groups.Count, "グループを作らない。");
            Assert.IsFalse(EntryExists(path));
        }

        // ---------------------------------------------------------------------------------
        // UndoLastApply
        // ---------------------------------------------------------------------------------

        private string BuildUndoScenario()
        {
            _rules = new AddressRuleBase[] { new OwnStubGroupRule() };
            var changed = GuidOf(Prefab("Changed.prefab"));
            AddEntry(changed, StubGroup, "Changed", "keep");
            var auto = WriteAutoSnapshotFile(Capture());
            Settings.FindAssetEntry(changed).SetAddress("Changed2");
            AddEntry(GuidOf(Prefab("AddedOwned.prefab")), StubGroup, "AddedOwned");
            return auto;
        }

        [Test]
        public void UndoLastApply_WithoutPlanId_PreviewsTheTargetAndWritesNothing()
        {
            var auto = BuildUndoScenario();

            var preview = AddressTellerAutomation.UndoLastApply();

            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);
            Assert.IsNotEmpty(preview.PlanId);
            Assert.AreEqual(auto, preview.Snapshots.Single().Path);
            Assert.IsTrue(preview.Cautions.Any(c => c.Contains("SaveSnapshot")), "戻した後に戻す先が無いことを、注意として添える。");
            Assert.IsNotNull(Settings.groups.SelectMany(g => g.entries).FirstOrDefault(e => e.address == "Changed2"), "プレビューは戻さない。");
            Assert.IsFalse(File.Exists(_resultFilePath));
        }

        [Test]
        public void UndoLastApply_WithTheAutoSnapshotSettingOff_WarnsThatTheTargetMayBeOlder()
        {
            BuildUndoScenario();
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = false;

            var preview = AddressTellerAutomation.UndoLastApply();

            Assert.IsTrue(preview.Cautions.Any(c => c.Contains("AutoSnapshotBeforeApplyAll is off")));
        }

        [Test]
        public void UndoLastApply_WithThePreviewedPlanId_RestoresTheSnapshot()
        {
            BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();

            var result = AddressTellerAutomation.UndoLastApply(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsTrue(result.WriteStarted);
            Assert.IsTrue(result.AppliedChanges.ChangedCount + result.AppliedChanges.RemovedCount >= 2);
            Assert.IsNull(Settings.groups.SelectMany(g => g.entries).FirstOrDefault(e => e.address == "Changed2"));
            Assert.AreEqual(AddressTellerOutcomes.Executed, ReadResultFile(_resultFilePath).Outcome);
        }

        [Test]
        public void UndoLastApply_WhenTheStateChangedSincePreview_IsPlanMismatch()
        {
            BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();
            AddEntry(GuidOf(Prefab("Late.prefab")), StubGroup, "Late");

            var result = AddressTellerAutomation.UndoLastApply(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
        }

        [Test]
        public void ApplyAll_WhenTheSettingsFileIsBroken_IsRefused_WithoutTouchingTheResultFile()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            BreakSettingsFile();

            var previewAgain = AddressTellerAutomation.ApplyAll();
            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, previewAgain.RefusalReason);
            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
            Assert.IsFalse(File.Exists(_resultFilePath), "ガードが止めた拒否は結果ファイルを書かない。");
        }

        [Test]
        public void UndoLastApply_WhenTheSettingsFileIsBroken_IsRefused_WithoutTouchingTheResultFile()
        {
            BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();
            BreakSettingsFile();

            var previewAgain = AddressTellerAutomation.UndoLastApply();
            var result = AddressTellerAutomation.UndoLastApply(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, previewAgain.RefusalReason);
            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
            Assert.IsFalse(File.Exists(_resultFilePath), "ガードが止めた拒否は結果ファイルを書かない。");
        }

        [Test]
        public void SaveSnapshot_WhenTheSettingsFileIsBroken_IsRefused_AndSavesNoFile()
        {
            AddEntry(GuidOf(Prefab("Foo.prefab")), StubGroup, "Foo");
            BreakSettingsFile();

            var result = AddressTellerAutomation.SaveSnapshot();

            Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason);
            Assert.IsEmpty(Directory.GetFiles(SnapshotRoot, "*.json"), "拒否したときはスナップショットのファイルを作らない。");
            Assert.IsFalse(File.Exists(_resultFilePath));
        }

        [Test]
        public void SaveSnapshot_Executed_HasAnEmptyPlanId()
        {
            AddEntry(GuidOf(Prefab("Foo.prefab")), StubGroup, "Foo");

            var result = AddressTellerAutomation.SaveSnapshot();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsEmpty(result.PlanId, "SaveSnapshot は planId を取らず、確認するプランが無いので PlanId は空。");
            Assert.IsEmpty(result.RequestedPlanId);
        }

        private static void BreakSettingsFile()
        {
            File.WriteAllText(AddressTellerSettingsAsset.AbsoluteFilePath, "not a settings file");
            AddressTellerSettingsAsset.ResetInMemoryState();
        }

        [Test]
        public void UndoLastApply_WithoutAnAutoSnapshot_IsRefusedWithNoUndoTarget()
        {
            _rules = new AddressRuleBase[] { new OwnStubGroupRule() };

            var result = AddressTellerAutomation.UndoLastApply();

            Assert.AreEqual(AddressTellerRefusalReasons.NoUndoTarget, result.RefusalReason);
        }

        [Test]
        public void UndoLastApply_WithAConfigureFailure_IsRefusedWithRuleConfigureFailed()
        {
            BuildUndoScenario();
            _allRules = new AddressRuleBase[] { new ThrowingConfigureRule() };
            LogAssert.ignoreFailingMessages = true;

            var result = AddressTellerAutomation.UndoLastApply();

            Assert.AreEqual(AddressTellerRefusalReasons.RuleConfigureFailed, result.RefusalReason);
        }

        // ---------------------------------------------------------------------------------
        // SaveSnapshot
        // ---------------------------------------------------------------------------------

        [Test]
        public void SaveSnapshot_SavesAManualSnapshot_WithoutWritingAddressablesOrTheResultFile()
        {
            var guid = GuidOf(Prefab("Foo.prefab"));
            AddEntry(guid, StubGroup, "Foo");

            var result = AddressTellerAutomation.SaveSnapshot();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            Assert.IsFalse(result.WriteStarted, "Addressables は変えない。");
            Assert.AreEqual(1, result.Snapshots.Count);
            Assert.IsTrue(File.Exists(result.Snapshots[0].Path));
            Assert.IsFalse(File.Exists(_resultFilePath));
            Assert.IsEmpty(FilesIn("Auto"), "手動のスナップショットは Auto へ入れない。");
        }

        [Test]
        public void SaveSnapshot_RefusesWhenAnAssetIsInTwoGroups()
        {
            var guid = GuidOf(Prefab("Foo.prefab"));
            AddEntry(guid, StubGroup, "Foo");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, guid, "Foo2");

            var result = AddressTellerAutomation.SaveSnapshot();

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.DuplicateAssetEntry, result.RefusalReason);
        }

        [Test]
        public void SaveSnapshot_NotifiesAnOpenSnapshotManagerWindow()
        {
            var raised = 0;
            Action handler = () => raised++;
            SnapshotFilesChanged.Raised += handler;
            try
            {
                AddEntry(GuidOf(Prefab("Foo.prefab")), StubGroup, "Foo");
                AddressTellerAutomation.SaveSnapshot();
            }
            finally
            {
                SnapshotFilesChanged.Raised -= handler;
            }

            Assert.AreEqual(1, raised);
        }

        [Test]
        public void SaveSnapshot_InPlayMode_IsRefused()
        {
            _playing = true;

            var result = AddressTellerAutomation.SaveSnapshot();

            Assert.AreEqual(AddressTellerRefusalReasons.PlayMode, result.RefusalReason);
        }

        // ---------------------------------------------------------------------------------
        // レビュー反映: 空の差分・Assets 配下・書き込み中の例外・PlanMismatch の各経路など
        // ---------------------------------------------------------------------------------

        [Test]
        public void ApplyAll_PreviewedWithAnEmptyDifference_ExecutesAsNoChanges_EveryTime_AndTakesNoSnapshot()
        {
            // グループが無いので何も追加されない（差分 0 件）が、止まる種類の問題が残るので、validateFirst=false のプレビューは Previewed になる。
            _rules = new AddressRuleBase[] { new MissingGroupRule() };
            Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = AddressTellerAutomation.ApplyAll(null, false);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, "前提: 差分が空でも issue があれば Previewed。");
            Assert.AreEqual(0, preview.PlannedChanges.AddedCount + preview.PlannedChanges.RemovedCount + preview.PlannedChanges.ChangedCount);
            Assert.IsTrue(preview.Details.UndoAvailable, "前提: プレビューは「実行したら戻せる」と言う。");

            var first = AddressTellerAutomation.ApplyAll(preview.PlanId, false);
            var second = AddressTellerAutomation.ApplyAll(preview.PlanId, false);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, first.Outcome);
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, second.Outcome);
            Assert.IsFalse(first.WriteStarted);
            Assert.IsFalse(first.Details.UndoAvailable, "実行していないので、戻せる状態が残ったように読める値を引き継がない。");
            Assert.IsFalse(second.Details.UndoAvailable);
            Assert.AreEqual(preview.PlanId, first.PlanId, "照合を通った Plan の NoChanges は、その PlanId を持つ。");
            Assert.AreEqual(preview.PlanId, first.RequestedPlanId);
            Assert.IsNotEmpty(first.Issues, "Issues は付けたまま。");
            Assert.IsEmpty(FilesIn("Auto"), "実行前スナップショットを消費しない。");
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, ReadResultFile(_resultFilePath).Outcome);
        }

        [Test]
        public void ApplyAll_PreviewedBecauseOfAWritableDuplicateAddress_ExecutesAsNoChanges_WithValidateFirstOn()
        {
            // ルールが書くエントリ（すでにルールどおりで、差分は 0 件）と、所有外のグループの別アセットが、同じアドレスを持つ。
            // 重複の片方をこのランで書くので HasWritableDuplicate が true になり、DuplicateAddress（止めない種類）が残る。
            _rules = new AddressRuleBase[] { new MatchPrefixRule() };
            AddEntry(GuidOf(Prefab("Match1.prefab")), StubGroup, "Match1");
            AddEntry(GuidOf(Prefab("Unowned.prefab")), OtherGroup, "Match1");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = AddressTellerAutomation.ApplyAll();
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, "前提: validateFirst の既定（true）でも、止まらない問題だけなら Previewed。");
            Assert.IsTrue(preview.Issues.Any(i => i.Status == nameof(ValidationStatus.DuplicateAddress)));
            Assert.AreEqual(0, preview.PlannedChanges.AddedCount + preview.PlannedChanges.RemovedCount + preview.PlannedChanges.ChangedCount);

            var first = AddressTellerAutomation.ApplyAll(preview.PlanId);
            var second = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, first.Outcome);
            Assert.AreEqual(AddressTellerOutcomes.NoChanges, second.Outcome);
            Assert.IsFalse(first.WriteStarted);
            Assert.IsEmpty(FilesIn("Auto"), "実行前スナップショットを取らない。");
        }

        [Test]
        public void ApplyAll_PostprocessorIsHeldOffOnlyWhileAnExecutingCallRuns()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var observed = new List<bool>();
            AutomationGuard.s_collectEnabledRules = () =>
            {
                observed.Add(AutomationGuard.IsWriting);
                return _rules;
            };

            var preview = PreviewApply();
            AddressTellerAutomation.ApplyAll(preview.PlanId);

            CollectionAssert.AreEqual(new[] { false, true }, observed, "プレビューでは立てず、実行呼び出しの間だけ立てる。");
            Assert.IsFalse(AutomationGuard.IsWriting, "終わったら外れる。");
        }

        [Test]
        public void RefreshAssetDatabase_DoesNotHoldOffThePostprocessor()
        {
            var observed = true;
            var original = AutomationGuard.s_refresh;
            AutomationGuard.s_refresh = () => observed = AutomationGuard.IsWriting;
            try
            {
                AddressTellerAutomation.RefreshAssetDatabase();
            }
            finally
            {
                AutomationGuard.s_refresh = original;
            }

            Assert.IsFalse(observed, "取り込みで Auto-apply が動く前提の操作なので、Postprocessor は止めない。");
        }

        private string UseSnapshotFolderInsideAssets()
        {
            var folder = Path.Combine(Application.dataPath, "_AddressTellerTestTemp", "WriteTestsSnapshots_" + Guid.NewGuid().ToString("N"));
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

        [Test]
        public void SaveSnapshot_InsideAssets_DoesNotRefreshTheAssetDatabase_AndPointsToRefreshAssetDatabase()
        {
            AddEntry(GuidOf(Prefab("Foo.prefab")), StubGroup, "Foo");
            var folder = UseSnapshotFolderInsideAssets();
            try
            {
                var result = AddressTellerAutomation.SaveSnapshot();

                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
                var path = result.Snapshots.Single().Path;
                Assert.IsTrue(File.Exists(path));
                var assetPath = "Assets" + path.Substring(Application.dataPath.Length).Replace('\\', '/');
                Assert.IsEmpty(AssetDatabase.AssetPathToGUID(assetPath), "Refresh を呼ばないので、まだ取り込まれていない。");
                Assert.IsTrue(result.Cautions.Any(c => c.Contains("RefreshAssetDatabase")));
            }
            finally
            {
                CleanUpInsideAssets(folder);
            }
        }

        [Test]
        public void ApplyAll_InsideAssets_AutoSnapshotIsNotImported_AndACautionPointsToRefreshAssetDatabase()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var folder = UseSnapshotFolderInsideAssets();
            try
            {
                var preview = PreviewApply();

                var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
                var assetPath = "Assets" + result.PreExecutionSnapshotPath.Substring(Application.dataPath.Length).Replace('\\', '/');
                Assert.IsEmpty(AssetDatabase.AssetPathToGUID(assetPath));
                Assert.IsTrue(result.Cautions.Any(c => c.Contains("RefreshAssetDatabase")));
            }
            finally
            {
                CleanUpInsideAssets(folder);
            }
        }

        [Test]
        public void ApplyAll_WhenAnExceptionOccursAfterWritingStarted_ReplacesTheRunningFileWithAFailedResult()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var partialGuid = GuidOf(Prefab("Partial.prefab"));
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = PreviewApply();

            AddressTellerOperationResult runningSeen = null;
            AutomationGuard.s_afterWriteStarted = () =>
            {
                runningSeen = ReadResultFile(_resultFilePath);
                // 途中まで書いてから落ちた状態を再現する。
                AddEntry(partialGuid, StubGroup, "Partial");
                throw new InvalidOperationException("write failed midway");
            };
            LogAssert.ignoreFailingMessages = true;

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.IsNotNull(runningSeen);
            Assert.IsEmpty(runningSeen.Outcome, "着手の記録は Running（Outcome が空）");
            Assert.IsTrue(runningSeen.WriteStarted);
            Assert.IsNotEmpty(runningSeen.PreExecutionSnapshotPath, "実行前スナップショットの保存後に書かれる。");

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            StringAssert.Contains("write failed midway", result.Message);
            Assert.IsTrue(result.WriteStarted);
            Assert.IsTrue(result.PartiallyApplied, "実測の差分が空でない。");
            Assert.AreEqual(1, result.AppliedChanges.AddedCount);
            Assert.AreEqual(runningSeen.PreExecutionSnapshotPath, result.PreExecutionSnapshotPath);

            var onDisk = ReadResultFile(_resultFilePath);
            Assert.AreEqual(AddressTellerOutcomes.Failed, onDisk.Outcome, "Running が Failed で上書きされている。");
            Assert.IsTrue(onDisk.WriteStarted);
            Assert.IsTrue(onDisk.PartiallyApplied);
            Assert.AreEqual(runningSeen.PreExecutionSnapshotPath, onDisk.PreExecutionSnapshotPath);
            Assert.AreEqual(1, onDisk.AppliedChanges.AddedCount);
            Assert.IsNotEmpty(onDisk.FinishedAtUtc);
        }

        [Test]
        public void ApplyAll_WhenAnExceptionOccursAfterWritingStartedButNothingWasWritten_IsNotPartiallyApplied()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            AutomationGuard.s_afterWriteStarted = () => throw new InvalidOperationException("failed before the first write");
            LogAssert.ignoreFailingMessages = true;

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            Assert.IsTrue(result.WriteStarted);
            Assert.IsFalse(result.PartiallyApplied, "実測の差分が空なら部分適用ではない。");
            Assert.AreEqual(0, result.AppliedChanges.AddedCount);
        }

        [Test]
        public void ApplyAll_ChangingAutoSnapshotAfterPreview_IsPlanMismatch()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            var path = Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = PreviewApply();

            AddressTellerSettings.AutoSnapshotBeforeApplyAll = false;
            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason, "実行前スナップショットを取るかは計画の一部。");
            Assert.IsFalse(EntryExists(path));
        }

        [Test]
        public void ApplyAll_DisablingARuleAfterPreview_IsPlanMismatch_WithTheDisappearedChange()
        {
            _rules = new AddressRuleBase[] { new MatchPrefixRule(), new OtherPrefixRule() };
            Prefab("Match1.prefab");
            Prefab("Other1.prefab");
            var preview = PreviewApply();
            Assert.AreEqual(2, preview.PlannedChanges.AddedCount);

            _rules = new AddressRuleBase[] { new MatchPrefixRule() };
            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.AreEqual(1, result.PlanMismatch.DisappearedCount);
            Assert.IsFalse(result.WriteStarted);
        }

        [Test]
        public void ApplyAll_PlanMismatchRemembersTheNewPlan_ForTheNextDifferenceSummary()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            Prefab("Bar.prefab");
            var firstMismatch = AddressTellerAutomation.ApplyAll(preview.PlanId);
            Prefab("Baz.prefab");

            var secondMismatch = AddressTellerAutomation.ApplyAll(firstMismatch.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, secondMismatch.RefusalReason);
            Assert.IsTrue(secondMismatch.PlanMismatch.PreviousPlanAvailable, "返した新しい Plan も覚えている。");
            Assert.AreEqual(1, secondMismatch.PlanMismatch.AppearedCount);
        }

        [Test]
        public void ApplyAll_AutoCreatedGroup_IsSavedWithTheSettings()
        {
            AddressTellerSettings.AutoCreateMissingGroups = true;
            // 作るグループはデフォルトグループのスキーマを複製する。スキーマを持つデフォルトグループを用意して、複製されたスキーマの保存を確かめる。
            Settings.CreateGroup("SchemaSource", true, false, false, null, typeof(UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema));
            _rules = new AddressRuleBase[] { new NewGroupRule() };
            Prefab("Foo.prefab");
            var preview = PreviewApply();
            var saved = new List<UnityEngine.Object>();
            AutomationAssetSaver.s_saveAssetIfDirty = saved.Add;

            var result = AddressTellerAutomation.ApplyAll(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, result.Message);
            var created = Settings.FindGroup("AutoCreatedGroup");
            Assert.IsNotNull(created);
            CollectionAssert.Contains(saved, created, "作ったグループも保存の対象。");
            Assert.IsNotEmpty(created.Schemas, "前提: デフォルトグループのスキーマが複製されている（空だと下のループが何も確かめない）。");
            foreach (var schema in created.Schemas)
                CollectionAssert.Contains(saved, schema, "グループのスキーマは別の .asset なので、グループと一緒に保存する。");
            CollectionAssert.Contains(saved, Settings);
        }

        [Test]
        public void ApplyAll_SnapshotSave_NotifiesAnOpenSnapshotManagerWindow()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var preview = PreviewApply();
            var raised = 0;
            Action handler = () => raised++;
            SnapshotFilesChanged.Raised += handler;
            try
            {
                AddressTellerAutomation.ApplyAll(preview.PlanId);
            }
            finally
            {
                SnapshotFilesChanged.Raised -= handler;
            }

            Assert.AreEqual(1, raised);
        }

        [Test]
        public void ApplyAll_NoSnapshotWasSaved_DoesNotNotify()
        {
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            Prefab("Foo.prefab");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = false;
            var preview = PreviewApply();
            var raised = 0;
            Action handler = () => raised++;
            SnapshotFilesChanged.Raised += handler;
            try
            {
                AddressTellerAutomation.ApplyAll(preview.PlanId);
            }
            finally
            {
                SnapshotFilesChanged.Raised -= handler;
            }

            Assert.AreEqual(0, raised);
        }

        [Test]
        public void UndoLastApply_AndSaveSnapshot_OpenNoDialogOrWindow()
        {
            BuildUndoScenario();
            var windowsBefore = Resources.FindObjectsOfTypeAll<EditorWindow>().Length;

            var preview = AddressTellerAutomation.UndoLastApply();
            AddressTellerAutomation.UndoLastApply(preview.PlanId);
            AddressTellerAutomation.SaveSnapshot();

            AssertNoDialogs();
            Assert.AreEqual(windowsBefore, Resources.FindObjectsOfTypeAll<EditorWindow>().Length);
        }

        [Test]
        public void UndoLastApply_RunningTheSamePlanIdTwice_NeverRestoresTwice()
        {
            BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();
            Assert.AreEqual(AddressTellerOutcomes.Executed, AddressTellerAutomation.UndoLastApply(preview.PlanId).Outcome);
            var addedAfterFirst = Settings.groups.SelectMany(g => g.entries).Select(e => e.address).OrderBy(a => a, StringComparer.Ordinal).ToList();

            var second = AddressTellerAutomation.UndoLastApply(preview.PlanId);

            Assert.AreEqual(AddressTellerOutcomes.NoChanges, second.Outcome, "戻し済みなら、再実行は変更なし。");
            Assert.IsFalse(second.WriteStarted);
            CollectionAssert.AreEqual(addedAfterFirst, Settings.groups.SelectMany(g => g.entries).Select(e => e.address).OrderBy(a => a, StringComparer.Ordinal).ToList());
        }

        [Test]
        public void UndoLastApply_RewritingTheInputSnapshotAfterPreview_IsPlanMismatch()
        {
            var auto = BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();

            // 同じパスのまま、中身（戻す先の状態）を書き換える。
            Assert.IsTrue(AddressTellerSnapshotService.LoadFromFile(auto, out var snapshot, out _));
            snapshot.Entries[0].Address = "RewrittenAddress";
            File.WriteAllText(auto, snapshot.ToJson());

            var result = AddressTellerAutomation.UndoLastApply(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason);
            Assert.IsFalse(result.WriteStarted);
        }

        [Test]
        public void UndoLastApply_ANewerAutoSnapshotAfterPreview_IsPlanMismatch()
        {
            BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();

            var newer = Capture();
            newer.Entries[0].Address = "NewerSnapshotAddress";
            var newerPath = WriteAutoSnapshotFile(newer);
            File.SetLastWriteTimeUtc(newerPath, DateTime.UtcNow.AddMinutes(5));

            var result = AddressTellerAutomation.UndoLastApply(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason, "戻す先が変わった。");
            Assert.AreEqual(Path.GetFileName(newerPath), Path.GetFileName(result.Snapshots.Single().Path));
        }

        [Test]
        public void UndoLastApply_MovingAnEntryOutOfTheOwnedGroupAfterPreview_IsPlanMismatch()
        {
            BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();
            Assert.AreEqual(1, preview.PlannedChanges.RemovedCount);

            var owned = Settings.groups.SelectMany(g => g.entries).Single(e => e.address == "AddedOwned");
            Settings.CreateOrMoveEntry(owned.guid, OtherGroup);

            var result = AddressTellerAutomation.UndoLastApply(preview.PlanId);

            Assert.AreEqual(AddressTellerRefusalReasons.PlanMismatch, result.RefusalReason, "所有外へ移ったエントリは戻しで消さない計画に変わる。");
            Assert.IsFalse(result.WriteStarted);
            Assert.IsNotNull(Settings.FindAssetEntry(owned.guid), "エントリは消えていない。");
        }

        [Test]
        public void UndoLastApply_DoesNotLogPerEntryWarningsFromTheFacade()
        {
            BuildUndoScenario();
            var preview = AddressTellerAutomation.UndoLastApply();
            var warnings = new List<string>();
            Application.LogCallback capture = (message, _, type) => { if (type == LogType.Warning) warnings.Add(message); };
            Application.logMessageReceived += capture;
            try
            {
                AddressTellerAutomation.UndoLastApply(preview.PlanId);
            }
            finally
            {
                Application.logMessageReceived -= capture;
            }

            Assert.AreEqual(1, warnings.Count(w => w.Contains("Removing entry")), "削除の Warning は既存の層が 1 回だけ出す。");
            Assert.AreEqual(0, warnings.Count(w => w.Contains("removed an Addressables entry")));
        }

        [Test]
        public void UndoLastApply_LogsEachLabelItTookOffAnEntry_AsAWarning()
        {
            _rules = new AddressRuleBase[] { new OwnStubGroupRule() };
            var guid = GuidOf(Prefab("Labelled.prefab"));
            var entry = AddEntry(guid, StubGroup, "Labelled", "keep");
            WriteAutoSnapshotFile(Capture());
            // 取得後に付いたラベル。戻しは Exact で、スナップショットに無いラベルを外す。
            entry.SetLabel("extraA", true);
            entry.SetLabel("extraB", true);
            var preview = AddressTellerAutomation.UndoLastApply();
            Assert.AreEqual(AddressTellerOutcomes.Previewed, preview.Outcome, preview.Message);

            var warnings = new List<string>();
            Application.LogCallback capture = (message, _, type) => { if (type == LogType.Warning) warnings.Add(message); };
            Application.logMessageReceived += capture;
            try
            {
                AddressTellerAutomation.UndoLastApply(preview.PlanId);
            }
            finally
            {
                Application.logMessageReceived -= capture;
            }

            Assert.AreEqual(1, warnings.Count(w => w.Contains("Removed label from entry") && w.Contains("label='extraA'")));
            Assert.AreEqual(1, warnings.Count(w => w.Contains("Removed label from entry") && w.Contains("label='extraB'")));
            Assert.AreEqual(2, warnings.Count(w => w.Contains("Removed label from entry")), "外したラベルだけを 1 件ずつ（keep は残る）。");
            Assert.AreEqual(warnings.Count, warnings.Distinct().Count(), "同じ Warning を二重に出さない。");
        }

        // ---------------------------------------------------------------------------------
        // 部品
        // ---------------------------------------------------------------------------------

        [Test]
        public void PlanMemory_KeepsOnlyTheMostRecentPreviews()
        {
            for (var i = 0; i < AutomationPlanMemory.Capacity + 2; i++)
                AutomationPlanMemory.Remember("ApplyAll", "plan" + i, new AddressTellerOperationResult());

            Assert.AreEqual(AutomationPlanMemory.Capacity, AutomationPlanMemory.Count);
            Assert.IsNull(AutomationPlanMemory.Find("ApplyAll", "plan0"));
            Assert.IsNotNull(AutomationPlanMemory.Find("ApplyAll", "plan" + (AutomationPlanMemory.Capacity + 1)));
        }

        [Test]
        public void SnapshotFilesChanged_ASubscribersExceptionDoesNotReachTheCaller()
        {
            Action thrower = () => throw new InvalidOperationException("subscriber failed");
            SnapshotFilesChanged.Raised += thrower;
            try
            {
                LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("subscriber failed"));
                Assert.DoesNotThrow(SnapshotFilesChanged.Notify);
            }
            finally
            {
                SnapshotFilesChanged.Raised -= thrower;
            }
        }

        [Test]
        public void LastResultFile_TryWrite_FailureDoesNotThrow()
        {
            // 親がファイルのパスへは書けない。
            var blocker = Path.Combine(Path.GetTempPath(), $"AddressTellerWriteBlocker_{Guid.NewGuid():N}");
            File.WriteAllText(blocker, "x");
            LastOperationResultFile.s_pathOverride = Path.Combine(blocker, "result.json");
            try
            {
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("last-result file could not be written"));
                Assert.DoesNotThrow(() => LastOperationResultFile.TryWrite(new AddressTellerOperationResult { Operation = "ApplyAll" }));
            }
            finally
            {
                LastOperationResultFile.s_pathOverride = _resultFilePath;
                File.Delete(blocker);
            }
        }
    }
}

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
    /// Apply All の操作層（<see cref="ApplyAllOperation"/>）と、Plan の指紋（<see cref="PlanFingerprint"/>）、
    /// 結果ウィンドウの「Apply with this content」の照合のテスト。
    /// ダイアログ・ウィンドウは AddressTellerApplyFlow の s_* シームを記録用の差し替えにして実モーダルを開かない。
    /// 設定ファイルはテストごとに専用の一時ファイルへ切り替える（AddressTellerApplyFlowDialogTests と同じ）。
    /// </summary>
    public class ApplyAllOperationTests : LabelLedgerIsolatedFixture
    {
        private const string TestRootFolder = "Assets/_AddressTellerTestTemp/ApplyAllOperation";
        private const string StubAssetPath = TestRootFolder + "/StubAsset.prefab";
        private const string OtherAssetPath = TestRootFolder + "/Other.prefab";
        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempApplyAllOperationConfig";
        private const string DialogTitle = "AddressTeller - Apply Preview";

        private const string MismatchLog =
            "[AddressTeller] Apply was not run: the project's assets, Addressables entries, rules or settings changed after the preview was opened. Nothing was written. The preview was reopened with the current content; review it before applying.";

        private const string MismatchNotice =
            "Apply was not run because the project's assets, Addressables entries, rules or settings changed after this preview was opened.\n\n" +
            "Nothing was written.\n\n" +
            "The preview was reopened with the current content. Review it, then press \"Apply with this content\" if it looks right.";

        /// <summary>StubAsset だけにマッチするルール。</summary>
        private sealed class StubOnlyRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal)
                                  && ctx.FileNameWithoutExtension == "StubAsset")
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>Other だけにマッチするルール。</summary>
        private sealed class OtherOnlyRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal)
                                  && ctx.FileNameWithoutExtension == "Other")
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>どのアセットにもマッチしないルール（通知だけを増やし、差分は変えない）。</summary>
        private sealed class NeverMatchRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => false)
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>常にキャンセルを返す進捗。</summary>
        private sealed class CancelImmediatelyReporter : IProgressReporter
        {
            public bool Report(int current, int total, string description) => false;
        }

        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _stubGroup;
        private string _originalSettingsOverride;
        private string _settingsFilePath;
        private string _tempSnapshotRoot;

        private Func<string, string, string, string, string, int> _originalConfirmApply;
        private Action<DryRunResult, string, Action, AddressableAssetSettings> _originalShowPreviewWindow;
        private Action<string, string> _originalNotifyApplyAborted;

        private readonly List<Action> _onApplyCallbacks = new();
        private readonly List<(string Title, string Message)> _abortedNotices = new();

        [SetUp]
        public void SetUp()
        {
            _originalSettingsOverride = AddressTellerSettingsAsset.FilePathOverride;
            _settingsFilePath = Path.Combine(Path.GetTempPath(), $"ApplyAllOperationTests_{Guid.NewGuid():N}.json");
            AddressTellerSettingsAsset.FilePathOverride = _settingsFilePath;
            AddressTellerSettingsAsset.ResetInMemoryState();

            AddressTellerSettings.AutoCreateMissingGroups = false;
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = false;
            AddressTellerSettings.CleanupStaleEntries = false;
            AddressTellerSettings.RemoveStaleManagedLabels = false;

            _tempSnapshotRoot = Path.Combine(Path.GetTempPath(), "ApplyAllOperationTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempSnapshotRoot);
            AddressTellerSettings.SnapshotFolder = _tempSnapshotRoot;

            _originalConfirmApply = AddressTellerApplyFlow.s_confirmApply;
            _originalShowPreviewWindow = AddressTellerApplyFlow.s_showPreviewWindow;
            _originalNotifyApplyAborted = AddressTellerApplyFlow.s_notifyApplyAborted;
            _onApplyCallbacks.Clear();
            _abortedNotices.Clear();

            _settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "ApplyAllOperationTestSettings");
            _stubGroup = _settings.CreateGroup("StubGroup", false, false, false, null);

            if (!AssetDatabase.IsValidFolder("Assets/_AddressTellerTestTemp"))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            if (!AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.CreateFolder("Assets/_AddressTellerTestTemp", "ApplyAllOperation");

            CreatePrefab(StubAssetPath);
            CreatePrefab(OtherAssetPath);

            // シームの差し替えは SetUp の最後に行う（準備が途中で失敗しても、差し替えが残らないようにする）。
            AddressTellerApplyFlow.s_confirmApply = (title, message, ok, cancel, alt) => 2; // Details
            AddressTellerApplyFlow.s_showPreviewWindow = (dryRun, title, onApply, settings) => _onApplyCallbacks.Add(onApply);
            AddressTellerApplyFlow.s_notifyApplyAborted = (title, message) => _abortedNotices.Add((title, message));
        }

        [TearDown]
        public void TearDown()
        {
            AddressTellerApplyFlow.s_confirmApply = _originalConfirmApply;
            AddressTellerApplyFlow.s_showPreviewWindow = _originalShowPreviewWindow;
            AddressTellerApplyFlow.s_notifyApplyAborted = _originalNotifyApplyAborted;

            AddressTellerSettingsAsset.FilePathOverride = _originalSettingsOverride;
            AddressTellerSettingsAsset.ResetInMemoryState();
            if (_settingsFilePath != null && File.Exists(_settingsFilePath))
                File.Delete(_settingsFilePath);

            AssetDatabase.DeleteAsset(TestRootFolder);
            if (AssetDatabase.IsValidFolder("Assets/_AddressTellerTestTemp")
                && AssetDatabase.FindAssets(string.Empty, new[] { "Assets/_AddressTellerTestTemp" }).Length == 0)
                AssetDatabase.DeleteAsset("Assets/_AddressTellerTestTemp");

            if (_settings != null)
            {
                foreach (var group in _settings.groups.Where(g => g != null).ToList())
                    UnityEngine.Object.DestroyImmediate(group, true);
                UnityEngine.Object.DestroyImmediate(_settings, true);
            }

            if (Directory.Exists(_tempSnapshotRoot))
                Directory.Delete(_tempSnapshotRoot, true);
        }

        private static void CreatePrefab(string path)
        {
            var go = new GameObject(Path.GetFileNameWithoutExtension(path));
            try
            {
                PrefabUtility.SaveAsPrefabAsset(go, path);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        private static string GuidOf(string path) => AssetDatabase.AssetPathToGUID(path);

        private static readonly string[] BothPaths = { StubAssetPath, OtherAssetPath };

        private ApplyAllPlan PlanFor(bool validateFirst, params AddressRuleBase[] rules)
            => ApplyAllOperation.Plan(_settings, BothPaths, rules, validateFirst);

        private static SnapshotEntry Entry(string guid, string address, string group, params string[] labels)
            => new SnapshotEntry { Guid = guid, Address = address, GroupName = group, Labels = labels.ToList() };

        private static readonly KeyValuePair<string, string>[] NoArgs = Array.Empty<KeyValuePair<string, string>>();

        // --- PlanFingerprint（差分を直接組み立てる） ---

        [Test]
        public void Fingerprint_SameContent_IsEqual_AndIsA64CharLowerHexSha256()
        {
            var diff1 = new SnapshotDiff();
            diff1.AddAdded(Entry("g1", "a", "G", "l1"));
            var diff2 = new SnapshotDiff();
            diff2.AddAdded(Entry("g1", "a", "G", "l1"));

            var f1 = PlanFingerprint.Compute("ApplyAll", NoArgs, diff1, new[] { "NewGroup" }, "");
            var f2 = PlanFingerprint.Compute("ApplyAll", NoArgs, diff2, new[] { "NewGroup" }, "");

            Assert.AreEqual(f1, f2);
            Assert.AreEqual(64, f1.Length);
            Assert.That(f1, Does.Match("^[0-9a-f]{64}$"));
        }

        [Test]
        public void Fingerprint_DoesNotDependOnOrder_OfEntriesArgumentsLabelsOrGroups()
        {
            var diff1 = new SnapshotDiff();
            diff1.AddAdded(Entry("g1", "a", "G", "x", "y"));
            diff1.AddAdded(Entry("g2", "b", "G"));
            diff1.AddRemoved(Entry("g3", "c", "G"));
            var diff2 = new SnapshotDiff();
            diff2.AddRemoved(Entry("g3", "c", "G"));
            diff2.AddAdded(Entry("g2", "b", "G"));
            diff2.AddAdded(Entry("g1", "a", "G", "y", "x"));

            var args1 = new[] { new KeyValuePair<string, string>("p", "1"), new KeyValuePair<string, string>("q", "2") };
            var args2 = new[] { new KeyValuePair<string, string>("q", "2"), new KeyValuePair<string, string>("p", "1") };

            Assert.AreEqual(
                PlanFingerprint.Compute("ApplyAll", args1, diff1, new[] { "A", "B" }, ""),
                PlanFingerprint.Compute("ApplyAll", args2, diff2, new[] { "B", "A" }, ""));
        }

        [Test]
        public void Fingerprint_ChangingOneEntryField_ChangesIt()
        {
            string Compute(SnapshotEntry added)
            {
                var diff = new SnapshotDiff();
                diff.AddAdded(Entry("g0", "keep", "G"));
                diff.AddAdded(added);
                return PlanFingerprint.Compute("ApplyAll", NoArgs, diff, null, "");
            }

            var baseline = Compute(Entry("g1", "a", "G", "l"));
            Assert.AreNotEqual(baseline, Compute(Entry("g2", "a", "G", "l")), "Guid");
            Assert.AreNotEqual(baseline, Compute(Entry("g1", "b", "G", "l")), "Address");
            Assert.AreNotEqual(baseline, Compute(Entry("g1", "a", "H", "l")), "GroupName");
            Assert.AreNotEqual(baseline, Compute(Entry("g1", "a", "G", "m")), "Labels");
        }

        [Test]
        public void Fingerprint_AddedRemovedChanged_AreDistinguished()
        {
            var asAdded = new SnapshotDiff();
            asAdded.AddAdded(Entry("g1", "a", "G"));
            var asRemoved = new SnapshotDiff();
            asRemoved.AddRemoved(Entry("g1", "a", "G"));

            Assert.AreNotEqual(
                PlanFingerprint.Compute("ApplyAll", NoArgs, asAdded, null, ""),
                PlanFingerprint.Compute("ApplyAll", NoArgs, asRemoved, null, ""));
        }

        [Test]
        public void Fingerprint_DifferentOperationKindOrArguments_Differ()
        {
            var diff = new SnapshotDiff();
            diff.AddAdded(Entry("g1", "a", "G"));
            var args = new[] { new KeyValuePair<string, string>("k", "v") };
            var otherArgs = new[] { new KeyValuePair<string, string>("k", "w") };

            var baseline = PlanFingerprint.Compute("ApplyAll", args, diff, null, "");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("ClearAll", args, diff, null, ""), "操作種");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("ApplyAll", otherArgs, diff, null, ""), "引数の値");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("ApplyAll", NoArgs, diff, null, ""), "引数の有無");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("ApplyAll", args, diff, new[] { "NewGroup" }, ""), "作成予定グループ");
            Assert.AreNotEqual(baseline, PlanFingerprint.Compute("ApplyAll", args, diff, null, "hash"), "入力スナップショットのハッシュ");
        }

        [Test]
        public void Fingerprint_ConcatenationIsUnambiguous()
        {
            // 区切り文字を含む値でも、フィールドの境界が動いた別の内容と衝突しない。
            var d1 = new SnapshotDiff();
            d1.AddAdded(Entry("a", "b;c", "G"));
            var d2 = new SnapshotDiff();
            d2.AddAdded(Entry("a;b", "c", "G"));

            Assert.AreNotEqual(
                PlanFingerprint.Compute("ApplyAll", NoArgs, d1, null, ""),
                PlanFingerprint.Compute("ApplyAll", NoArgs, d2, null, ""));
        }

        [Test]
        public void Fingerprint_DistinguishesNullFromEmptyString()
        {
            string Compute(string address, string inputHash)
            {
                var diff = new SnapshotDiff();
                diff.AddAdded(Entry("g1", address, "G"));
                return PlanFingerprint.Compute("ApplyAll", NoArgs, diff, null, inputHash);
            }

            Assert.AreNotEqual(Compute(null, ""), Compute("", ""), "エントリの null と空文字");
            Assert.AreNotEqual(Compute("a", null), Compute("a", ""), "入力ハッシュの null と空文字");
        }

        [Test]
        public void Fingerprint_SwappingBeforeAndAfterOfAChange_ChangesIt()
        {
            var a = Entry("g1", "old", "G");
            var b = Entry("g1", "new", "G");
            var forward = new SnapshotDiff();
            forward.AddChanged(a, b);
            var backward = new SnapshotDiff();
            backward.AddChanged(b, a);

            Assert.AreNotEqual(
                PlanFingerprint.Compute("ApplyAll", NoArgs, forward, null, ""),
                PlanFingerprint.Compute("ApplyAll", NoArgs, backward, null, ""));
        }

        // --- ApplyAllOperation.Plan の指紋 ---

        [Test]
        public void Plan_WithCollectedRules_SameState_GivesSameFingerprint()
        {
            // rules=null（リフレクション収集）でも、同じ状態なら同じ指紋になる。
            var first = ApplyAllOperation.Plan(_settings, BothPaths, null, false);
            var second = ApplyAllOperation.Plan(_settings, BothPaths, null, false);

            Assert.IsFalse(first.SettingsLoadFailed);
            Assert.AreEqual(first.Fingerprint, second.Fingerprint);
        }

        [Test]
        public void Plan_SettingsFileBroken_ReturnsStoppedPlanWithoutEvaluatingOrLogging()
        {
            File.WriteAllText(_settingsFilePath, "{}"); // マーカーなし
            AddressTellerSettingsAsset.ResetInMemoryState();

            // rules=null でもルール収集（無効化ルール一覧の読み取り）には進まない。ログも出さない（ログは呼び出し側のゲートの責務）。
            var plan = ApplyAllOperation.Plan(_settings, BothPaths, null, false);

            LogAssert.NoUnexpectedReceived();
            Assert.IsTrue(plan.SettingsLoadFailed);
            Assert.AreEqual(string.Empty, plan.Fingerprint);
            Assert.IsTrue(plan.DryRun.Diff.IsEmpty);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)));
        }

        [Test]
        public void Plan_SameState_GivesSameFingerprint_AndWritesNothing()
        {
            var first = PlanFor(false, new StubOnlyRule());
            var second = PlanFor(false, new StubOnlyRule());

            Assert.AreEqual(first.Fingerprint, second.Fingerprint);
            Assert.AreEqual(1, first.AddedCount);
            Assert.IsFalse(first.HasNoChanges);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "Plan は何も書かない。");
        }

        [Test]
        public void Plan_ChangingOneEntry_ChangesFingerprint()
        {
            var before = PlanFor(false, new StubOnlyRule());

            _settings.CreateOrMoveEntry(GuidOf(StubAssetPath), _stubGroup).SetAddress("SomethingElse");
            var after = PlanFor(false, new StubOnlyRule());

            Assert.AreNotEqual(before.Fingerprint, after.Fingerprint);
        }

        [Test]
        public void Plan_DisablingARule_ChangesFingerprint()
        {
            var both = PlanFor(false, new StubOnlyRule(), new OtherOnlyRule());
            var oneDisabled = PlanFor(false, new StubOnlyRule());

            Assert.AreNotEqual(both.Fingerprint, oneDisabled.Fingerprint);
        }

        [Test]
        public void Plan_TogglingCleanupStaleEntries_ChangesFingerprint()
        {
            // Other は所有グループにあるがどのルールにもマッチしない。Cleanup ON のときだけ Removed として計画される。
            _settings.CreateOrMoveEntry(GuidOf(OtherAssetPath), _stubGroup).SetAddress("Other");

            AddressTellerSettings.CleanupStaleEntries = false;
            var off = PlanFor(false, new StubOnlyRule());
            AddressTellerSettings.CleanupStaleEntries = true;
            var on = PlanFor(false, new StubOnlyRule());

            Assert.AreEqual(0, off.RemovedCount);
            Assert.AreEqual(1, on.RemovedCount);
            Assert.AreNotEqual(off.Fingerprint, on.Fingerprint);
        }

        [Test]
        public void Plan_ValidateFirstIsAnArgument_ChangesFingerprint()
        {
            Assert.AreNotEqual(
                PlanFor(false, new StubOnlyRule()).Fingerprint,
                PlanFor(true, new StubOnlyRule()).Fingerprint);
        }

        [Test]
        public void Plan_NoticeOnlyDifferences_DoNotChangeFingerprint()
        {
            // 一致 0 件のルールは通知（表示用）を増やすだけで、計画差分は変えない。
            var plain = PlanFor(false, new StubOnlyRule());
            var withNotice = PlanFor(false, new StubOnlyRule(), new NeverMatchRule());

            Assert.AreEqual(plain.NoticeCount + 1, withNotice.NoticeCount);
            Assert.AreEqual(plain.Fingerprint, withNotice.Fingerprint);
        }

        // --- ApplyAllOperation.Execute ---

        [Test]
        public void Execute_WritesThePlannedEntries()
        {
            var plan = PlanFor(false, new StubOnlyRule());

            var result = ApplyAllOperation.Execute(_settings, plan, NullProgressReporter.Instance);

            Assert.AreEqual(ApplyAllOutcome.Executed, result.Outcome);
            Assert.IsFalse(result.WasCancelled);
            Assert.IsNull(result.AutoSnapshotPath, "自動スナップショット OFF なら保存しない。");
            Assert.AreEqual("StubAsset", _settings.FindAssetEntry(GuidOf(StubAssetPath)).address);
        }

        [Test]
        public void Execute_WithCancellingProgress_ReportsCancelled()
        {
            var plan = PlanFor(false, new StubOnlyRule());

            var result = ApplyAllOperation.Execute(_settings, plan, new CancelImmediatelyReporter());

            Assert.AreEqual(ApplyAllOutcome.Executed, result.Outcome);
            Assert.IsTrue(result.WasCancelled);
        }

        [Test]
        public void Execute_SettingsFileBroken_StopsBeforeWriting()
        {
            var plan = PlanFor(false, new StubOnlyRule());
            File.WriteAllText(_settingsFilePath, "{}"); // マーカーなし
            AddressTellerSettingsAsset.ResetInMemoryState();

            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("does not look like an AddressTeller settings file"));
            var result = ApplyAllOperation.Execute(_settings, plan, NullProgressReporter.Instance);

            Assert.AreEqual(ApplyAllOutcome.SettingsLoadFailed, result.Outcome);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)));
        }

        [Test]
        public void Execute_WithNullProgress_Works()
        {
            var plan = PlanFor(false, new StubOnlyRule());

            var result = ApplyAllOperation.Execute(_settings, plan, null);

            Assert.AreEqual(ApplyAllOutcome.Executed, result.Outcome);
            Assert.IsFalse(result.WasCancelled);
            Assert.IsNotNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)));
        }

        [Test]
        public void Execute_DuplicateAssetEntry_StopsBeforeWriting()
        {
            _settings.CreateOrMoveEntry("guid-dup", _stubGroup).SetAddress("A");
            var otherGroup = _settings.CreateGroup("OtherGroup", false, false, false, null);
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(otherGroup, "guid-dup", "B");
            var plan = PlanFor(false, new StubOnlyRule());

            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape("[AddressTeller] Asset guid=guid-dup (")));
            LogAssert.Expect(LogType.Error, "[AddressTeller] Apply aborted: the same asset has an entry in two or more Addressables groups at once. See the Console for details.");
            var result = ApplyAllOperation.Execute(_settings, plan, NullProgressReporter.Instance);

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(ApplyAllOutcome.DuplicateAssetEntry, result.Outcome);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "重複検出時は無関係なアセットも書かれない。");
        }

        [Test]
        public void Execute_AutoSnapshotSaveFails_StopsBeforeWriting()
        {
            // SnapshotFolder 直下に Auto サブフォルダと同名の「ファイル」を置き、保存を確実に失敗させる。
            File.WriteAllText(Path.Combine(_tempSnapshotRoot, "Auto"), "not a directory");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var plan = PlanFor(false, new StubOnlyRule());

            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("AutoSnapshot: Failed to save auto snapshot"));
            var result = ApplyAllOperation.Execute(_settings, plan, NullProgressReporter.Instance);

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(ApplyAllOutcome.AutoSnapshotFailed, result.Outcome);
            Assert.IsNull(result.AutoSnapshotPath);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "スナップショットを保存できなければ書かない。");
        }

        [Test]
        public void Execute_AutoSnapshotOn_ReturnsTheSavedSnapshotPath()
        {
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            var plan = PlanFor(false, new StubOnlyRule());

            var result = ApplyAllOperation.Execute(_settings, plan, NullProgressReporter.Instance);

            Assert.AreEqual(ApplyAllOutcome.Executed, result.Outcome);
            Assert.IsNotNull(result.AutoSnapshotPath);
            Assert.IsTrue(File.Exists(result.AutoSnapshotPath), "実行前のスナップショットが保存されている。");
            Assert.IsNotNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)));
        }

        // --- 結果ウィンドウの「Apply with this content」の照合 ---

        /// <summary>確認ダイアログで Details を選び、結果ウィンドウのボタンのコールバックを取り出す。</summary>
        private Action OpenPreviewWindowCallback(params AddressRuleBase[] rules)
        {
            AddressTellerApplyFlow.Run(_settings, false, DialogTitle, BothPaths, rules);
            Assert.AreEqual(1, _onApplyCallbacks.Count, "Details は結果ウィンドウを1回開く。");
            return _onApplyCallbacks[0];
        }

        [Test]
        public void ResultWindowApply_EntryChangedAfterOpening_DoesNotApplyAndAsksForRePreview()
        {
            var onApply = OpenPreviewWindowCallback(new StubOnlyRule());

            // ウィンドウを開いた後に、同じアセットのエントリが別の内容になった。
            _settings.CreateOrMoveEntry(GuidOf(StubAssetPath), _stubGroup).SetAddress("ChangedMeanwhile");

            LogAssert.Expect(LogType.Warning, MismatchLog);
            onApply();

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual("ChangedMeanwhile", _settings.FindAssetEntry(GuidOf(StubAssetPath)).address, "適用されない。");
            Assert.AreEqual(1, _abortedNotices.Count);
            Assert.AreEqual(DialogTitle, _abortedNotices[0].Title);
            Assert.AreEqual(MismatchNotice, _abortedNotices[0].Message);
            Assert.AreEqual(2, _onApplyCallbacks.Count, "不一致のときは、再計算した Plan で結果ウィンドウを開き直す。");
        }

        [Test]
        public void ResultWindowApply_ChangedToNothingToApply_DoesNotReopenAndSaysNoChanges()
        {
            var onApply = OpenPreviewWindowCallback(new StubOnlyRule());

            // 開いた後に、ルールが書くのと同じ内容のエントリができた（いまは適用する変更が無い）。
            _settings.CreateOrMoveEntry(GuidOf(StubAssetPath), _stubGroup).SetAddress("StubAsset");

            LogAssert.Expect(LogType.Warning, "[AddressTeller] Apply was not run: the project's assets, Addressables entries, rules or settings changed after the preview was opened, and there is nothing left to apply. Nothing was written.");
            LogAssert.Expect(LogType.Log, "[AddressTeller] No changes detected.");
            onApply();

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(1, _onApplyCallbacks.Count, "適用する変更が無いときは開き直さない。");
            Assert.AreEqual(1, _abortedNotices.Count);
            Assert.AreEqual(DialogTitle, _abortedNotices[0].Title);
            Assert.AreEqual(
                "Apply was not run because the project's assets, Addressables entries, rules or settings changed after this preview was opened, and there is nothing left to apply.\n\n" +
                "Nothing was written.",
                _abortedNotices[0].Message);
        }

        [Test]
        public void ResultWindowApply_ReopenedWindowAppliesTheCurrentContent()
        {
            var onApply = OpenPreviewWindowCallback(new StubOnlyRule());
            _settings.CreateOrMoveEntry(GuidOf(StubAssetPath), _stubGroup).SetAddress("ChangedMeanwhile");
            LogAssert.Expect(LogType.Warning, MismatchLog);
            onApply();
            Assert.AreEqual(2, _onApplyCallbacks.Count);

            // 開き直したウィンドウは、その後に状態が変わっていなければ適用できる。
            LogAssert.Expect(LogType.Log, "[AddressTeller] ApplyAll completed.");
            _onApplyCallbacks[1]();

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual("StubAsset", _settings.FindAssetEntry(GuidOf(StubAssetPath)).address, "開き直した内容（ルールの結果）で適用される。");
            Assert.AreEqual(1, _abortedNotices.Count, "中止通知は最初の不一致の1回だけ。");
        }

        [Test]
        public void ResultWindowApply_ReopenedWindowIsCheckedAgain()
        {
            var onApply = OpenPreviewWindowCallback(new StubOnlyRule());
            _settings.CreateOrMoveEntry(GuidOf(StubAssetPath), _stubGroup).SetAddress("First");
            LogAssert.Expect(LogType.Warning, MismatchLog);
            onApply();
            Assert.AreEqual(2, _onApplyCallbacks.Count);

            // 開き直した後にまた状態が変わると、そのウィンドウのボタンも適用せず、もう一度開き直す。
            _settings.FindAssetEntry(GuidOf(StubAssetPath)).SetAddress("Second");
            LogAssert.Expect(LogType.Warning, MismatchLog);
            _onApplyCallbacks[1]();

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual("Second", _settings.FindAssetEntry(GuidOf(StubAssetPath)).address, "適用されない。");
            Assert.AreEqual(2, _abortedNotices.Count);
            Assert.AreEqual(3, _onApplyCallbacks.Count);
        }

        [Test]
        public void ResultWindowApply_CleanupToggledAfterOpening_DoesNotApply()
        {
            _settings.CreateOrMoveEntry(GuidOf(OtherAssetPath), _stubGroup).SetAddress("Other");
            var onApply = OpenPreviewWindowCallback(new StubOnlyRule());

            // 開いた後に Cleanup が ON になると、Other の削除が計画に加わる（確認した内容より広い）。
            AddressTellerSettings.CleanupStaleEntries = true;

            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape("[AddressTeller] Apply was not run: ")));
            onApply();

            LogAssert.NoUnexpectedReceived();
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "StubAsset は書かれない。");
            Assert.IsNotNull(_settings.FindAssetEntry(GuidOf(OtherAssetPath)), "Other は削除されない。");
            Assert.AreEqual(1, _abortedNotices.Count);
            Assert.AreEqual(2, _onApplyCallbacks.Count, "開き直す。");
        }

        [Test]
        public void ResultWindowApply_NothingChanged_Applies()
        {
            var onApply = OpenPreviewWindowCallback(new StubOnlyRule());

            LogAssert.Expect(LogType.Log, "[AddressTeller] ApplyAll completed.");
            onApply();

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual("StubAsset", _settings.FindAssetEntry(GuidOf(StubAssetPath)).address);
            Assert.AreEqual(0, _abortedNotices.Count);
        }
    }
}

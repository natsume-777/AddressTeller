using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// Apply All / Apply with Validate の対話フロー（<see cref="AddressTellerApplyFlow.Run(AddressableAssetSettings, bool, string, IReadOnlyList{string}, IReadOnlyList{AddressRuleBase})"/>）が
    /// 出す確認ダイアログの本文・ボタン、中止通知、結果ウィンドウへの受け渡し、Console ログを現行実装のまま固定する特性テスト。
    /// ダイアログ・ウィンドウは AddressTellerApplyFlow の s_* シームを記録用の差し替えにして実モーダルを開かない。
    /// 評価対象のパスとルールは Run の注入オーバーロードで渡すため、プロジェクトの実アセット・実ルールに依存しない。
    /// 本文・ログは完全一致を基本とし、件数などの可変部分はシナリオで決まる値で固定する（issue ごとの本文は
    /// 先頭の「[AddressTeller] Status: 」までを固定する）。
    /// 設定ファイルはテストごとに専用の一時ファイルへ切り替える（壊れた設定ファイルのシナリオで、後始末の setter が
    /// ゲート失敗に当たらないようにするため。AddressTellerSettingsPersistenceTests と同じ考え方）。
    /// </summary>
    public class AddressTellerApplyFlowDialogTests : LabelLedgerIsolatedFixture
    {
        private const string TestRootFolder = "Assets/_AddressTellerTestTemp/ApplyFlowDialog";
        private const string StubAssetPath = TestRootFolder + "/StubAsset.prefab";
        private const string OtherAssetPath = TestRootFolder + "/Other.prefab";
        private const string LateAssetPath = TestRootFolder + "/Late.prefab";

        // ConfigFolder は評価対象から除外されるため、テストアセット配下と衝突しない別パス（実在しなくてよい）にする。
        private const string FakeConfigFolder = "Assets/_AddressTellerTestTempApplyFlowDialogConfig";

        // Menu は title を渡さないので、実運用で出るタイトルはこの既定値（Apply All / Apply with Validate 共通）。
        private const string DialogTitle = "AddressTeller - Apply Preview";

        // ダイアログ本文中の警告記号 "⚠"（U+26A0 のみ。異体字セレクタは付かない）。ソースの文字コードに依存しないようエスケープで書く。
        private const string Warn = "⚠";

        /// <summary>StubAsset だけにマッチし、StubGroup へファイル名をアドレスとして割り当てるルール。</summary>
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

        /// <summary>StubOnlyRule に "fresh" ラベルを加えたもの。</summary>
        private sealed class StubOnlyLabelRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal)
                                  && ctx.FileNameWithoutExtension == "StubAsset")
                    .Address(ctx => ctx.FileNameWithoutExtension)
                    .Label("fresh");
            }
        }

        /// <summary>TestRootFolder 配下の全アセットを StubGroup へ割り当てるルール（Late など複数アセットを対象にする）。</summary>
        private sealed class StubFolderRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>TestRootFolder 配下の全アセットに同じアドレスを割り当てるルール（DuplicateAddress を起こす）。</summary>
        private sealed class SameAddressRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal))
                    .Address(ctx => "SharedAddress");
            }
        }

        /// <summary>Order 0 で StubAsset だけにマッチする、重なりの勝者側ルール。</summary>
        private sealed class OverlapNarrowRule : AddressRuleBase
        {
            public override int Order => 0;

            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal)
                                  && ctx.FileNameWithoutExtension == "StubAsset")
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>Order 100 で TestRootFolder 配下の全アセットにマッチする、重なりの敗者側ルール（OverriddenBy を宣言しない）。</summary>
        private sealed class OverlapBroadRule : AddressRuleBase
        {
            public override int Order => 100;

            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>TestRootFolder を宣言フォルダとして StubAsset だけにマッチするルール（他のアセットは「宣言フォルダ内の未一致」になる）。</summary>
        private sealed class DeclaredFolderStubRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(Match.InFolder(TestRootFolder).And(ctx => ctx.FileNameWithoutExtension == "StubAsset"))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>どのアセットにもマッチしないルール。フルスキャンで RuleMatchedNothing（通知）を1件出させる。</summary>
        private sealed class NeverMatchRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("StubGroup")
                    .Where(ctx => false)
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>存在しないグループを要求し、AutoCreateMissingGroups=false のもとで GroupNotFound（問題）を出させるルール。</summary>
        private sealed class MissingGroupRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("MissingGroupForApplyFlowDialogTest")
                    .Where(ctx => ctx.Path.StartsWith(TestRootFolder + "/", StringComparison.Ordinal))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>s_confirmApply に渡された引数の記録。</summary>
        private sealed class ConfirmCall
        {
            public string Title;
            public string Message;
            public string Ok;
            public string Cancel;
            public string Alt;
        }

        /// <summary>s_showPreviewWindow に渡された引数の記録。</summary>
        private sealed class PreviewWindowCall
        {
            public DryRunResult DryRun;
            public string Title;
            public Action OnApply;
            public AddressableAssetSettings Settings;
        }

        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _stubGroup;

        private string _originalSettingsOverride;
        private string _settingsFilePath;
        private string _tempSnapshotRoot;

        private Func<string, string, string, string, string, int> _originalConfirmApply;
        private Action<IReadOnlyList<ValidationResult>, string> _originalShowIssuesWindow;
        private Action<DryRunResult, string, Action, AddressableAssetSettings> _originalShowPreviewWindow;
        private Action<string, string> _originalNotifyApplyCancelled;
        private Action<string, string> _originalNotifyApplyAborted;

        private readonly List<ConfirmCall> _confirmCalls = new();
        private readonly List<(IReadOnlyList<ValidationResult> Issues, string Title)> _issuesWindowCalls = new();
        private readonly List<PreviewWindowCall> _previewWindowCalls = new();
        private readonly List<(string Title, string Message)> _cancelledNotices = new();
        private readonly List<(string Title, string Message)> _abortedNotices = new();

        // 確認ダイアログの選択（0 = Apply、1 = Cancel、2 = Details）。既定は Cancel（何も書かない）。
        private int _confirmChoice = 1;

        [SetUp]
        public void SetUp()
        {
            // AddressTellerAddressablesPollutionGuard が切り替え済みの設定ファイルの上書きを退避してから、
            // このテスト専用の一時ファイルへ切り替える。必ず元の値へ戻す（null と決め打ちしない）。
            _originalSettingsOverride = AddressTellerSettingsAsset.FilePathOverride;
            _settingsFilePath = Path.Combine(Path.GetTempPath(), $"AddressTellerApplyFlowDialogTests_{Guid.NewGuid():N}.json");
            AddressTellerSettingsAsset.FilePathOverride = _settingsFilePath;
            AddressTellerSettingsAsset.ResetInMemoryState();

            AddressTellerSettings.AutoCreateMissingGroups = false;
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = false;
            AddressTellerSettings.CleanupStaleEntries = false;
            AddressTellerSettings.RemoveStaleManagedLabels = false;

            _tempSnapshotRoot = Path.Combine(Path.GetTempPath(), "AddressTellerApplyFlowDialogTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempSnapshotRoot);
            AddressTellerSettings.SnapshotFolder = _tempSnapshotRoot;

            _originalConfirmApply = AddressTellerApplyFlow.s_confirmApply;
            _originalShowIssuesWindow = AddressTellerApplyFlow.s_showIssuesWindow;
            _originalShowPreviewWindow = AddressTellerApplyFlow.s_showPreviewWindow;
            _originalNotifyApplyCancelled = AddressTellerApplyFlow.s_notifyApplyCancelled;
            _originalNotifyApplyAborted = AddressTellerApplyFlow.s_notifyApplyAborted;

            _confirmCalls.Clear();
            _issuesWindowCalls.Clear();
            _previewWindowCalls.Clear();
            _cancelledNotices.Clear();
            _abortedNotices.Clear();
            _confirmChoice = 1;

            _settings = AddressTellerTestSettingsFactory.CreateInMemory(FakeConfigFolder, "AddressTellerApplyFlowDialogTestSettings");
            _stubGroup = _settings.CreateGroup("StubGroup", false, false, false, null);

            if (!AssetDatabase.IsValidFolder("Assets/_AddressTellerTestTemp"))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            if (!AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.CreateFolder("Assets/_AddressTellerTestTemp", "ApplyFlowDialog");

            CreatePrefab(StubAssetPath);

            // シームの差し替えは SetUp の最後に行う（上の準備が途中で失敗しても、差し替えが残らないようにする）。
            AddressTellerApplyFlow.s_confirmApply = (title, message, ok, cancel, alt) =>
            {
                _confirmCalls.Add(new ConfirmCall { Title = title, Message = message, Ok = ok, Cancel = cancel, Alt = alt });
                return _confirmChoice;
            };
            AddressTellerApplyFlow.s_showIssuesWindow = (issues, title) => _issuesWindowCalls.Add((issues, title));
            AddressTellerApplyFlow.s_showPreviewWindow = (dryRun, title, onApply, settings) =>
                _previewWindowCalls.Add(new PreviewWindowCall { DryRun = dryRun, Title = title, OnApply = onApply, Settings = settings });
            AddressTellerApplyFlow.s_notifyApplyCancelled = (title, message) => _cancelledNotices.Add((title, message));
            AddressTellerApplyFlow.s_notifyApplyAborted = (title, message) => _abortedNotices.Add((title, message));
        }

        [TearDown]
        public void TearDown()
        {
            AddressTellerApplyFlow.s_confirmApply = _originalConfirmApply;
            AddressTellerApplyFlow.s_showIssuesWindow = _originalShowIssuesWindow;
            AddressTellerApplyFlow.s_showPreviewWindow = _originalShowPreviewWindow;
            AddressTellerApplyFlow.s_notifyApplyCancelled = _originalNotifyApplyCancelled;
            AddressTellerApplyFlow.s_notifyApplyAborted = _originalNotifyApplyAborted;

            // 設定値はこのテスト専用の一時ファイルにだけ書いてあるため、値を戻す代わりにファイルごと捨てる。
            // （壊れた設定ファイルのシナリオでは setter がゲート失敗で例外を投げるので、値の復元はしない。）
            AddressTellerSettingsAsset.FilePathOverride = _originalSettingsOverride;
            AddressTellerSettingsAsset.ResetInMemoryState();
            if (_settingsFilePath != null && File.Exists(_settingsFilePath))
                File.Delete(_settingsFilePath);

            // 他のテストが同じ親を使うため親ごとは消さず、自分のサブフォルダだけを消す。
            // 親が空になっていれば親も消す（テスト後に Assets 直下へ残さない）。
            AssetDatabase.DeleteAsset(TestRootFolder);
            if (AssetDatabase.IsValidFolder("Assets/_AddressTellerTestTemp")
                && AssetDatabase.FindAssets(string.Empty, new[] { "Assets/_AddressTellerTestTemp" }).Length == 0)
                AssetDatabase.DeleteAsset("Assets/_AddressTellerTestTemp");

            DestroySettings(_settings);

            if (Directory.Exists(_tempSnapshotRoot))
                Directory.Delete(_tempSnapshotRoot, true);
        }

        private static void DestroySettings(AddressableAssetSettings settings)
        {
            if (settings == null) return;

            foreach (var group in settings.groups.Where(g => g != null).ToList())
                UnityEngine.Object.DestroyImmediate(group, true);

            UnityEngine.Object.DestroyImmediate(settings, true);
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

        /// <summary>Run の注入オーバーロードを、実運用と同じタイトル（Menu は title を渡さない）で呼ぶ。</summary>
        private void RunFlow(bool validateFirst, string[] paths, params AddressRuleBase[] rules)
            => AddressTellerApplyFlow.Run(_settings, validateFirst, DialogTitle, paths, rules);

        /// <summary>StubAsset に既存エントリ（ルールが書くのと同じ内容）を作る。差分を出さないための前提。</summary>
        private AddressableAssetEntry CreateMatchingStubEntry()
        {
            var entry = _settings.CreateOrMoveEntry(GuidOf(StubAssetPath), _stubGroup);
            entry.SetAddress("StubAsset");
            return entry;
        }

        private void AssertSingleConfirm(string expectedMessage)
        {
            Assert.AreEqual(1, _confirmCalls.Count, "確認ダイアログはちょうど1回出るべき。");
            var call = _confirmCalls[0];
            Assert.AreEqual(DialogTitle, call.Title);
            Assert.AreEqual(expectedMessage, call.Message);
            Assert.AreEqual("Apply", call.Ok);
            Assert.AreEqual("Cancel", call.Cancel);
            Assert.AreEqual("Details", call.Alt);
        }

        private void AssertNothingShown()
        {
            Assert.AreEqual(0, _confirmCalls.Count, "確認ダイアログは出ないはず。");
            Assert.AreEqual(0, _issuesWindowCalls.Count, "issues の結果ウィンドウは開かないはず。");
            Assert.AreEqual(0, _previewWindowCalls.Count, "差分の結果ウィンドウは開かないはず。");
            Assert.AreEqual(0, _abortedNotices.Count, "中止通知は出ないはず。");
            Assert.AreEqual(0, _cancelledNotices.Count, "キャンセル通知は出ないはず。");
        }

        // --- 変更なし ---

        [Test]
        public void Run_NoChanges_LogsNoChangesAndShowsNothing()
        {
            CreateMatchingStubEntry();

            LogAssert.Expect(LogType.Log, "[AddressTeller] No changes detected.");

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());

            LogAssert.NoUnexpectedReceived();
            AssertNothingShown();
        }

        [Test]
        public void Run_NoDiffButNotice_LogsNoticeThenNoChanges_AndShowsNothing()
        {
            // 差分が空で、IsOk=true の通知（RuleMatchedNothing）だけが残る状態は「変化なし」として扱われる。
            // 通知は issues 全体のログで1回だけ出る（ReportDryRunNotices が重ねて出さない）。
            LogAssert.Expect(LogType.Warning, new Regex("^" + Regex.Escape("[AddressTeller] RuleMatchedNothing: ")));
            LogAssert.Expect(LogType.Log, "[AddressTeller] No changes detected.");

            RunFlow(false, new[] { StubAssetPath }, new NeverMatchRule());

            LogAssert.NoUnexpectedReceived();
            AssertNothingShown();
        }

        // --- 確認ダイアログの本文 ---

        [Test]
        public void Run_Added_ShowsCountsAndCancelWritesNothing()
        {
            _confirmChoice = 1;

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());

            AssertSingleConfirm("Added: 1 / Changed: 0");
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "Cancel なら何も書かない。");
            Assert.AreEqual(0, _previewWindowCalls.Count);
            Assert.AreEqual(0, _abortedNotices.Count);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_Removed_ShowsRemovedCountWithWarningMark()
        {
            // Other は所有グループ（StubGroup）にエントリがあるが、どのルールにもマッチしない。
            // CleanupStaleEntries ON なので Removed として予測される。
            AddressTellerSettings.CleanupStaleEntries = true;
            CreatePrefab(OtherAssetPath);
            CreateMatchingStubEntry();
            _settings.CreateOrMoveEntry(GuidOf(OtherAssetPath), _stubGroup).SetAddress("Other");

            RunFlow(false, new[] { StubAssetPath, OtherAssetPath }, new StubOnlyRule());

            AssertSingleConfirm($"Added: 0 / Changed: 0 / {Warn} Removed: 1");
            Assert.IsNotNull(_settings.FindAssetEntry(GuidOf(OtherAssetPath)), "Cancel なら削除されない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_EntryLosingLabels_ShowsLabelLossCountWithWarningMark()
        {
            // 台帳にある "stale" は、ルールが "fresh" だけを産出する今は最終集合に無い。RemoveStaleManagedLabels ON なら外される。
            AddressTellerSettings.RemoveStaleManagedLabels = true;
            AddressTellerLabelLedger.Record(new[] { "stale" });
            var entry = CreateMatchingStubEntry();
            entry.SetLabel("stale", true);
            entry.SetLabel("manual", true);

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyLabelRule());

            AssertSingleConfirm($"Added: 0 / Changed: 1 / {Warn} Entries losing labels: 1");
            CollectionAssert.AreEquivalent(new[] { "stale", "manual" }, entry.labels, "Cancel ならラベルは外れない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_Issues_ShowsIssueCount()
        {
            // 存在しないグループを要求するルール。AutoCreateMissingGroups=false なので GroupNotFound（問題）になる。
            RunFlow(false, new[] { StubAssetPath }, new MissingGroupRule());

            AssertSingleConfirm("Added: 0 / Changed: 0 / Issues: 1");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_AddedWithNotice_ShowsNoticeCountAndLogsTheNotice()
        {
            // 一致 0 件のルールの通知は確認ダイアログからは見えないため、ダイアログの前に個別にログされる。
            LogAssert.Expect(LogType.Warning, new Regex("^" + Regex.Escape("[AddressTeller] RuleMatchedNothing: ")));

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule(), new NeverMatchRule());

            AssertSingleConfirm("Added: 1 / Changed: 0 / Notices: 1");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_RemovedLabelLossAndNotice_ShowsSegmentsInFixedOrder()
        {
            AddressTellerSettings.CleanupStaleEntries = true;
            AddressTellerSettings.RemoveStaleManagedLabels = true;
            AddressTellerLabelLedger.Record(new[] { "stale" });
            CreatePrefab(OtherAssetPath);
            var entry = CreateMatchingStubEntry();
            entry.SetLabel("stale", true);
            entry.SetLabel("manual", true);
            _settings.CreateOrMoveEntry(GuidOf(OtherAssetPath), _stubGroup).SetAddress("Other");

            LogAssert.Expect(LogType.Warning, new Regex("^" + Regex.Escape("[AddressTeller] RuleMatchedNothing: ")));

            RunFlow(false, new[] { StubAssetPath, OtherAssetPath }, new StubOnlyLabelRule(), new NeverMatchRule());

            AssertSingleConfirm($"Added: 0 / Changed: 1 / {Warn} Removed: 1 / {Warn} Entries losing labels: 1 / Notices: 1");
            LogAssert.NoUnexpectedReceived();
        }

        // --- 確認ダイアログの選択 ---

        [Test]
        public void Run_ApplyChosen_ExecutesApplyAndLogsCompletion()
        {
            _confirmChoice = 0;

            LogAssert.Expect(LogType.Log, "[AddressTeller] ApplyAll completed.");

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());

            AssertSingleConfirm("Added: 1 / Changed: 0");
            var entry = _settings.FindAssetEntry(GuidOf(StubAssetPath));
            Assert.IsNotNull(entry, "Apply を選べば書き込まれる。");
            Assert.AreEqual("StubAsset", entry.address);
            Assert.AreEqual(0, _previewWindowCalls.Count);
            Assert.AreEqual(0, _abortedNotices.Count);
            Assert.AreEqual(0, _cancelledNotices.Count);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_DetailsChosen_OpensPreviewWindowWithDryRunAndWritesNothingYet()
        {
            _confirmChoice = 2;

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());

            AssertSingleConfirm("Added: 1 / Changed: 0");
            Assert.AreEqual(1, _previewWindowCalls.Count, "Details は差分の結果ウィンドウを1回開く。");
            var call = _previewWindowCalls[0];
            Assert.AreEqual(DialogTitle, call.Title);
            Assert.AreSame(_settings, call.Settings);
            Assert.IsNotNull(call.OnApply, "「Apply with this content」ボタン用のコールバックが渡される。");
            Assert.AreEqual(0, _issuesWindowCalls.Count);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "ウィンドウのボタンを押すまでは書かない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ResultWindowApplyCallback_AppliesOnlyThePathsPassedToRun()
        {
            // コールバックは Run に渡された paths（このテストでは注入シームの契約）だけを Apply する。
            // 実運用で paths が何になるか（開いた時点の GetAllAssetPaths）はここでは主張しない。
            _confirmChoice = 2;
            RunFlow(false, new[] { StubAssetPath }, new StubFolderRule());
            Assert.AreEqual(1, _previewWindowCalls.Count);

            // Run に渡していないアセットが後から増えても、コールバックはそれを書かない。
            CreatePrefab(LateAssetPath);

            LogAssert.Expect(LogType.Log, "[AddressTeller] ApplyAll completed.");
            _previewWindowCalls[0].OnApply();

            Assert.IsNotNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "Run に渡した paths のアセットは書かれる。");
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(LateAssetPath)), "Run に渡していないアセットは書かれない。");
            Assert.AreEqual(0, _abortedNotices.Count);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ResultWindowApplyCallback_SettingsFileBrokenAfterOpening_AbortsWithNoticeUsingTheRunTitle()
        {
            _confirmChoice = 2;
            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());
            Assert.AreEqual(1, _previewWindowCalls.Count);

            // ウィンドウを開いている間に設定ファイルが壊れた状況。Run() のゲートを通らずコールバックから直接来る。
            File.WriteAllText(_settingsFilePath, "{}"); // マーカーなし
            AddressTellerSettingsAsset.ResetInMemoryState();

            LogAssert.Expect(LogType.Error, new Regex("does not look like an AddressTeller settings file"));
            _previewWindowCalls[0].OnApply();

            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(1, _abortedNotices.Count);
            Assert.AreEqual(DialogTitle, _abortedNotices[0].Title);
            Assert.AreEqual(
                "Apply was aborted because AddressTeller's settings file could not be loaded.\n\n" +
                "See the previous error in the Console for details.\n\n" +
                "Fix or delete the settings file, then try again.",
                _abortedNotices[0].Message);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)));
        }

        // --- Apply with Validate ---

        [Test]
        public void Run_ValidateFindsBlockingIssue_LogsAbortAndShowsIssuesWindowWithoutDialog()
        {
            LogAssert.Expect(LogType.Error, "[AddressTeller] GroupNotFound: Group 'MissingGroupForApplyFlowDialogTest' not found in AddressableAssetSettings.");
            LogAssert.Expect(LogType.Error, "[AddressTeller] Apply aborted: Validate found 1 issue(s).");

            RunFlow(true, new[] { StubAssetPath }, new MissingGroupRule());

            Assert.AreEqual(0, _confirmCalls.Count, "Validate で中止したら確認ダイアログには進まない。");
            Assert.AreEqual(1, _issuesWindowCalls.Count);
            Assert.AreEqual(DialogTitle, _issuesWindowCalls[0].Title);
            Assert.AreEqual(1, _issuesWindowCalls[0].Issues.Count(i => i.IsBlocking));
            Assert.AreEqual(ValidationStatus.GroupNotFound, _issuesWindowCalls[0].Issues.First(i => i.IsBlocking).Status);
            Assert.AreEqual(0, _previewWindowCalls.Count);
            Assert.AreEqual(0, _abortedNotices.Count);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)));
            // 注入したルールは TestRootFolder 配下にしかマッチせず、settings もメモリ上なので、
            // ValidateAll がプロジェクト全体を走査してもログはプロジェクトの資産構成に左右されない想定。
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_ValidatePasses_ProceedsToTheSameConfirmDialog()
        {
            RunFlow(true, new[] { StubAssetPath }, new StubOnlyRule());

            Assert.AreEqual(0, _issuesWindowCalls.Count);
            AssertSingleConfirm("Added: 1 / Changed: 0");
            LogAssert.NoUnexpectedReceived();
        }

        // --- 未宣言の重なり・未一致・重複アドレス ---

        [Test]
        public void Run_UndeclaredRuleOverlap_LogsIssueThenNoticeAndProceedsToDialog()
        {
            // Apply All は検証しないので、Strict の重なりは中止の理由にならない。個別の issue（Error）と、
            // 「強制しない」旨の Warning がこの順に1回ずつログされ、確認ダイアログへ進む。
            AddressTellerSettings.StrictRuleOverlaps = true;

            LogAssert.Expect(LogType.Error, new Regex("^" + Regex.Escape(
                $"[AddressTeller] UndeclaredRuleOverlap: {nameof(OverlapBroadRule)} is overridden by {nameof(OverlapNarrowRule)} on 1 asset (e.g. {StubAssetPath})")));
            LogAssert.Expect(LogType.Warning, "[AddressTeller] Apply All does not validate, so it does not enforce Strict rule overlaps; the Apply proceeds either way. Use Apply with Validate to stop on an undeclared overlap.");

            RunFlow(false, new[] { StubAssetPath }, new OverlapNarrowRule(), new OverlapBroadRule());

            AssertSingleConfirm("Added: 1 / Changed: 0 / Issues: 1");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_UnmatchedAssetInDeclaredFolder_LogsUnmatchedOnceBeforeTheDialog()
        {
            CreatePrefab(OtherAssetPath);

            LogAssert.Expect(LogType.Log, new Regex("^" + Regex.Escape(
                $"[AddressTeller] Unmatched: 1 asset under folders that rules declare gets no address or label from any rule (first: {OtherAssetPath})")));

            RunFlow(false, new[] { StubAssetPath, OtherAssetPath }, new DeclaredFolderStubRule());

            AssertSingleConfirm("Added: 1 / Changed: 0");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_DuplicateAddress_ValidateFirstLogsItOnceThenProceedsToDialog()
        {
            // DuplicateAddress は報告専用（IsBlocking=false）なので Validate では中止しない。中止しない場合の
            // 通知ログは、Run が Validate の結果から1回だけ出す。
            CreatePrefab(OtherAssetPath);

            LogAssert.Expect(LogType.Error, new Regex("^" + Regex.Escape("[AddressTeller] DuplicateAddress: ")));

            RunFlow(true, new[] { StubAssetPath, OtherAssetPath }, new SameAddressRule());

            Assert.AreEqual(0, _issuesWindowCalls.Count, "DuplicateAddress だけでは Validate は中止しない。");
            AssertSingleConfirm("Added: 2 / Changed: 0 / Issues: 1");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Run_DuplicateAddress_WithoutValidate_LogsNothingBeforeTheDialog()
        {
            // validateFirst=false では dry-run の issues 全体をログしないため、DuplicateAddress は件数に出るだけでログされない。
            CreatePrefab(OtherAssetPath);

            RunFlow(false, new[] { StubAssetPath, OtherAssetPath }, new SameAddressRule());

            AssertSingleConfirm("Added: 2 / Changed: 0 / Issues: 1");
            LogAssert.NoUnexpectedReceived();
        }

        // --- 中止 ---

        [Test]
        public void Run_SettingsFileBroken_LogsErrorAndShowsNothing()
        {
            File.WriteAllText(_settingsFilePath, "{}"); // マーカーなし
            AddressTellerSettingsAsset.ResetInMemoryState();

            LogAssert.Expect(LogType.Error, new Regex("does not look like an AddressTeller settings file"));

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());

            LogAssert.NoUnexpectedReceived();
            AssertNothingShown();
        }

        [Test]
        public void Run_DuplicateAssetEntry_ApplyChosen_AbortsWithLogsAndNotice()
        {
            // 同一 guid が2グループにまたがる状態。dry-run は DuplicateAssetEntry（問題）1件だけを返し、
            // Apply を選ぶと ExecuteApply が書き込みの前に中止して通知する。
            _settings.CreateOrMoveEntry("guid-dup", _stubGroup).SetAddress("A");
            var otherGroup = _settings.CreateGroup("OtherGroup", false, false, false, null);
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(otherGroup, "guid-dup", "B");
            _confirmChoice = 0;

            LogAssert.Expect(LogType.Error, new Regex("^" + Regex.Escape("[AddressTeller] Asset guid=guid-dup (")));
            LogAssert.Expect(LogType.Error, "[AddressTeller] Apply aborted: the same asset has an entry in two or more Addressables groups at once. See the Console for details.");

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());

            AssertSingleConfirm("Added: 0 / Changed: 0 / Issues: 1");
            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(1, _abortedNotices.Count);
            Assert.AreEqual(DialogTitle, _abortedNotices[0].Title);
            Assert.AreEqual(
                "Apply was aborted because the same asset has an entry in two or more Addressables groups at once.\n\n" +
                "See the previous error(s) in the Console for details.\n\n" +
                "Fix the duplicate entries, then try again.",
                _abortedNotices[0].Message);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "重複検出時は無関係なアセットも書かれない。");
        }

        [Test]
        public void Run_AutoSnapshotSaveFails_ApplyChosen_AbortsWithLogsAndNotice()
        {
            // SnapshotFolder 直下に Auto サブフォルダと同名の「ファイル」を置き、保存を確実に失敗させる
            // （AddressTellerApplyFlowExecuteApplyTests と同じ手段）。
            File.WriteAllText(Path.Combine(_tempSnapshotRoot, "Auto"), "not a directory");
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = true;
            _confirmChoice = 0;

            LogAssert.Expect(LogType.Error, new Regex("AutoSnapshot: Failed to save auto snapshot"));
            LogAssert.Expect(LogType.Error, "[AddressTeller] ApplyAll aborted: failed to save the auto snapshot before Apply. See the previous error for details.");

            RunFlow(false, new[] { StubAssetPath }, new StubOnlyRule());

            AssertSingleConfirm("Added: 1 / Changed: 0");
            LogAssert.NoUnexpectedReceived();
            Assert.AreEqual(1, _abortedNotices.Count);
            Assert.AreEqual(DialogTitle, _abortedNotices[0].Title);
            Assert.AreEqual(
                "Apply All was aborted because the auto snapshot could not be saved before Apply.\n\n" +
                "See the previous error in the Console for details.\n\n" +
                "Fix the SnapshotFolder setting in Project Settings, or temporarily disable " +
                "\"Auto-snapshot before Apply\" and try again.",
                _abortedNotices[0].Message);
            Assert.IsNull(_settings.FindAssetEntry(GuidOf(StubAssetPath)), "スナップショットを保存できなければ書かない。");
        }
    }
}

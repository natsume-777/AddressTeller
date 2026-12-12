using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 自動化 API の読み取り系（Validate / ListUnmatchedAssets / PreviewAssets / PreviewGroup / PreviewRule / Explain /
    /// ListSnapshots / CompareSnapshots / CompareSnapshotWithCurrent）と RefreshAssetDatabase / GetLastResultJson の振る舞い。
    /// Editor の状態（Play 中・コンパイル中・インポート中）・Addressables 設定・ルールは <see cref="AutomationGuard"/> の
    /// シームで差し替え、実際の Editor の状態に左右されないようにする。結果がメニュー・CLI と同じ計算に基づくことは、
    /// 同じ入力で既存の入口を呼んだ結果と突き合わせて確かめる。
    /// </summary>
    public class AddressTellerAutomationReadTests : AddressTellerOperationDialogFixture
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

        /// <summary>StubFolder 配下のアセットを、存在しないグループへ入れようとするルール（GroupNotFound の問題を出す）。</summary>
        private sealed class MissingGroupRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("NoSuchGroup")
                    .Where(Match.InFolder(StubFolder))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>StubFolder を宣言し、名前が "Match" で始まるアセットだけにアドレスを付けるルール。</summary>
        private sealed class MatchPrefixRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group(StubGroupName)
                    .Where(Match.InFolder(StubFolder).And(ctx => ctx.FileNameWithoutExtension.StartsWith("Match", StringComparison.Ordinal)))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>StubFolder 配下のアセットを GroupDefault() のグループへ入れるルール（書き込み可能なグループが無いと解決できない）。</summary>
        private sealed class GroupDefaultStubRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.GroupDefault()
                    .Where(Match.InFolder(StubFolder))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        private static readonly System.Text.RegularExpressions.Regex DefaultGroupUnavailableWarning =
            new System.Text.RegularExpressions.Regex(@"The default group could not be resolved because there is no writable Addressables group");

        private bool _playing;
        private bool _compiling;
        private bool _compilationFailed;
        private bool _updating;
        private int _refreshCalls;
        private Action _refreshEffect;
        private IReadOnlyList<AddressRuleBase> _rules = Array.Empty<AddressRuleBase>();
        private IReadOnlyList<AddressRuleBase> _allRules = Array.Empty<AddressRuleBase>();
        private string _resultFilePath;

        private Func<bool> _originalIsPlaying;
        private Func<bool> _originalIsCompiling;
        private Func<bool> _originalIsUpdating;
        private Func<bool> _originalScriptCompilationFailed;
        private Action _originalRefresh;
        private Func<UnityEditor.AddressableAssets.Settings.AddressableAssetSettings> _originalGetSettings;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectEnabled;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectAll;
        private string _originalResultFileOverride;
        private Action<IReadOnlyList<ValidationResult>, string, IReadOnlyList<string>> _originalShowResultWindow;

        [SetUp]
        public void SetUpAutomation()
        {
            _originalIsPlaying = AutomationGuard.s_isPlaying;
            _originalIsCompiling = AutomationGuard.s_isCompiling;
            _originalIsUpdating = AutomationGuard.s_isUpdating;
            _originalScriptCompilationFailed = AutomationGuard.s_scriptCompilationFailed;
            _originalRefresh = AutomationGuard.s_refresh;
            _originalGetSettings = AutomationGuard.s_getAddressableSettings;
            _originalCollectEnabled = AutomationGuard.s_collectEnabledRules;
            _originalCollectAll = AutomationGuard.s_collectAllRules;
            _originalResultFileOverride = LastOperationResultFile.s_pathOverride;
            _originalShowResultWindow = AddressTellerMenu.s_showResultWindow;

            _playing = false;
            _compiling = false;
            _updating = false;
            _compilationFailed = false;
            _refreshCalls = 0;
            _refreshEffect = null;
            _rules = Array.Empty<AddressRuleBase>();
            _allRules = null;

            // 結果ファイルはスナップショット保存先の外（保存先の列挙に混ざらない場所）の一時パスへ向ける。
            _resultFilePath = Path.Combine(Path.GetTempPath(), $"AddressTellerAutomationReadTests_{Guid.NewGuid():N}.json");

            AutomationGuard.s_isPlaying = () => _playing;
            AutomationGuard.s_isCompiling = () => _compiling;
            AutomationGuard.s_isUpdating = () => _updating;
            AutomationGuard.s_scriptCompilationFailed = () => _compilationFailed;
            AutomationGuard.s_refresh = () =>
            {
                _refreshCalls++;
                _refreshEffect?.Invoke();
            };
            AutomationGuard.s_getAddressableSettings = () => Settings;
            AutomationGuard.s_collectEnabledRules = () => _rules;
            AutomationGuard.s_collectAllRules = () => _allRules ?? _rules;
            LastOperationResultFile.s_pathOverride = _resultFilePath;
        }

        [TearDown]
        public void TearDownAutomation()
        {
            AutomationGuard.s_isPlaying = _originalIsPlaying;
            AutomationGuard.s_isCompiling = _originalIsCompiling;
            AutomationGuard.s_isUpdating = _originalIsUpdating;
            AutomationGuard.s_scriptCompilationFailed = _originalScriptCompilationFailed;
            AutomationGuard.s_refresh = _originalRefresh;
            AutomationGuard.s_getAddressableSettings = _originalGetSettings;
            AutomationGuard.s_collectEnabledRules = _originalCollectEnabled;
            AutomationGuard.s_collectAllRules = _originalCollectAll;
            LastOperationResultFile.s_pathOverride = _originalResultFileOverride;
            AddressTellerMenu.s_showResultWindow = _originalShowResultWindow;

            if (_resultFilePath != null && File.Exists(_resultFilePath)) File.Delete(_resultFilePath);
        }

        // ---------------------------------------------------------------------------------
        // ヘルパー
        // ---------------------------------------------------------------------------------

        private sealed class Operation
        {
            public string Name;
            public Func<AddressTellerOperationResult> Call;
            public bool NeedsAddressables;
            public bool NeedsSettings = true;
        }

        /// <summary>結果を返す全操作（読み取り系 9 つと RefreshAssetDatabase）。引数は前提の確認で止まる検証用の値。</summary>
        private static List<Operation> AllOperations()
        {
            const string asset = "Assets/NotThere.prefab";
            return new List<Operation>
            {
                new Operation { Name = "Validate", Call = () => AddressTellerAutomation.Validate(), NeedsAddressables = true },
                new Operation { Name = "ListUnmatchedAssets", Call = () => AddressTellerAutomation.ListUnmatchedAssets(), NeedsAddressables = true },
                new Operation { Name = "PreviewAssets", Call = () => AddressTellerAutomation.PreviewAssets(new[] { asset }), NeedsAddressables = true },
                new Operation { Name = "PreviewGroup", Call = () => AddressTellerAutomation.PreviewGroup("Group"), NeedsAddressables = true },
                new Operation { Name = "PreviewRule", Call = () => AddressTellerAutomation.PreviewRule("Rule"), NeedsAddressables = true },
                new Operation { Name = "Explain", Call = () => AddressTellerAutomation.Explain(new[] { asset }), NeedsAddressables = true },
                new Operation { Name = "ListSnapshots", Call = () => AddressTellerAutomation.ListSnapshots(), NeedsAddressables = false },
                new Operation { Name = "CompareSnapshots", Call = () => AddressTellerAutomation.CompareSnapshots("a", "b"), NeedsAddressables = false },
                new Operation { Name = "CompareSnapshotWithCurrent", Call = () => AddressTellerAutomation.CompareSnapshotWithCurrent("a"), NeedsAddressables = true },
                new Operation { Name = "RefreshAssetDatabase", Call = () => AddressTellerAutomation.RefreshAssetDatabase(), NeedsAddressables = false, NeedsSettings = false },
            };
        }

        private static string IssueKey(string status, string path, string message) => $"{status}|{path}|{message}";

        private string WriteSnapshot(string folder, string fileName, string capturedAtIso, params SnapshotEntry[] entries)
        {
            Directory.CreateDirectory(folder);
            var snapshot = new AddressTellerSnapshot { CapturedAtIso = capturedAtIso, SchemaVersion = AddressTellerSnapshotService.CurrentSchemaVersion };
            snapshot.Entries.AddRange(entries);
            var path = Path.Combine(folder, fileName);
            File.WriteAllText(path, snapshot.ToJson());
            return Path.GetFullPath(path);
        }

        private static int CountOpenAddressTellerWindows()
            => Resources.FindObjectsOfTypeAll<EditorWindow>()
                .Count(w => w is AddressTellerResultWindow || w is AddressTellerExplainWindow || w is AddressTellerSnapshotManagerWindow);

        // ---------------------------------------------------------------------------------
        // 前提違反は Refused（例外を投げない）
        // ---------------------------------------------------------------------------------

        [Test]
        public void AllOperations_RefuseInPlayMode()
        {
            _playing = true;

            foreach (var op in AllOperations())
            {
                var result = op.Call();
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, op.Name);
                Assert.AreEqual(AddressTellerRefusalReasons.PlayMode, result.RefusalReason, op.Name);
                Assert.AreEqual(op.Name, result.Operation);
                StringAssert.Contains("Play Mode", result.Message, op.Name);
            }

            Assert.AreEqual(0, _refreshCalls, "Play 中は Refresh を呼ばない。");
        }

        [Test]
        public void AllOperations_RefuseWhileCompiling()
        {
            _compiling = true;

            foreach (var op in AllOperations())
            {
                var result = op.Call();
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, op.Name);
                Assert.AreEqual(AddressTellerRefusalReasons.Compiling, result.RefusalReason, op.Name);
            }

            Assert.AreEqual(0, _refreshCalls);
        }

        [Test]
        public void AllOperations_RefuseWhileUpdating()
        {
            _updating = true;

            foreach (var op in AllOperations())
            {
                var result = op.Call();
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, op.Name);
                Assert.AreEqual(AddressTellerRefusalReasons.Updating, result.RefusalReason, op.Name);
            }

            Assert.AreEqual(0, _refreshCalls);
        }

        [Test]
        public void OperationsThatNeedAddressables_RefuseWhenItsSettingsAreMissing()
        {
            AutomationGuard.s_getAddressableSettings = () => null;

            foreach (var op in AllOperations().Where(o => o.NeedsAddressables))
            {
                var result = op.Call();
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, op.Name);
                Assert.AreEqual(AddressTellerRefusalReasons.AddressablesNotConfigured, result.RefusalReason, op.Name);
            }
        }

        [Test]
        public void OperationsThatDoNotNeedAddressables_DoNotRefuseForItsAbsence()
        {
            AutomationGuard.s_getAddressableSettings = () => null;

            var list = AddressTellerAutomation.ListSnapshots();
            Assert.AreEqual(AddressTellerOutcomes.Executed, list.Outcome);

            var compare = AddressTellerAutomation.CompareSnapshots("a", "b");
            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, compare.RefusalReason, "Addressables が無くても引数の検査まで進む。");
        }

        [Test]
        public void AllOperationsThatNeedSettings_RefuseWhenTheSettingsFileIsBroken()
        {
            File.WriteAllText(AddressTellerSettingsAsset.AbsoluteFilePath, "not a settings file");
            AddressTellerSettingsAsset.ResetInMemoryState();

            foreach (var op in AllOperations().Where(o => o.NeedsSettings))
            {
                var result = op.Call();
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, op.Name);
                Assert.AreEqual(AddressTellerRefusalReasons.SettingsLoadFailed, result.RefusalReason, op.Name);
                Assert.IsNotEmpty(result.Message, op.Name);
            }
        }

        [Test]
        public void Validate_BrokenLedger_IsRefusedAsLedgerLoadFailed()
        {
            File.WriteAllText(AddressTellerLabelLedger.AbsoluteFilePath, "not a ledger");
            AddressTellerLabelLedger.ResetInMemoryState();

            var result = AddressTellerAutomation.Validate();

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.LedgerLoadFailed, result.RefusalReason);
            StringAssert.Contains("label ledger", result.Message);
        }

        [Test]
        public void AllOperations_RefuseWhenCalledWhileAnotherOperationIsRunning()
        {
            var inner = new List<(string Name, AddressTellerOperationResult Result)>();

            var outer = AutomationGuard.Run("Outer", AutomationRequirements.None, _ =>
            {
                foreach (var op in AllOperations())
                    inner.Add((op.Name, op.Call()));
                return AutomationResultConverter.Finish(AutomationResultConverter.Begin("Outer"));
            });

            Assert.AreEqual(10, inner.Count);
            foreach (var (name, result) in inner)
            {
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, name);
                Assert.AreEqual(AddressTellerRefusalReasons.Reentrant, result.RefusalReason, name);
            }

            Assert.AreEqual(0, _refreshCalls);
            Assert.IsFalse(AutomationGuard.IsRunning, "本体が終わったら再入のガードは外れる。");
            Assert.AreEqual("Outer", outer.Operation);
        }

        [Test]
        public void Run_BodyThrows_BecomesFailedAndIsLogged_AndTheGuardIsReleased()
        {
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("kaboom"));

            var result = AutomationGuard.Run("Throwing", AutomationRequirements.None,
                _ => throw new InvalidOperationException("kaboom"));

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            Assert.AreEqual("Throwing", result.Operation);
            StringAssert.Contains("kaboom", result.Message);
            Assert.IsFalse(AutomationGuard.IsRunning);
            Assert.AreEqual(AddressTellerOutcomes.Executed, AddressTellerAutomation.ListSnapshots().Outcome, "失敗の後も次の呼び出しが通る。");
        }

        [Test]
        public void Result_HasStartedBeforeFinished_AndIdentity()
        {
            var result = AddressTellerAutomation.ListSnapshots();

            Assert.AreEqual("ListSnapshots", result.Operation);
            Assert.AreEqual(AddressTellerOperationResult.CurrentSchemaVersion, result.SchemaVersion);
            Assert.IsNotEmpty(result.OperationId);
            Assert.IsEmpty(result.PlanId, "読み取り系は PlanId を持たない。");
            Assert.IsEmpty(result.RequestedPlanId);
            Assert.LessOrEqual(DateTime.Parse(result.StartedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind),
                DateTime.Parse(result.FinishedAtUtc, null, System.Globalization.DateTimeStyles.RoundtripKind));
            Assert.AreEqual(System.Diagnostics.Process.GetCurrentProcess().Id, result.EditorPid);
        }

        // ---------------------------------------------------------------------------------
        // 書かない・開かない
        // ---------------------------------------------------------------------------------

        /// <summary>「何も書かない」の検査に使う、Addressables・設定・ファイルの状態の記録。比べやすいよう文字列にする。</summary>
        private sealed class StateRecord
        {
            public string Entries;
            public string Groups;
            public string Labels;
            public string DefaultGroupGuid;
            public bool SettingsDirty;
            public string SettingsFile;
            public string LedgerFile;
            public string SnapshotFiles;
            public int WindowCount;
        }

        private static readonly DateTime LongAgo = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>
        /// 設定ファイル・台帳ファイル・スナップショットの更新時刻を遠い過去へ戻す。記録の前に 1 回呼ぶと、
        /// 読み取りの途中で書き込みがあれば、書き込み時刻が新しくなって差として見える（更新時刻の刻みが粗くても見逃さない）。
        /// </summary>
        private void AgeFiles()
        {
            var files = new List<string> { AddressTellerSettingsAsset.AbsoluteFilePath, AddressTellerLabelLedger.AbsoluteFilePath };
            if (Directory.Exists(SnapshotRoot)) files.AddRange(Directory.GetFiles(SnapshotRoot, "*", SearchOption.AllDirectories));
            foreach (var file in files.Where(File.Exists))
                File.SetLastWriteTimeUtc(file, LongAgo);
        }

        private static string FileStamp(string path)
            => File.Exists(path) ? $"{new FileInfo(path).Length}:{File.GetLastWriteTimeUtc(path).Ticks}" : "absent";

        private StateRecord RecordState()
        {
            string defaultGroupGuid;
            var so = new SerializedObject(Settings);
            try
            {
                defaultGroupGuid = so.FindProperty("m_DefaultGroup").stringValue;
            }
            finally
            {
                so.Dispose();
            }

            var snapshotFiles = Directory.Exists(SnapshotRoot)
                ? Directory.GetFiles(SnapshotRoot, "*", SearchOption.AllDirectories)
                    .Select(f => $"{Path.GetRelativePath(SnapshotRoot, f)}:{FileStamp(f)}")
                    .OrderBy(f => f, StringComparer.Ordinal)
                : Enumerable.Empty<string>();

            return new StateRecord
            {
                Entries = string.Join("\n", AddressTellerSnapshotService.Capture(Settings).Entries.Select(PlanFingerprint.DescribeEntry)),
                // グループの並びは Addressables が GUID 順に並べ替えるため、並びに依存しない形で比べる。
                Groups = string.Join("|", Settings.groups.Where(g => g != null).OrderBy(g => g.Guid, StringComparer.Ordinal).Select(g => g.Name + ":" + g.Guid)),
                Labels = string.Join("|", Settings.GetLabels().OrderBy(l => l, StringComparer.Ordinal)),
                DefaultGroupGuid = defaultGroupGuid,
                SettingsDirty = EditorUtility.IsDirty(Settings),
                SettingsFile = FileStamp(AddressTellerSettingsAsset.AbsoluteFilePath),
                LedgerFile = FileStamp(AddressTellerLabelLedger.AbsoluteFilePath),
                SnapshotFiles = string.Join("\n", snapshotFiles),
                WindowCount = CountOpenAddressTellerWindows(),
            };
        }

        private void AssertNothingWritten(StateRecord before)
        {
            var after = RecordState();
            Assert.AreEqual(before.Entries, after.Entries, "エントリが変わった。");
            Assert.AreEqual(before.Groups, after.Groups, "グループが増減した、または名前・GUID が変わった。");
            Assert.AreEqual(before.Labels, after.Labels, "ラベル定義が変わった。");
            Assert.AreEqual(before.DefaultGroupGuid, after.DefaultGroupGuid, "m_DefaultGroup が書き換えられた。");
            Assert.AreEqual(before.SettingsDirty, after.SettingsDirty, "Addressables の設定がダーティになった（または戻った）。");
            Assert.AreEqual(before.SettingsFile, after.SettingsFile, "AddressTeller の設定ファイルが書き換えられた。");
            Assert.AreEqual(before.LedgerFile, after.LedgerFile, "ラベル台帳ファイルが書き換えられた。");
            Assert.AreEqual(before.SnapshotFiles, after.SnapshotFiles, "スナップショットフォルダのファイルが増減・更新された。");
            Assert.AreEqual(before.WindowCount, after.WindowCount, "ウィンドウが増えた。");
            Assert.IsFalse(File.Exists(_resultFilePath), "読み取り系・Describe・GetLastResultJson は結果ファイルを書かない。");
            AssertNoDialogs();
        }

        /// <summary>結果を返す読み取り系の全操作（と Describe・GetLastResultJson）を 1 回ずつ呼ぶ。</summary>
        private List<AddressTellerOperationResult> RunEveryReadOperation(
            string assetPath, string groupName, string ruleClassName, string snapshotA, string snapshotB)
        {
            var results = new List<AddressTellerOperationResult>
            {
                AddressTellerAutomation.Validate(),
                AddressTellerAutomation.ListUnmatchedAssets(),
                AddressTellerAutomation.PreviewAssets(new[] { assetPath }),
                AddressTellerAutomation.PreviewGroup(groupName),
                AddressTellerAutomation.PreviewRule(ruleClassName),
                AddressTellerAutomation.Explain(new[] { assetPath }),
                AddressTellerAutomation.ListSnapshots(),
                AddressTellerAutomation.CompareSnapshots(snapshotA, snapshotB),
                AddressTellerAutomation.CompareSnapshotWithCurrent(snapshotA),
            };
            AddressTellerAutomation.Describe();
            AddressTellerAutomation.GetLastResultJson();
            return results;
        }

        [Test]
        public void ReadOperations_OpenNoDialogOrWindow_AndWriteNeitherAddressablesNorSettingsNorFiles()
        {
            var path = CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            _allRules = _rules;
            AddEntry(GuidOf(path), StubGroup, "Old", "KeepMe");

            var snapshotA = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_A.json", "2026-01-01T00:00:00.0000000Z");
            var snapshotB = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_B.json", "2026-01-02T00:00:00.0000000Z");

            var shown = 0;
            AddressTellerMenu.s_showResultWindow = (issues, title, unmatched) => shown++;
            AgeFiles();
            var before = RecordState();

            var results = RunEveryReadOperation(path, StubGroupName, typeof(StubFolderRule).FullName, snapshotA, snapshotB);

            foreach (var result in results)
                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{result.Operation}: {result.Message}");
            Assert.AreEqual(0, shown, "結果ウィンドウを開く入口が呼ばれた。");
            AssertNothingWritten(before);
        }

        [Test]
        public void ReadOperations_WithNoWritableGroupAndAGroupDefaultRule_WriteNothing()
        {
            var path = CreatePrefab("A.prefab");

            // 書き込み可能なグループが 0 個の構成にする: 基底が作った 2 グループを設定から外し、ReadOnly のグループだけを置く。
            // settings.DefaultGroup の getter はこの構成でグループを作って保存するので、読み取り系がそれを呼べばここで差になる。
            var detached = Settings.groups.Where(g => g != null).ToList();
            Settings.groups.Clear();
            Settings.CreateGroup("ReadOnlyGroup", false, true, false, null, typeof(BundledAssetGroupSchema));
            try
            {
                Assert.IsFalse(Settings.groups.Any(g => g != null && g.CanBeSetAsDefault()), "前提: 書き込み可能なグループが無い。");
                _rules = new AddressRuleBase[] { new GroupDefaultStubRule() };
                _allRules = _rules;

                var snapshotA = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_A.json", "2026-01-01T00:00:00.0000000Z");
                var snapshotB = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_B.json", "2026-01-02T00:00:00.0000000Z");
                AgeFiles();
                var before = RecordState();

                // 解決できない GroupDefault() は、評価のたびに警告を出す（回数は操作の内部の評価回数しだいなので固定しない）。
                // Warning は Unity のテストでは失敗にならないので、logMessageReceived で拾い、その警告以外が出たら落とす。
                var unexpectedLogs = new List<string>();
                Application.LogCallback onLog = (message, stackTrace, type) =>
                {
                    if (!(type == LogType.Warning && DefaultGroupUnavailableWarning.IsMatch(message)))
                        unexpectedLogs.Add($"{type}: {message}");
                };
                List<AddressTellerOperationResult> results;
                Application.logMessageReceived += onLog;
                try
                {
                    results = RunEveryReadOperation(path, "ReadOnlyGroup", typeof(GroupDefaultStubRule).FullName, snapshotA, snapshotB);
                }
                finally
                {
                    Application.logMessageReceived -= onLog;
                }

                foreach (var result in results)
                    Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{result.Operation}: {result.Message}");
                Assert.IsEmpty(unexpectedLogs, "想定した警告以外のログが出た。");
                Assert.IsTrue(results[0].Issues.Any(i => i.Status == nameof(ValidationStatus.DefaultGroupUnavailable)),
                    "前提: GroupDefault() が解決できない経路を通っている。");
                AssertNothingWritten(before);
            }
            finally
            {
                // 設定から外したグループは、基底の TearDown が破棄しないので、ここで破棄する。
                foreach (var group in detached)
                    UnityEngine.Object.DestroyImmediate(group, true);
            }
        }

        [Test]
        public void ReadOperations_WithAutoCreateMissingGroupsOn_ListTheGroupToCreate_AndCreateNothing()
        {
            AddressTellerSettings.AutoCreateMissingGroups = true;
            var path = CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new MissingGroupRule() };
            _allRules = _rules;
            AddEntry(GuidOf(path), StubGroup, "Old");

            var snapshotA = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_A.json", "2026-01-01T00:00:00.0000000Z");
            var snapshotB = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_B.json", "2026-01-02T00:00:00.0000000Z");
            AgeFiles();
            var before = RecordState();

            var results = RunEveryReadOperation(path, StubGroupName, typeof(MissingGroupRule).FullName, snapshotA, snapshotB);

            foreach (var result in results)
                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{result.Operation}: {result.Message}");
            foreach (var name in new[] { "Validate", "PreviewAssets", "PreviewGroup", "PreviewRule" })
            {
                var result = results.Single(r => r.Operation == name);
                Assert.IsTrue(result.Items.Any(i => i.Kind == "GroupToCreate" && i.Id == "NoSuchGroup"), $"{name}: 作成予定のグループが Items に載る。");
            }

            Assert.IsNull(Settings.FindGroup("NoSuchGroup"), "読み取りはグループを作らない。");
            AssertNothingWritten(before);
        }

        // ---------------------------------------------------------------------------------
        // Validate
        // ---------------------------------------------------------------------------------

        [Test]
        public void Validate_NoDifferenceNoProblem_CheckExitCodeIsZero_AsCheckCli()
        {
            var result = AddressTellerAutomation.Validate();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(ExpectedCheckExitCode(failOnUnmatched: false), result.Details.CheckExitCode);
            Assert.AreEqual(0, result.Details.CheckExitCode);
            Assert.AreEqual(0, result.Summary.IssueCount);
        }

        [Test]
        public void Validate_Drift_CheckExitCodeIsOne_AsCheckCli()
        {
            CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.Validate();

            Assert.AreEqual(ExpectedCheckExitCode(failOnUnmatched: false), result.Details.CheckExitCode);
            Assert.AreEqual(1, result.Details.CheckExitCode, "ルールを適用すると Addressables が変わる。");
        }

        [Test]
        public void Validate_Problem_CheckExitCodeIsTwo_AsCheckCli_AndTheIssueIsListed()
        {
            CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new MissingGroupRule() };

            var result = AddressTellerAutomation.Validate();

            Assert.AreEqual(ExpectedCheckExitCode(failOnUnmatched: false), result.Details.CheckExitCode);
            Assert.AreEqual(2, result.Details.CheckExitCode);
            Assert.GreaterOrEqual(result.Summary.IssueCount, 1);
            Assert.IsTrue(result.Issues.Any(i => i.Status == nameof(ValidationStatus.GroupNotFound)));
        }

        [Test]
        public void Validate_FailOnUnmatched_CheckExitCodeFollowsCheckCli()
        {
            CreatePrefab("MatchA.prefab");
            CreatePrefab("Other.prefab");
            _rules = new AddressRuleBase[] { new MatchPrefixRule() };

            var without = AddressTellerAutomation.Validate(failOnUnmatched: false);
            var with = AddressTellerAutomation.Validate(failOnUnmatched: true);

            Assert.AreEqual(ExpectedCheckExitCode(failOnUnmatched: false), without.Details.CheckExitCode);
            Assert.AreEqual(ExpectedCheckExitCode(failOnUnmatched: true), with.Details.CheckExitCode);
            Assert.AreEqual(1, without.Details.CheckExitCode);
            Assert.AreEqual(2, with.Details.CheckExitCode);
            Assert.AreEqual(1, with.Items.Count(i => i.Kind == "UnmatchedAsset" && i.Path.EndsWith("Other.prefab", StringComparison.Ordinal)));
        }

        [Test]
        public void Validate_IssuesMatchTheValidateMenuComputation()
        {
            CreatePrefab("A.prefab");
            CreatePrefab("B.prefab");
            _rules = new AddressRuleBase[] { new MissingGroupRule() };

            var result = AddressTellerAutomation.Validate();

            // メニューの Validate は ValidateAll の結果を使う。グループ作成予定の通知だけは、API では Items の GroupToCreate になる。
            var expected = AddressTellerService.ValidateAll(Settings, NullProgressReporter.Instance, _rules)
                .Where(i => i.Status != ValidationStatus.GroupWillBeCreated)
                .Select(i => IssueKey(i.Status.ToString(), i.Context?.Path ?? string.Empty, i.Message ?? string.Empty))
                .ToList();
            var actual = result.Issues.Select(i => IssueKey(i.Status, i.Path, i.Message)).ToList();

            Assert.GreaterOrEqual(expected.Count, 2, "検証が空では比べたことにならない。");
            CollectionAssert.AreEquivalent(expected, actual);
        }

        [Test]
        public void Validate_DetailLimit_CutsTheArrayButKeepsTheTotals()
        {
            CreatePrefab("A.prefab");
            CreatePrefab("B.prefab");
            CreatePrefab("C.prefab");
            _rules = new AddressRuleBase[] { new MissingGroupRule() };

            var result = AddressTellerAutomation.Validate(detailLimit: 1);

            Assert.AreEqual(1, result.Issues.Count);
            Assert.IsTrue(result.Truncated);
            Assert.GreaterOrEqual(result.Summary.IssueCount, 3, "件数は全件。");
        }

        [Test]
        public void Validate_PlannedChanges_HoldTheChangeTheRulesWouldMake_AndAreCutAtDetailLimit()
        {
            CreatePrefab("A.prefab");
            CreatePrefab("B.prefab");
            CreatePrefab("C.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.Validate(detailLimit: 2);

            var expected = AddressTellerSnapshotService.BuildPredictedSnapshot(Settings, AssetDatabase.GetAllAssetPaths(), _rules, isFullScan: true);
            Assert.AreEqual(3, expected.Diff.Added.Count, "前提: ルールを適用すると 3 件追加される。");
            Assert.AreEqual(expected.Diff.Added.Count, result.PlannedChanges.AddedCount, "件数は全件。");
            Assert.AreEqual(expected.Diff.Removed.Count, result.PlannedChanges.RemovedCount);
            Assert.AreEqual(expected.Diff.Changed.Count, result.PlannedChanges.ChangedCount);
            Assert.AreEqual(2, result.PlannedChanges.Entries.Count, "Entries は detailLimit で切る。");
            Assert.IsTrue(result.Truncated);
        }

        [Test]
        public void Validate_NegativeDetailLimit_IsTreatedAsZero()
        {
            CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new MissingGroupRule() };

            var result = AddressTellerAutomation.Validate(detailLimit: -5);

            Assert.IsEmpty(result.Issues);
            Assert.IsTrue(result.Truncated);
            Assert.GreaterOrEqual(result.Summary.IssueCount, 1);
        }

        /// <summary>
        /// CheckCLI が実際に返す終了コード。CheckCLI と同じ計算（全アセット、フルスキャン）の結果を、CheckCLI の報告の入口
        /// （ReportCheckResult）へ渡し、s_exitCli に届いた値を取る。判定の関数を直接呼ぶのではなく、入口の配線ごと比べる。
        /// </summary>
        private int ExpectedCheckExitCode(bool failOnUnmatched)
        {
            var dryRun = AddressTellerSnapshotService.BuildPredictedSnapshot(Settings, AssetDatabase.GetAllAssetPaths(), _rules, isFullScan: true);
            var args = failOnUnmatched ? new[] { "-addressTellerFailOnUnmatched" } : new string[0];
            Assert.IsTrue(AddressTellerCliArgs.TryParse(args, out var cliArgs, out var parseError), parseError);

            int? exitCode = null;
            var originalExit = AddressTellerMenu.s_exitCli;
            var originalIgnore = LogAssert.ignoreFailingMessages;
            AddressTellerMenu.s_exitCli = code => exitCode = code;
            // ReportCheckResult は結果の中身しだいでログ（Log・Warning・Error）を出す。ここで見たいのは終了コードだけ。
            LogAssert.ignoreFailingMessages = true;
            try
            {
                AddressTellerMenu.ReportCheckResult(dryRun, cliArgs, Settings);
            }
            finally
            {
                LogAssert.ignoreFailingMessages = originalIgnore;
                AddressTellerMenu.s_exitCli = originalExit;
            }

            Assert.IsTrue(exitCode.HasValue, "ReportCheckResult は終了コードを返すはず。");
            return exitCode.Value;
        }

        // ---------------------------------------------------------------------------------
        // ListUnmatchedAssets
        // ---------------------------------------------------------------------------------

        [Test]
        public void ListUnmatchedAssets_ListsTheAssetsNoRuleMatched_AsTheMenuDoes()
        {
            CreatePrefab("MatchA.prefab");
            var orphan = CreatePrefab("Orphan.prefab");
            _rules = new AddressRuleBase[] { new MatchPrefixRule() };

            var result = AddressTellerAutomation.ListUnmatchedAssets();

            var expected = new List<string>();
            AddressTellerService.ValidateAllCollectingUnmatched(Settings, _rules, expected);
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            CollectionAssert.AreEqual(new[] { orphan }, expected, "前提: メニューの計算でも 1 件。");
            CollectionAssert.AreEqual(expected, result.Items.Select(i => i.Path).ToList());
            Assert.IsTrue(result.Items.All(i => i.Kind == "UnmatchedAsset"));
            Assert.AreEqual(1, result.Summary.ItemCount);
            CollectionAssert.IsEmpty(result.Cautions);
        }

        [Test]
        public void ListUnmatchedAssets_WhenARuleCouldNotBeConfigured_SaysTheListIsIncomplete()
        {
            CreatePrefab("Orphan.prefab");
            _rules = new AddressRuleBase[] { new MatchPrefixRule(), new ThrowingConfigureRule() };
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(System.Text.RegularExpressions.Regex.Escape(
                "[AddressTeller] ThrowingConfigureRule.Configure() threw and will be skipped: InvalidOperationException: boom")));

            var result = AddressTellerAutomation.ListUnmatchedAssets();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("incomplete")));
        }

        // ---------------------------------------------------------------------------------
        // PreviewAssets / PreviewGroup / PreviewRule
        // ---------------------------------------------------------------------------------

        [Test]
        public void PreviewAssets_FileResultMatchesTheScopedPreviewComputation_AndHasNoPlanId()
        {
            var path = CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.PreviewAssets(new[] { path });

            var expected = AddressTellerSnapshotService.BuildPredictedSnapshot(Settings, new[] { path }, _rules);
            Assert.AreEqual(1, expected.Diff.Added.Count, "前提: メニューの計算でも 1 件追加。");
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsEmpty(result.PlanId);
            Assert.AreEqual(expected.Diff.Added.Count, result.PlannedChanges.AddedCount);
            Assert.AreEqual(expected.Diff.Changed.Count, result.PlannedChanges.ChangedCount);
            Assert.AreEqual(expected.Diff.Removed.Count, result.PlannedChanges.RemovedCount);
            Assert.AreEqual(GuidOf(path), result.PlannedChanges.Entries.Single().Guid);
            Assert.AreEqual("A", result.PlannedChanges.Entries.Single().After.Address);
            Assert.AreEqual(StubGroupName, result.PlannedChanges.Entries.Single().After.GroupName);
        }

        [Test]
        public void PreviewAssets_Folder_IsExpandedToTheAssetsBelow()
        {
            CreatePrefab("A.prefab");
            CreatePrefab("B.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.PreviewAssets(new[] { StubFolder });

            Assert.AreEqual(2, result.PlannedChanges.AddedCount);
        }

        [Test]
        public void PreviewAssets_AcceptsBackslashesAndTrailingSeparator()
        {
            var path = CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.PreviewAssets(new[] { path.Replace('/', '\\'), StubFolder + "/" });

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(1, result.PlannedChanges.AddedCount);
        }

        [Test]
        public void PreviewAssets_OutOfScopePaths_AreRefusedAsPathOutOfScope()
        {
            var bad = new[]
            {
                new[] { "../outside.prefab" },
                new[] { "C:/Windows/notepad.exe" },
                new[] { "Library/ArtifactDB" },
                new[] { "Assets/../ProjectSettings/ProjectVersion.txt" },
                new[] { "Assets//Double.prefab" },
                new[] { "" },
                new string[0],
            };

            foreach (var paths in bad)
            {
                var result = AddressTellerAutomation.PreviewAssets(paths);
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, string.Join(",", paths));
                Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason, string.Join(",", paths));
            }

            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, AddressTellerAutomation.PreviewAssets(null).RefusalReason);
        }

        [Test]
        public void PreviewAssets_PathThatIsNotAnAsset_IsRefusedWithARefreshHint()
        {
            var result = AddressTellerAutomation.PreviewAssets(new[] { StubFolder + "/NotImportedYet.prefab" });

            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason);
            StringAssert.Contains("RefreshAssetDatabase", result.Message);
            StringAssert.Contains("NotImportedYet.prefab", result.Message);
        }

        [Test]
        public void PreviewAssets_DoesNotListUnmatchedAssets_LikeTheScopedMenuPreview()
        {
            CreatePrefab("MatchA.prefab");
            var orphan = CreatePrefab("Orphan.prefab");
            _rules = new AddressRuleBase[] { new MatchPrefixRule() };

            var result = AddressTellerAutomation.PreviewAssets(new[] { orphan, StubFolder });

            Assert.IsFalse(result.Items.Any(i => i.Kind == "UnmatchedAsset"));
        }

        [Test]
        public void PreviewGroup_EvaluatesTheCurrentMembersOfTheGroup()
        {
            var a = CreatePrefab("A.prefab");
            CreatePrefab("B.prefab");
            AddEntry(GuidOf(a), StubGroup, "Old");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.PreviewGroup(StubGroupName);

            var expected = AddressTellerSnapshotService.BuildPredictedSnapshot(Settings, new[] { a }, _rules);
            Assert.AreEqual(1, expected.Diff.Changed.Count, "前提: メンバーのアドレスが Old から A へ変わる。");
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(expected.Diff.Changed.Count, result.PlannedChanges.ChangedCount);
            Assert.AreEqual(0, result.PlannedChanges.AddedCount, "メンバーでない B は評価しない。");
            Assert.AreEqual("Old", result.PlannedChanges.Entries.Single().Before.Address);
            Assert.AreEqual("A", result.PlannedChanges.Entries.Single().After.Address);
        }

        [Test]
        public void PreviewGroup_UnknownOrEmptyName_IsRefusedAsInvalidArgument()
        {
            var unknown = AddressTellerAutomation.PreviewGroup("NoSuchGroup");
            var empty = AddressTellerAutomation.PreviewGroup("");

            Assert.AreEqual(AddressTellerRefusalReasons.InvalidArgument, unknown.RefusalReason);
            StringAssert.Contains("NoSuchGroup", unknown.Message);
            Assert.AreEqual(AddressTellerRefusalReasons.InvalidArgument, empty.RefusalReason);
        }

        [Test]
        public void PreviewGroup_MembersWhoseAssetPathCannotBeResolved_AreCountedInACaution()
        {
            var a = CreatePrefab("A.prefab");
            AddEntry(GuidOf(a), StubGroup, "Old");
            AddEntry(FakeGuid(1), StubGroup, "Ghost1");
            AddEntry(FakeGuid(2), StubGroup, "Ghost2");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.PreviewGroup(StubGroupName);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(1, result.PlannedChanges.ChangedCount, "パスが引けるメンバーは評価する。");
            Assert.IsTrue(result.Cautions.Any(c => c.StartsWith("2 member(s)", StringComparison.Ordinal) && c.Contains("RefreshAssetDatabase")),
                "外したメンバーの件数を伝える。");
        }

        [Test]
        public void PreviewGroup_WhenEveryMemberHasAPath_HasNoCaution()
        {
            var a = CreatePrefab("A.prefab");
            AddEntry(GuidOf(a), StubGroup, "Old");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.PreviewGroup(StubGroupName);

            CollectionAssert.IsEmpty(result.Cautions);
        }

        [Test]
        public void PreviewRule_PreviewsOnlyThatRule_AsTheMenuDoes()
        {
            CreatePrefab("A.prefab");
            _allRules = new AddressRuleBase[] { new StubFolderRule(), new MissingGroupRule() };
            _rules = _allRules;

            var result = AddressTellerAutomation.PreviewRule(typeof(StubFolderRule).FullName);

            var expected = AddressTellerSnapshotService.BuildPredictedSnapshot(
                Settings, AssetDatabase.GetAllAssetPaths(), new AddressRuleBase[] { new StubFolderRule() });
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(1, expected.Diff.Added.Count, "前提: このルールだけなら 1 件追加。");
            Assert.AreEqual(expected.Diff.Added.Count, result.PlannedChanges.AddedCount);
            Assert.AreEqual(0, result.Summary.IssueCount, "別ルールの GroupNotFound は混ざらない。");
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("Rule filtering")));
            Assert.IsFalse(result.Cautions.Any(c => c.Contains("disabled")));
        }

        [Test]
        public void PreviewRule_DisabledRule_IsPreviewedWithACaution()
        {
            CreatePrefab("A.prefab");
            _allRules = new AddressRuleBase[] { new StubFolderRule() };
            _rules = Array.Empty<AddressRuleBase>();
            AddressTellerSettings.SetRuleEnabled(typeof(StubFolderRule).FullName, false);

            var result = AddressTellerAutomation.PreviewRule(typeof(StubFolderRule).FullName);

            Assert.AreEqual(1, result.PlannedChanges.AddedCount);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("disabled")));
        }

        [Test]
        public void PreviewRule_UnknownName_IsRefusedAsInvalidArgument_AndListsRuleClassNames()
        {
            _allRules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.PreviewRule("No.Such.Rule");

            Assert.AreEqual(AddressTellerRefusalReasons.InvalidArgument, result.RefusalReason);
            StringAssert.Contains("No.Such.Rule", result.Message);
            StringAssert.Contains(typeof(StubFolderRule).FullName, result.Message);
        }

        // ---------------------------------------------------------------------------------
        // Explain
        // ---------------------------------------------------------------------------------

        [Test]
        public void Explain_MatchesTheExplainServiceForTheSameAssets()
        {
            var a = CreatePrefab("A.prefab");
            var b = CreatePrefab("B.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.Explain(new[] { b, a });

            var expected = AddressTellerExplainReportBuilder.Build(RuleExplainService.Explain(new[] { a, b }, Settings, _rules));
            var actual = new AddressTellerExplainReport { Assets = result.ExplainAssets };
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(2, result.Summary.ItemCount);
            Assert.AreEqual(expected.ToJson(), actual.ToJson());
            Assert.IsTrue(result.ExplainAssets.All(e => e.Rules.Count > 0));
        }

        [Test]
        public void Explain_RuleConfigureFailure_IsReportedInIssues()
        {
            var a = CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule(), new ThrowingConfigureRule() };
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(System.Text.RegularExpressions.Regex.Escape(
                "[AddressTeller] ThrowingConfigureRule.Configure() threw and will be skipped: InvalidOperationException: boom")));

            var result = AddressTellerAutomation.Explain(new[] { a });

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsTrue(result.Issues.Any(i => i.Status == nameof(ValidationStatus.RuleConfigureFailed)));
        }

        [Test]
        public void Explain_DetailLimit_CutsTheAssetsButKeepsTheTotal()
        {
            var a = CreatePrefab("A.prefab");
            var b = CreatePrefab("B.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.Explain(new[] { a, b }, detailLimit: 1);

            Assert.AreEqual(1, result.ExplainAssets.Count);
            Assert.IsTrue(result.Truncated);
            Assert.AreEqual(2, result.Summary.ItemCount);
        }

        [Test]
        public void Explain_Folder_IsExplainedAsOneAssetItself_AndNotExpanded()
        {
            var a = CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };

            var result = AddressTellerAutomation.Explain(new[] { StubFolder });

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(1, result.Summary.ItemCount);
            Assert.AreEqual(StubFolder, result.ExplainAssets.Single().Path);
            Assert.IsFalse(result.ExplainAssets.Any(e => e.Path == a), "フォルダの配下のアセットは説明しない。");
        }

        [Test]
        public void Explain_OutOfScopePath_IsRefused()
        {
            var result = AddressTellerAutomation.Explain(new[] { "ProjectSettings/ProjectVersion.txt" });

            Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason);
        }

        // ---------------------------------------------------------------------------------
        // スナップショット
        // ---------------------------------------------------------------------------------

        [Test]
        public void ListSnapshots_ListsManualAutoAndClear_NewestFirst_WithKinds()
        {
            var manual = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_M.json", "2026-01-02T00:00:00.0000000Z", SnapEntry(FakeGuid(1), "A", StubGroupName));
            var auto = WriteSnapshot(Path.Combine(SnapshotRoot, "Auto"), "AddressTellerSnapshot_Auto.json", "2026-01-03T00:00:00.0000000Z");
            var clear = WriteSnapshot(Path.Combine(SnapshotRoot, "Clear"), "AddressTellerSnapshot_Clear.json", "2026-01-01T00:00:00.0000000Z");

            var result = AddressTellerAutomation.ListSnapshots();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            CollectionAssert.AreEqual(new[] { auto, manual, clear }, result.Snapshots.Select(s => s.Path).ToList());
            CollectionAssert.AreEqual(new[] { "Auto", "Manual", "Clear" }, result.Snapshots.Select(s => s.Kind).ToList());
            Assert.AreEqual(1, result.Snapshots.Single(s => s.Path == manual).EntryCount);
            Assert.AreEqual(3, result.Summary.ItemCount);
        }

        [Test]
        public void ListSnapshots_ListsOnlyFilesTheCompareOperationsAccept()
        {
            var manual = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_M.json", "2026-01-02T00:00:00.0000000Z");
            var auto = WriteSnapshot(Path.Combine(SnapshotRoot, "Auto"), "AddressTellerSnapshot_Auto.json", "2026-01-03T00:00:00.0000000Z");
            var broken = Path.Combine(SnapshotRoot, "AddressTellerSnapshot_Broken.json");
            File.WriteAllText(broken, "not json");

            // 命名規則に合わないファイル。中身が正しいスナップショットでも、Compare は受け付けない。
            var notes = WriteSnapshot(SnapshotRoot, "notes.json", "2026-01-04T00:00:00.0000000Z");
            var other = WriteSnapshot(Path.Combine(SnapshotRoot, "Auto"), "backup.json", "2026-01-05T00:00:00.0000000Z");

            var result = AddressTellerAutomation.ListSnapshots();

            var listed = result.Snapshots.Select(s => s.Path).ToList();
            CollectionAssert.AreEquivalent(new[] { manual, auto, broken }, listed);
            CollectionAssert.DoesNotContain(listed, notes);
            CollectionAssert.DoesNotContain(listed, other);
            Assert.AreEqual(3, result.Summary.ItemCount, "件数も絞った後の数。");

            foreach (var snapshot in result.Snapshots)
            {
                var withCurrent = AddressTellerAutomation.CompareSnapshotWithCurrent(snapshot.Path);
                var pair = AddressTellerAutomation.CompareSnapshots(snapshot.Path, snapshot.Path);
                Assert.AreNotEqual(AddressTellerRefusalReasons.PathOutOfScope, withCurrent.RefusalReason, snapshot.Path);
                Assert.AreNotEqual(AddressTellerRefusalReasons.PathOutOfScope, pair.RefusalReason, snapshot.Path);
                if (string.IsNullOrEmpty(snapshot.LoadError))
                {
                    Assert.AreEqual(AddressTellerOutcomes.Executed, withCurrent.Outcome, snapshot.Path);
                    Assert.AreEqual(AddressTellerOutcomes.Executed, pair.Outcome, snapshot.Path);
                }
                else
                {
                    Assert.AreEqual(AddressTellerRefusalReasons.SnapshotLoadFailed, withCurrent.RefusalReason, "読めないファイルは読み込みの失敗として断られる。");
                }
            }
        }

        [Test]
        public void ListSnapshots_IncludeAutoFalse_LeavesOutTheAutomaticSnapshots()
        {
            var manual = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_M.json", "2026-01-02T00:00:00.0000000Z");
            WriteSnapshot(Path.Combine(SnapshotRoot, "Auto"), "AddressTellerSnapshot_Auto.json", "2026-01-03T00:00:00.0000000Z");

            var result = AddressTellerAutomation.ListSnapshots(includeAuto: false);

            CollectionAssert.AreEqual(new[] { manual }, result.Snapshots.Select(s => s.Path).ToList());
        }

        [Test]
        public void ListSnapshots_DetailLimit_CutsTheListButKeepsTheTotal()
        {
            WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_1.json", "2026-01-01T00:00:00.0000000Z");
            WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_2.json", "2026-01-02T00:00:00.0000000Z");

            var result = AddressTellerAutomation.ListSnapshots(detailLimit: 1);

            Assert.AreEqual(1, result.Snapshots.Count);
            Assert.IsTrue(result.Truncated);
            Assert.AreEqual(2, result.Summary.ItemCount);
            StringAssert.EndsWith("AddressTellerSnapshot_2.json", result.Snapshots[0].Path, "新しい方が残る。");
        }

        [Test]
        public void ListSnapshots_UnreadableFile_IsListedWithItsLoadError()
        {
            File.WriteAllText(Path.Combine(SnapshotRoot, "AddressTellerSnapshot_Broken.json"), "not json");

            var result = AddressTellerAutomation.ListSnapshots();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsNotEmpty(result.Snapshots.Single().LoadError);
        }

        [Test]
        public void ListSnapshots_NoSnapshotFolder_IsAnEmptyList()
        {
            Directory.Delete(SnapshotRoot, true);

            var result = AddressTellerAutomation.ListSnapshots();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsEmpty(result.Snapshots);
            Assert.AreEqual(0, result.Summary.ItemCount);
        }

        [Test]
        public void CompareSnapshots_ReturnsTheChangeFromTheFirstToTheSecond()
        {
            var before = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_Before.json", "2026-01-01T00:00:00.0000000Z",
                SnapEntry(FakeGuid(1), "Same", StubGroupName),
                SnapEntry(FakeGuid(2), "Old", StubGroupName),
                SnapEntry(FakeGuid(3), "Gone", StubGroupName));
            var after = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_After.json", "2026-01-02T00:00:00.0000000Z",
                SnapEntry(FakeGuid(1), "Same", StubGroupName),
                SnapEntry(FakeGuid(2), "New", StubGroupName),
                SnapEntry(FakeGuid(4), "Fresh", StubGroupName));

            var result = AddressTellerAutomation.CompareSnapshots(before, after);

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(1, result.PlannedChanges.AddedCount);
            Assert.AreEqual(1, result.PlannedChanges.RemovedCount);
            Assert.AreEqual(1, result.PlannedChanges.ChangedCount);
            CollectionAssert.AreEqual(new[] { before, after }, result.Snapshots.Select(s => s.Path).ToList());
            var changed = result.PlannedChanges.Entries.Single(e => e.ChangeType == "Changed");
            Assert.AreEqual("Old", changed.Before.Address);
            Assert.AreEqual("New", changed.After.Address);
        }

        [Test]
        public void CompareSnapshots_PathsOutsideTheFolderOrBreakingTheNamingRule_AreRefusedAsPathOutOfScope()
        {
            var inside = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_In.json", "2026-01-01T00:00:00.0000000Z");
            var outsideFolder = Path.Combine(Path.GetTempPath(), "AddressTellerAutomationOutside_" + Guid.NewGuid().ToString("N"));
            var outside = WriteSnapshot(outsideFolder, "AddressTellerSnapshot_Out.json", "2026-01-01T00:00:00.0000000Z");
            var wrongName = Path.Combine(SnapshotRoot, "notes.json");
            File.WriteAllText(wrongName, "{}");
            var traversal = Path.Combine(SnapshotRoot, "..", Path.GetFileName(outsideFolder), "AddressTellerSnapshot_Out.json");

            try
            {
                foreach (var bad in new[] { outside, wrongName, traversal, "", Path.Combine(SnapshotRoot, "AddressTellerSnapshot_X.txt") })
                {
                    var result = AddressTellerAutomation.CompareSnapshots(inside, bad);
                    Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, bad);
                    Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, result.RefusalReason, bad);

                    var reversed = AddressTellerAutomation.CompareSnapshots(bad, inside);
                    Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, reversed.RefusalReason, bad);

                    var withCurrent = AddressTellerAutomation.CompareSnapshotWithCurrent(bad);
                    Assert.AreEqual(AddressTellerRefusalReasons.PathOutOfScope, withCurrent.RefusalReason, bad);
                }
            }
            finally
            {
                Directory.Delete(outsideFolder, true);
            }
        }

        [Test]
        public void CompareSnapshots_UnreadableOrMissingFile_IsRefusedAsSnapshotLoadFailed()
        {
            var good = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_Good.json", "2026-01-01T00:00:00.0000000Z");
            var broken = Path.Combine(SnapshotRoot, "AddressTellerSnapshot_Broken.json");
            File.WriteAllText(broken, "not json");
            var missing = Path.Combine(SnapshotRoot, "AddressTellerSnapshot_Missing.json");

            foreach (var bad in new[] { broken, missing })
            {
                var result = AddressTellerAutomation.CompareSnapshots(good, bad);
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, bad);
                Assert.AreEqual(AddressTellerRefusalReasons.SnapshotLoadFailed, result.RefusalReason, bad);
                Assert.IsNotEmpty(result.Message);
            }
        }

        [Test]
        public void CompareSnapshotWithCurrent_ReturnsTheChangeFromTheSnapshotToTheCurrentState()
        {
            AddEntry(FakeGuid(1), StubGroup, "Kept");
            var snapshot = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_Then.json", "2026-01-01T00:00:00.0000000Z",
                SnapEntry(FakeGuid(1), "Kept", StubGroupName),
                SnapEntry(FakeGuid(2), "WasThere", StubGroupName));
            AddEntry(FakeGuid(3), StubGroup, "NewSince");

            var result = AddressTellerAutomation.CompareSnapshotWithCurrent(snapshot);

            var expected = AddressTellerSnapshotService.Diff(
                AddressTellerSnapshot.FromJson(File.ReadAllText(snapshot)), AddressTellerSnapshotService.Capture(Settings));
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.AreEqual(1, expected.Added.Count, "前提: 現在にだけある 1 件。");
            Assert.AreEqual(expected.Added.Count, result.PlannedChanges.AddedCount);
            Assert.AreEqual(expected.Removed.Count, result.PlannedChanges.RemovedCount);
            Assert.AreEqual(expected.Changed.Count, result.PlannedChanges.ChangedCount);
            Assert.AreEqual(snapshot, result.Snapshots.Single().Path);
        }

        [Test]
        public void CompareSnapshotWithCurrent_DuplicateEntries_AreRefusedAsDuplicateAssetEntry()
        {
            var snapshot = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_Then.json", "2026-01-01T00:00:00.0000000Z");
            AddEntry(FakeGuid(1), StubGroup, "A");
            DuplicateAssetEntryTestInjector.InjectDuplicateEntry(OtherGroup, FakeGuid(1), "B");

            var result = AddressTellerAutomation.CompareSnapshotWithCurrent(snapshot);

            Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome);
            Assert.AreEqual(AddressTellerRefusalReasons.DuplicateAssetEntry, result.RefusalReason);
            Assert.AreEqual(1, result.Summary.IssueCount);
        }

        // ---------------------------------------------------------------------------------
        // コンパイルに失敗したままの状態・ガードの外側の例外
        // ---------------------------------------------------------------------------------

        [Test]
        public void ResultsOfRuleEvaluatingOperations_WhenTheLastCompilationFailed_CarryACautionAboutOutdatedRules_AndTheOthersDoNot()
        {
            var path = CreatePrefab("A.prefab");
            _rules = new AddressRuleBase[] { new StubFolderRule() };
            _allRules = _rules;
            AddEntry(GuidOf(path), StubGroup, "Old");
            var snapshotA = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_A.json", "2026-01-01T00:00:00.0000000Z");
            var snapshotB = WriteSnapshot(SnapshotRoot, "AddressTellerSnapshot_B.json", "2026-01-02T00:00:00.0000000Z");
            _compilationFailed = true;

            var results = RunEveryReadOperation(path, StubGroupName, typeof(StubFolderRule).FullName, snapshotA, snapshotB);
            results.Add(AddressTellerAutomation.RefreshAssetDatabase());

            // ルールを評価する操作にだけ付く。スナップショットの一覧・比較と Refresh はルールを評価しないので付かない。
            var evaluating = new[] { "Validate", "ListUnmatchedAssets", "PreviewAssets", "PreviewGroup", "PreviewRule", "Explain" };
            var notEvaluating = new[] { "ListSnapshots", "CompareSnapshots", "CompareSnapshotWithCurrent", "RefreshAssetDatabase" };
            Assert.AreEqual(evaluating.Length + notEvaluating.Length, results.Count);
            foreach (var result in results)
            {
                Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome, $"{result.Operation}: {result.Message}");
                var hasCaution = result.Cautions.Any(c => c.Contains("compilation failed") && c.Contains("rules"));
                if (evaluating.Contains(result.Operation))
                    Assert.IsTrue(hasCaution, result.Operation);
                else
                {
                    CollectionAssert.Contains(notEvaluating, result.Operation);
                    Assert.IsFalse(hasCaution, result.Operation);
                }
            }
        }

        [Test]
        public void ResultsOfRefusedOperations_DoNotCarryTheOutdatedRulesCaution()
        {
            _compilationFailed = true;

            var scopeRefusal = AddressTellerAutomation.PreviewAssets(new[] { "../outside.prefab" });
            _playing = true;
            var playModeRefusal = AddressTellerAutomation.Validate();

            Assert.AreEqual(AddressTellerOutcomes.Refused, scopeRefusal.Outcome);
            Assert.AreEqual(AddressTellerOutcomes.Refused, playModeRefusal.Outcome);
            CollectionAssert.IsEmpty(scopeRefusal.Cautions);
            CollectionAssert.IsEmpty(playModeRefusal.Cautions);
        }

        [Test]
        public void Run_WhenAPreconditionCheckThrows_BecomesFailed_InsteadOfThrowing()
        {
            AutomationGuard.s_isPlaying = () => throw new InvalidOperationException("seam exploded");
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("seam exploded"));

            var result = AddressTellerAutomation.ListSnapshots();

            Assert.AreEqual(AddressTellerOutcomes.Failed, result.Outcome);
            Assert.AreEqual("ListSnapshots", result.Operation);
            StringAssert.Contains("seam exploded", result.Message);
            Assert.IsNotEmpty(result.StartedAtUtc);
            Assert.IsFalse(AutomationGuard.IsRunning);
        }

        // ---------------------------------------------------------------------------------
        // RefreshAssetDatabase
        // ---------------------------------------------------------------------------------

        [Test]
        public void RefreshAssetDatabase_CallsRefreshOnce_AndReportsNoCompilation()
        {
            var result = AddressTellerAutomation.RefreshAssetDatabase();

            Assert.AreEqual(1, _refreshCalls);
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsFalse(result.Details.CompilationStarted);
            Assert.IsFalse(result.Details.AutoApplyOnImport);
            Assert.IsFalse(result.WriteStarted);
            CollectionAssert.IsEmpty(result.Cautions);
        }

        [Test]
        public void RefreshAssetDatabase_WhenTheRefreshStartedCompilation_ReportsIt()
        {
            _refreshEffect = () => _compiling = true;

            var result = AddressTellerAutomation.RefreshAssetDatabase();

            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsTrue(result.Details.CompilationStarted);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("Compiling")));

            var next = AddressTellerAutomation.ListSnapshots();
            Assert.AreEqual(AddressTellerRefusalReasons.Compiling, next.RefusalReason, "コンパイルが始まったら、次の呼び出しは Compiling で断られる。");
        }

        [Test]
        public void RefreshAssetDatabase_WhenAutoApplyOnImportIsOn_ReportsItWithACaution()
        {
            AddressTellerSettings.PostprocessEnabled = true;

            var result = AddressTellerAutomation.RefreshAssetDatabase();

            Assert.IsTrue(result.Details.AutoApplyOnImport);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("Auto-apply on import")));
        }

        [Test]
        public void RefreshAssetDatabase_BrokenSettings_StillRefreshes_AndSaysAutoApplyDoesNotRun()
        {
            File.WriteAllText(AddressTellerSettingsAsset.AbsoluteFilePath, "not a settings file");
            AddressTellerSettingsAsset.ResetInMemoryState();

            var result = AddressTellerAutomation.RefreshAssetDatabase();

            Assert.AreEqual(1, _refreshCalls);
            Assert.AreEqual(AddressTellerOutcomes.Executed, result.Outcome);
            Assert.IsFalse(result.Details.AutoApplyOnImport);
            Assert.IsTrue(result.Cautions.Any(c => c.Contains("could not be loaded")));
        }

        [Test]
        public void RefreshAssetDatabase_DoesNotWriteTheResultFile()
        {
            AddressTellerAutomation.RefreshAssetDatabase();

            Assert.IsFalse(File.Exists(_resultFilePath));
        }

        // ---------------------------------------------------------------------------------
        // GetLastResultJson
        // ---------------------------------------------------------------------------------

        [Test]
        public void GetLastResultJson_NoFile_ReturnsAnEmptyString()
        {
            Assert.AreEqual(string.Empty, AddressTellerAutomation.GetLastResultJson());
        }

        [Test]
        public void GetLastResultJson_ReturnsTheFileAsIs_EvenForARunningResultOfAnotherEditor()
        {
            var running = new AddressTellerOperationResult
            {
                Operation = "ApplyAll",
                PlanId = "plan-1",
                RequestedPlanId = "plan-1",
                EditorPid = -1,
                WriteStarted = true,
                PreExecutionSnapshotPath = "C:/snapshots/Auto/AddressTellerSnapshot_1.json",
            };
            var json = running.ToJson();
            File.WriteAllText(_resultFilePath, json);

            var returned = AddressTellerAutomation.GetLastResultJson();

            Assert.AreEqual(json, returned);
            var parsed = AddressTellerOperationResult.FromJson(returned);
            Assert.AreNotEqual(System.Diagnostics.Process.GetCurrentProcess().Id, parsed.EditorPid, "別の Editor の Running と見分けられる。");
            Assert.IsEmpty(parsed.Outcome);
            Assert.IsEmpty(parsed.FinishedAtUtc);
        }

        [Test]
        public void GetLastResultJson_FileThatIsNotAResult_ReturnsAFailedResult()
        {
            foreach (var content in new[] { "not json at all", "{}", "{\"Outcome\":\"Executed\"}" })
            {
                File.WriteAllText(_resultFilePath, content);

                var returned = AddressTellerOperationResult.FromJson(AddressTellerAutomation.GetLastResultJson());

                Assert.AreEqual(AddressTellerOutcomes.Failed, returned.Outcome, content);
                Assert.AreEqual("GetLastResultJson", returned.Operation, content);
                Assert.IsNotEmpty(returned.Message, content);
            }
        }

        [Test]
        public void GetLastResultJson_EmptyOrNullFile_IsReportedAsNotAResult_NotAsANewerSchema()
        {
            foreach (var content in new[] { "", "null", "   " })
            {
                File.WriteAllText(_resultFilePath, content);

                var returned = AddressTellerOperationResult.FromJson(AddressTellerAutomation.GetLastResultJson());

                Assert.AreEqual(AddressTellerOutcomes.Failed, returned.Outcome, $"'{content}'");
                StringAssert.DoesNotContain("newer schema", returned.Message, $"'{content}'");
                Assert.IsNotEmpty(returned.Message, $"'{content}'");
            }
        }

        [Test]
        public void GetLastResultJson_ResultFromANewerSchema_ReturnsAFailedResult()
        {
            var newer = new AddressTellerOperationResult { Operation = "ApplyAll", SchemaVersion = AddressTellerOperationResult.CurrentSchemaVersion + 1 };
            File.WriteAllText(_resultFilePath, newer.ToJson());
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("schema version"));

            var returned = AddressTellerOperationResult.FromJson(AddressTellerAutomation.GetLastResultJson());

            Assert.AreEqual(AddressTellerOutcomes.Failed, returned.Outcome);
            StringAssert.Contains("newer schema", returned.Message);
        }
    }
}

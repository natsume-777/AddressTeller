using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 自動化 API の、ルールを評価する操作（プレビュー・読み取り・実行）が、書き込み可能なグループの無いプロジェクトで何も書かないことの確認。
    /// <c>AddressableAssetSettings.DefaultGroup</c> の getter は書き込み可能なグループが 0 個のときにグループを作って保存するので、
    /// ファサードは評価の前に <see cref="DefaultGroupResolver"/> で調べて <c>AddressablesNotConfigured</c> で断る。
    /// あわせて、その事前検査が使う <see cref="DefaultGroupResolver.Resolve"/> が getter と同じ選び方であることを確かめる。
    /// </summary>
    public class PlanWritesNothingTests : AddressTellerOperationDialogFixture
    {
        /// <summary>StubFolder 配下のアセットに GroupDefault() でアドレスを付与するルール。</summary>
        private sealed class GroupDefaultRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.GroupDefault()
                    .Where(ctx => ctx.Path.StartsWith(StubFolder + "/", StringComparison.Ordinal))
                    .Address(ctx => ctx.FileNameWithoutExtension);
            }
        }

        /// <summary>設定の状態の記録。比較しやすいよう、すべて文字列と件数にする。</summary>
        private sealed class StateRecord
        {
            public int GroupCount;
            public string Groups;
            public string Labels;
            public string DefaultGroupGuid;
            public string DefaultFlags;
            public string Entries;
        }

        // 基底クラスが SetUp で作る 2 グループは、グループ 0 個の状態を作るために設定から外して退避する（TearDown で破棄する）。
        private readonly List<AddressableAssetGroup> _detachedGroups = new();

        private Func<bool> _originalIsPlaying;
        private Func<bool> _originalIsCompiling;
        private Func<bool> _originalIsUpdating;
        private Func<AddressableAssetSettings> _originalGetSettings;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectEnabled;
        private Func<IReadOnlyList<AddressRuleBase>> _originalCollectAll;
        private string _originalResultFileOverride;
        private string _resultFilePath;

        protected override void OnSetUp()
        {
            _detachedGroups.Clear();
            _detachedGroups.AddRange(Settings.groups.Where(g => g != null));
            Settings.groups.Clear();

            _originalIsPlaying = AutomationGuard.s_isPlaying;
            _originalIsCompiling = AutomationGuard.s_isCompiling;
            _originalIsUpdating = AutomationGuard.s_isUpdating;
            _originalGetSettings = AutomationGuard.s_getAddressableSettings;
            _originalCollectEnabled = AutomationGuard.s_collectEnabledRules;
            _originalCollectAll = AutomationGuard.s_collectAllRules;
            _originalResultFileOverride = LastOperationResultFile.s_pathOverride;
            _resultFilePath = Path.Combine(Path.GetTempPath(), $"PlanWritesNothingTests_{Guid.NewGuid():N}.json");

            // Editor の実際の状態に左右されないよう、状態・設定・ルール・結果ファイルの置き場を差し替える。
            AutomationGuard.s_isPlaying = () => false;
            AutomationGuard.s_isCompiling = () => false;
            AutomationGuard.s_isUpdating = () => false;
            AutomationGuard.s_getAddressableSettings = () => Settings;
            AutomationGuard.s_collectEnabledRules = Rules;
            AutomationGuard.s_collectAllRules = Rules;
            LastOperationResultFile.s_pathOverride = _resultFilePath;
            AutomationPlanMemory.Clear();
        }

        [TearDown]
        public void TearDownDetachedGroups()
        {
            AutomationGuard.s_isPlaying = _originalIsPlaying;
            AutomationGuard.s_isCompiling = _originalIsCompiling;
            AutomationGuard.s_isUpdating = _originalIsUpdating;
            AutomationGuard.s_getAddressableSettings = _originalGetSettings;
            AutomationGuard.s_collectEnabledRules = _originalCollectEnabled;
            AutomationGuard.s_collectAllRules = _originalCollectAll;
            LastOperationResultFile.s_pathOverride = _originalResultFileOverride;
            AutomationPlanMemory.Clear();
            if (_resultFilePath != null && File.Exists(_resultFilePath)) File.Delete(_resultFilePath);

            foreach (var group in _detachedGroups)
                UnityEngine.Object.DestroyImmediate(group, true);
            _detachedGroups.Clear();
        }

        // ---------------------------------------------------------------------------------
        // ヘルパー
        // ---------------------------------------------------------------------------------

        private AddressableAssetGroup AddGroup(string name, bool readOnly = false)
            => Settings.CreateGroup(name, false, readOnly, false, null, typeof(BundledAssetGroupSchema));

        private void SetDefaultGroupReference(string guid)
        {
            var so = new SerializedObject(Settings);
            try
            {
                so.FindProperty("m_DefaultGroup").stringValue = guid;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            finally
            {
                so.Dispose();
            }
        }

        /// <summary>
        /// groups の並び順で先頭の書き込み可能なグループの名前。Addressables はグループの並びを GUID 順にするらしく、
        /// 作成順（G1, G2）とは限らないため、期待値は作成順ではなく実際の並びから取る。
        /// </summary>
        private string FirstWritableGroupName()
            => Settings.groups.First(g => g != null && g.CanBeSetAsDefault()).Name;

        private StateRecord Record()
        {
            var groups = Settings.groups.Where(g => g != null).ToList();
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

            return new StateRecord
            {
                GroupCount = Settings.groups.Count,
                // グループの並びは Addressables が GUID 順に並べ替えるため、比較は並びに依存しない形（Guid の Ordinal 順）にする。
                Groups = string.Join("|", groups.OrderBy(g => g.Guid, StringComparer.Ordinal).Select(g => g.Name + ":" + g.Guid)),
                Labels = string.Join("|", Settings.GetLabels().OrderBy(l => l, StringComparer.Ordinal)),
                DefaultGroupGuid = defaultGroupGuid,
                DefaultFlags = string.Join("|", groups.OrderBy(g => g.Guid, StringComparer.Ordinal).Select(g => g.Name + "=" + g.Default)),
                Entries = string.Join("\n", AddressTellerSnapshotService.Capture(Settings).Entries.Select(PlanFingerprint.DescribeEntry)),
            };
        }

        private void AssertUnchanged(StateRecord before)
        {
            var after = Record();
            Assert.AreEqual(before.GroupCount, after.GroupCount, "グループ数が変わった（グループを作った／消した）。");
            Assert.AreEqual(before.Groups, after.Groups, "グループの名前と GUID が変わった。");
            Assert.AreEqual(before.Labels, after.Labels, "ラベル定義が変わった。");
            Assert.AreEqual(before.DefaultGroupGuid, after.DefaultGroupGuid, "m_DefaultGroup が書き換えられた。");
            Assert.AreEqual(before.DefaultFlags, after.DefaultFlags, "各グループの Default が変わった。");
            Assert.AreEqual(before.Entries, after.Entries, "エントリが変わった。");
        }

        private static IReadOnlyList<AddressRuleBase> Rules() => new AddressRuleBase[] { new GroupDefaultRule() };

        /// <summary>ルールを評価する操作を、プレビューと実行の両方の呼び出しで 1 回ずつ呼ぶ（名前と結果の組）。</summary>
        private static List<(string name, AddressTellerOperationResult result)> CallEveryRuleEvaluatingOperation(string assetPath)
        {
            const string anyPlanId = "00000000000000000000000000000000";
            return new List<(string, AddressTellerOperationResult)>
            {
                ("Validate", AddressTellerAutomation.Validate()),
                ("ListUnmatchedAssets", AddressTellerAutomation.ListUnmatchedAssets()),
                ("PreviewAssets", AddressTellerAutomation.PreviewAssets(new[] { assetPath })),
                ("PreviewGroup", AddressTellerAutomation.PreviewGroup("AnyGroup")),
                ("PreviewRule", AddressTellerAutomation.PreviewRule(typeof(GroupDefaultRule).FullName)),
                ("Explain", AddressTellerAutomation.Explain(new[] { assetPath })),
                ("ApplyAll (preview)", AddressTellerAutomation.ApplyAll()),
                ("ApplyAll (execution)", AddressTellerAutomation.ApplyAll(anyPlanId)),
                ("UndoLastApply (preview)", AddressTellerAutomation.UndoLastApply()),
                ("UndoLastApply (execution)", AddressTellerAutomation.UndoLastApply(anyPlanId)),
                ("ClearAll Managed (preview)", AddressTellerAutomation.ClearAll()),
                ("ClearAll Managed (execution)", AddressTellerAutomation.ClearAll(anyPlanId)),
            };
        }

        private void AssertAllRefusedAndNothingWritten(string assetPath)
        {
            var before = Record();

            var results = CallEveryRuleEvaluatingOperation(assetPath);

            foreach (var (name, result) in results)
            {
                Assert.AreEqual(AddressTellerOutcomes.Refused, result.Outcome, $"{name}: {result.Message}");
                Assert.AreEqual(AddressTellerRefusalReasons.AddressablesNotConfigured, result.RefusalReason, name);
                StringAssert.Contains("writable group", result.Message, name);
                Assert.IsFalse(result.WriteStarted, name);
            }
            AssertUnchanged(before);
            Assert.IsFalse(File.Exists(_resultFilePath), "操作に入っていない呼び出しは、結果ファイルを書かない。");
        }

        // ---------------------------------------------------------------------------------
        // ファサード: 書き込み可能なグループが無ければ、評価の前に断る
        // ---------------------------------------------------------------------------------

        [Test]
        public void RuleEvaluatingOperations_WithNoGroups_AreRefused_AndWriteNothing()
        {
            var path = CreatePrefab("Stub.prefab");
            Assert.AreEqual(0, Record().GroupCount, "前提: グループが 1 つも無い。");

            AssertAllRefusedAndNothingWritten(path);
        }

        [Test]
        public void RuleEvaluatingOperations_WithOnlyReadOnlyGroups_AreRefused_AndWriteNothing()
        {
            var path = CreatePrefab("Stub.prefab");
            AddGroup("R", readOnly: true);
            Assert.IsFalse(Settings.groups.Any(g => g != null && g.CanBeSetAsDefault()), "前提: 書き込み可能なグループが無い。");

            AssertAllRefusedAndNothingWritten(path);
        }

        [Test]
        public void RuleEvaluatingOperations_WithAWritableGroup_AreNotRefusedForTheGroup()
        {
            var path = CreatePrefab("Stub.prefab");
            AddGroup("G1");

            var validate = AddressTellerAutomation.Validate();
            var preview = AddressTellerAutomation.PreviewAssets(new[] { path });

            Assert.AreEqual(AddressTellerOutcomes.Executed, validate.Outcome, validate.Message);
            Assert.AreEqual(AddressTellerOutcomes.Executed, preview.Outcome, preview.Message);
        }

        [Test]
        public void ClearAllWithScopeAll_WithNoGroups_IsNotRefused_AndWritesNothing()
        {
            // scope=All はルールを評価しないので、書き込み可能なグループが無くても事前検査で断らない。
            var before = Record();
            Assert.AreEqual(0, before.GroupCount, "前提: グループが 1 つも無い。");

            var preview = AddressTellerAutomation.ClearAll(scope: ClearScope.All);

            Assert.AreNotEqual(AddressTellerOutcomes.Refused, preview.Outcome, preview.Message);
            AssertUnchanged(before);
        }

        // ---------------------------------------------------------------------------------
        // DefaultGroupResolver.Resolve: DefaultGroup の getter と同じ選び方
        // ---------------------------------------------------------------------------------

        // Resolve は getter より先に呼ぶ（getter は m_DefaultGroup を書き換えることがあるため）。

        [Test]
        public void Resolve_WhenNoReferenceIsSet_ReturnsTheSameGroupAsTheGetter()
        {
            AddGroup("G1");
            AddGroup("G2");
            SetDefaultGroupReference(string.Empty);

            var resolved = DefaultGroupResolver.Resolve(Settings);

            Assert.IsNotNull(resolved);
            Assert.AreSame(Settings.DefaultGroup, resolved);
        }

        [Test]
        public void Resolve_WhenTheReferenceIsValid_ReturnsTheReferencedGroup()
        {
            AddGroup("G1");
            var g2 = AddGroup("G2");
            SetDefaultGroupReference(g2.Guid);

            var resolved = DefaultGroupResolver.Resolve(Settings);

            Assert.AreSame(g2, resolved);
            Assert.AreSame(Settings.DefaultGroup, resolved);
        }

        [Test]
        public void Resolve_WhenTheReferenceIsDangling_ReturnsTheSameGroupAsTheGetter()
        {
            AddGroup("G1");
            AddGroup("G2");
            SetDefaultGroupReference("ffffffffffffffffffffffffffffffff");

            var resolved = DefaultGroupResolver.Resolve(Settings);

            Assert.IsNotNull(resolved);
            Assert.AreEqual(FirstWritableGroupName(), resolved.Name, "参照先が無いときは、先頭の書き込み可能なグループ。");
            Assert.AreSame(Settings.DefaultGroup, resolved);
        }

        [Test]
        public void Resolve_WhenTheReferenceIsReadOnly_ReturnsTheSameGroupAsTheGetter()
        {
            var readOnlyGroup = AddGroup("R", readOnly: true);
            AddGroup("G1");
            SetDefaultGroupReference(readOnlyGroup.Guid);

            var resolved = DefaultGroupResolver.Resolve(Settings);

            Assert.IsNotNull(resolved);
            Assert.AreEqual("G1", resolved.Name);
            Assert.AreSame(Settings.DefaultGroup, resolved);
        }

        [Test]
        public void Resolve_WithNoGroups_ReturnsNull_WithoutCreatingAGroup()
        {
            var resolved = DefaultGroupResolver.Resolve(Settings);

            Assert.IsNull(resolved);
            Assert.AreEqual(0, Settings.groups.Count, "Resolve はグループを作らない（getter は呼ばない）。");
        }

        [Test]
        public void Resolve_WithOnlyReadOnlyGroups_ReturnsNull_WithoutCreatingAGroup()
        {
            AddGroup("R", readOnly: true);

            var resolved = DefaultGroupResolver.Resolve(Settings);

            Assert.IsNull(resolved);
            Assert.AreEqual(1, Settings.groups.Count);
        }
    }
}

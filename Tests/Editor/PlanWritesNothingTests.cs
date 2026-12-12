using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 「何も書かない」はずの Plan 系が、Addressables の設定を変えないことの確認。特に GroupDefault() を使うルールがあるとき、
    /// <c>AddressableAssetSettings.DefaultGroup</c> の getter（グループの自動作成と m_DefaultGroup の書き換えを伴う）を
    /// 呼ばず、<see cref="DefaultGroupResolver"/> で副作用なしに解決することを、グループ構成の 3 状態
    /// （書き込み可能なグループが無い／参照先が無い／参照先が ReadOnly）で確かめる。
    /// </summary>
    public class PlanWritesNothingTests : AddressTellerOperationDialogFixture
    {
        private static readonly Regex DefaultGroupUnavailableWarning =
            new Regex(@"The default group could not be resolved because there is no writable Addressables group");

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

        /// <summary>StubFolder 配下のアセットに、存在しないグループ "New" でアドレスを付与するルール。</summary>
        private sealed class NewGroupRule : AddressRuleBase
        {
            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("New")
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
        private bool _originalAutoCreate;

        protected override void OnSetUp()
        {
            _originalAutoCreate = AddressTellerSettings.AutoCreateMissingGroups;
            _detachedGroups.Clear();
            _detachedGroups.AddRange(Settings.groups.Where(g => g != null));
            Settings.groups.Clear();
        }

        [TearDown]
        public void TearDownDetachedGroups()
        {
            AddressTellerSettings.AutoCreateMissingGroups = _originalAutoCreate;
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

        /// <summary>Undo の Plan が差分あり（BuildSetup まで進む）になるよう、現在に無いエントリを持つ Auto スナップショットを置く。</summary>
        private void WriteAutoSnapshotWithEntryNotInSettings()
        {
            var snapshot = Capture();
            snapshot.Entries.Add(SnapEntry(FakeGuid(1), "Gone", "SomeOtherGroup"));
            WriteAutoSnapshotFile(snapshot);
        }

        private static AddressRuleBase[] Rules() => new AddressRuleBase[] { new GroupDefaultRule() };

        /// <summary>3 つの Plan（Apply All / Undo Last Apply / Clear All Managed）を作る。</summary>
        private (ApplyAllPlan apply, UndoLastApplyPlan undo, ClearAllPlan clear) PlanAll(string assetPath)
        {
            var apply = ApplyAllOperation.Plan(Settings, new[] { assetPath }, Rules(), validateFirst: false);
            var undo = UndoLastApplyOperation.Plan(Settings, Rules());
            var clear = ClearAllOperation.Plan(Settings, ClearScope.Managed, Rules());
            return (apply, undo, clear);
        }

        // ---------------------------------------------------------------------------------
        // Plan: グループ構成 3 状態
        // ---------------------------------------------------------------------------------

        [Test]
        public void Plans_WithNoGroups_WriteNothing_AndReportDefaultGroupUnavailable()
        {
            var path = CreatePrefab("Stub.prefab");
            WriteAutoSnapshotWithEntryNotInSettings();
            var before = Record();
            Assert.AreEqual(0, before.GroupCount, "前提: グループが 1 つも無い。");

            // 3 つの Plan が BuildSetup を 1 回ずつ通り、そのたびに警告が出る。
            LogAssert.Expect(LogType.Warning, DefaultGroupUnavailableWarning);
            LogAssert.Expect(LogType.Warning, DefaultGroupUnavailableWarning);
            LogAssert.Expect(LogType.Warning, DefaultGroupUnavailableWarning);
            var (apply, undo, clear) = PlanAll(path);

            AssertUnchanged(before);
            Assert.IsTrue(apply.DryRun.Issues.Any(i => i.Status == ValidationStatus.DefaultGroupUnavailable),
                "GroupDefault() が解決できないことが、アセット単位の問題として報告される。");
            Assert.AreEqual(UndoLastApplyPlanState.Ready, undo.State, "前提: Undo の Plan は BuildSetup まで進んでいる。");
            Assert.AreEqual(ClearAllPlanState.Ready, clear.State);
            Assert.IsEmpty(clear.OwnedGroups, "解決できない GroupDefault() は所有グループに含めない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Plans_WhenTheDefaultGroupReferenceIsDangling_WriteNothing_AndPredictTheFirstWritableGroup()
        {
            var path = CreatePrefab("Stub.prefab");
            AddGroup("G1");
            AddGroup("G2");
            SetDefaultGroupReference("ffffffffffffffffffffffffffffffff");
            WriteAutoSnapshotWithEntryNotInSettings();
            var before = Record();

            var expected = FirstWritableGroupName();

            var (apply, undo, clear) = PlanAll(path);

            AssertUnchanged(before);
            Assert.AreEqual(expected, apply.DryRun.After.Entries.Single(e => e.Guid == GuidOf(path)).GroupName);
            Assert.AreEqual(UndoLastApplyPlanState.Ready, undo.State);
            CollectionAssert.AreEquivalent(new[] { expected }, clear.OwnedGroups);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void Plans_WhenTheDefaultGroupReferenceIsReadOnly_WriteNothing_AndPredictTheFirstWritableGroup()
        {
            var path = CreatePrefab("Stub.prefab");
            var readOnlyGroup = AddGroup("R", readOnly: true);
            AddGroup("G1");
            SetDefaultGroupReference(readOnlyGroup.Guid);
            WriteAutoSnapshotWithEntryNotInSettings();
            var before = Record();

            var (apply, undo, clear) = PlanAll(path);

            AssertUnchanged(before);
            Assert.AreEqual("G1", apply.DryRun.After.Entries.Single(e => e.Guid == GuidOf(path)).GroupName);
            Assert.AreEqual(UndoLastApplyPlanState.Ready, undo.State);
            CollectionAssert.AreEquivalent(new[] { "G1" }, clear.OwnedGroups);
            LogAssert.NoUnexpectedReceived();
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

        // ---------------------------------------------------------------------------------
        // Execute 側: グループ 0 個でもグループを作らない
        // ---------------------------------------------------------------------------------

        [Test]
        public void ApplyAll_WithNoGroups_ReportsDefaultGroupUnavailable_AndWritesNothing()
        {
            var path = CreatePrefab("Stub.prefab");
            LogAssert.Expect(LogType.Warning, DefaultGroupUnavailableWarning);

            var issues = AddressTellerService.ApplyAll(new[] { path }, Settings, NullProgressReporter.Instance, Rules());

            Assert.IsTrue(issues.Any(i => i.Status == ValidationStatus.DefaultGroupUnavailable));
            Assert.IsNull(Settings.FindAssetEntry(GuidOf(path)), "解決できなければエントリを書かない。");
            Assert.AreEqual(0, Settings.groups.Count, "Default Local Group を自動で作らない。");
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void ApplyAll_AutoCreateOn_WithNoGroups_ReportsGroupCreationFailed_WithoutCreatingAnyGroup()
        {
            var path = CreatePrefab("Stub.prefab");
            AddressTellerSettings.AutoCreateMissingGroups = true;
            // コピー元にする書き込み可能なグループが無いので、EnsureGroup が警告して失敗する。
            LogAssert.Expect(LogType.Warning, new Regex("Cannot auto-create group 'New'"));

            var issues = AddressTellerService.ApplyAll(new[] { path }, Settings, NullProgressReporter.Instance, new AddressRuleBase[] { new NewGroupRule() });

            Assert.IsTrue(issues.Any(i => i.Status == ValidationStatus.GroupCreationFailed));
            Assert.IsNull(Settings.FindAssetEntry(GuidOf(path)));
            Assert.AreEqual(0, Settings.groups.Count, "グループを作らない。");
            LogAssert.NoUnexpectedReceived();
        }
    }
}

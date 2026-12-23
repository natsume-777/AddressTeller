using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// AutoCreateMissingGroups（グループ自動作成オプション）の Validate/Apply/Predict 分岐と
    /// AddressTellerGroupFactory.EnsureGroup を、ディスクに保存しない一時的な
    /// AddressableAssetSettings 上で検証する。
    /// </summary>
    public class AddressTellerGroupAutoCreateTests
    {
        private const string TestRootFolder = "Assets/_AddressTellerTestTemp";
        private const string StubFolder = TestRootFolder + "/GroupAutoCreate";

        // AddressTellerApplier.Apply が実際にエントリを新規作成する経路（settings.CreateOrMoveEntry）に
        // 到達するテストでは、GUID がプロジェクト内のどのアセットにも対応しないと、Addressables 本体が
        // パス無効と判定して readOnly のプレースホルダエントリを作ってしまい、AddressTellerApplier の
        // 拒否判定（EntryRejectedByAddressables）に引っかかる。Validate() のみで完結する（Apply の
        // エントリ作成に到達しない）テストでは実アセットは不要なため、Ctx() の既定の偽 GUID のままでよい。
        private AddressableAssetSettings _settings;
        private AddressableAssetGroup _existingGroup;
        private bool _originalAutoCreateSetting;

        [SetUp]
        public void SetUp()
        {
            _originalAutoCreateSetting = AddressTellerSettings.AutoCreateMissingGroups;

            _settings = AddressableAssetSettings.Create("Assets/_AddressTellerTestTemp", "AddressTellerGroupAutoCreateTestSettings", false, false);
            _existingGroup = _settings.CreateGroup("ExistingGroup", false, false, false, null);

            if (!AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.CreateFolder("Assets", "_AddressTellerTestTemp");
            if (!AssetDatabase.IsValidFolder(StubFolder))
                AssetDatabase.CreateFolder(TestRootFolder, "GroupAutoCreate");
        }

        [TearDown]
        public void TearDown()
        {
            AddressTellerSettings.AutoCreateMissingGroups = _originalAutoCreateSetting;

            // DefaultGroup の遅延作成（settings.DefaultGroup へのアクセス）や
            // EnsureGroup による新規作成で増えたグループも含めて破棄する。
            foreach (var group in _settings.groups.Where(g => g != null).ToList())
                UnityEngine.Object.DestroyImmediate(group, true);

            UnityEngine.Object.DestroyImmediate(_settings, true);

            // SetUp で作成した一時アセット・フォルダはまとめて消す（他のテストクラスと同じ流儀）。
            if (AssetDatabase.IsValidFolder(TestRootFolder))
                AssetDatabase.DeleteAsset(TestRootFolder);
        }

        private static AssetContext Ctx(string guid = "guid-1") =>
            new AssetContext(guid, "Assets/Foo.prefab", typeof(GameObject));

        /// <summary>指定パスに最小限の Prefab アセットを作成し、その GUID から AssetContext を組み立てる。</summary>
        private static AssetContext RealCtx(string assetPath)
        {
            var go = new GameObject(System.IO.Path.GetFileNameWithoutExtension(assetPath));
            try
            {
                PrefabUtility.SaveAsPrefabAsset(go, assetPath);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }

            return new AssetContext(AssetDatabase.AssetPathToGUID(assetPath), assetPath, typeof(GameObject));
        }

        private static AddressResolution Resolution(params AddressCandidate[] candidates) =>
            new AddressResolution(candidates, new HashSet<string>());

        private HashSet<string> ExistingGroupNames() =>
            new HashSet<string> { _existingGroup.Name };

        // --- Validate ---

        [Test]
        public void Validate_AutoCreateOff_MissingGroup_ReturnsGroupNotFound()
        {
            var resolution = Resolution(new AddressCandidate("Missing", "addr"));

            var result = AddressTellerApplier.Validate(Ctx(), resolution, ExistingGroupNames(), autoCreateMissingGroups: false);

            Assert.AreEqual(ValidationStatus.GroupNotFound, result.Status);
            Assert.IsFalse(result.IsOk);
        }

        [Test]
        public void Validate_AutoCreateOn_MissingGroup_ReturnsGroupWillBeCreated_IsOk()
        {
            var resolution = Resolution(new AddressCandidate("Missing", "addr"));

            var result = AddressTellerApplier.Validate(Ctx(), resolution, ExistingGroupNames(), autoCreateMissingGroups: true);

            Assert.AreEqual(ValidationStatus.GroupWillBeCreated, result.Status);
            Assert.IsTrue(result.IsOk);
            // Validate は副作用ゼロ。新規グループは作成されない。
            Assert.IsNull(_settings.FindGroup("Missing"));
        }

        [Test]
        public void Validate_AutoCreateOn_ExistingGroup_ReturnsOk()
        {
            var resolution = Resolution(new AddressCandidate("ExistingGroup", "addr"));

            var result = AddressTellerApplier.Validate(Ctx(), resolution, ExistingGroupNames(), autoCreateMissingGroups: true);

            Assert.AreEqual(ValidationStatus.Ok, result.Status);
        }

        // --- Predict ---

        [Test]
        public void Predict_AutoCreateOn_MissingGroup_PredictsAddOrUpdate_WithoutCreatingGroup()
        {
            var resolution = Resolution(new AddressCandidate("Missing", "addr"));
            var existingGroupNames = new HashSet<string>(ExistingGroupNames());
            var managedGroups = new HashSet<string> { "Missing" };

            var prediction = AddressTellerApplier.Predict(Ctx(), resolution, _settings, existingGroupNames, managedGroups, autoCreateMissingGroups: true);

            Assert.AreEqual(PredictedAction.AddOrUpdate, prediction.Action);
            Assert.AreEqual(ValidationStatus.GroupWillBeCreated, prediction.Validation.Status);
            Assert.IsTrue(prediction.Validation.IsOk);
            Assert.AreEqual("Missing", prediction.PredictedEntry.GroupName);
            // Predict は副作用ゼロ。新規グループは作成されない。
            Assert.IsNull(_settings.FindGroup("Missing"));
        }

        [Test]
        public void Predict_AutoCreateOff_MissingGroup_PredictsNoOp()
        {
            var resolution = Resolution(new AddressCandidate("Missing", "addr"));
            var existingGroupNames = new HashSet<string>(ExistingGroupNames());
            var managedGroups = new HashSet<string> { "Missing" };

            var prediction = AddressTellerApplier.Predict(Ctx(), resolution, _settings, existingGroupNames, managedGroups, autoCreateMissingGroups: false);

            Assert.AreEqual(PredictedAction.NoOp, prediction.Action);
            Assert.AreEqual(ValidationStatus.GroupNotFound, prediction.Validation.Status);
        }

        // --- Apply ---

        [Test]
        public void Apply_AutoCreateOff_MissingGroup_ReturnsGroupNotFound_NoEntryWritten()
        {
            var resolution = Resolution(new AddressCandidate("Missing", "addr"));

            var result = AddressTellerApplier.Apply(Ctx(), resolution, _settings, ExistingGroupNames(), autoCreateMissingGroups: false);

            Assert.AreEqual(ValidationStatus.GroupNotFound, result.Status);
            Assert.IsNull(_settings.FindAssetEntry("guid-1"));
            Assert.IsNull(_settings.FindGroup("Missing"));
        }

        [Test]
        public void Apply_AutoCreateOn_MissingGroup_CreatesGroupFromDefaultAndWritesEntry()
        {
            // settings.CreateOrMoveEntry に実際に到達する（エントリを新規作成する）ため、
            // guid がプロジェクト内の実アセットに対応している必要がある(readOnly プレースホルダ回避)。
            var ctx = RealCtx(StubFolder + "/Stub1.prefab");
            var resolution = Resolution(new AddressCandidate("NewGroup", "addr"));

            var result = AddressTellerApplier.Apply(ctx, resolution, _settings, ExistingGroupNames(), autoCreateMissingGroups: true);

            Assert.AreEqual(ValidationStatus.GroupWillBeCreated, result.Status);
            Assert.IsTrue(result.IsOk);

            var createdGroup = _settings.FindGroup("NewGroup");
            Assert.IsNotNull(createdGroup);

            // DefaultGroup のスキーマ構成が複製されていること。
            var defaultGroup = _settings.DefaultGroup;
            CollectionAssert.AreEquivalent(
                defaultGroup.Schemas.Select(s => s.GetType()),
                createdGroup.Schemas.Select(s => s.GetType()));

            var entry = _settings.FindAssetEntry(ctx.Guid);
            Assert.IsNotNull(entry);
            Assert.AreEqual("addr", entry.address);
            Assert.AreEqual("NewGroup", entry.parentGroup.Name);
        }

        [Test]
        public void Apply_AutoCreateOn_BlockedByRuleError_DoesNotCreateGroup()
        {
            // GroupWillBeCreated になるはずだった状況でも、より優先度の高いルールが例外を出していれば
            // グループそのものを作らずにブロックする（Validate と同じ判定を Apply でも一貫させる）。
            var ctx = RealCtx(StubFolder + "/StubBlocked.prefab");
            var resolution = new AddressResolution(
                new[] { new AddressCandidate("NewGroup", "addr", order: 5) },
                new HashSet<string>(),
                new[] { new RuleEvaluationError("HighPriorityRule", "boom", order: 0, canProduceAddress: true) });

            var result = AddressTellerApplier.Apply(ctx, resolution, _settings, ExistingGroupNames(), autoCreateMissingGroups: true);

            Assert.AreEqual(ValidationStatus.BlockedByRuleError, result.Status);
            Assert.IsNull(_settings.FindGroup("NewGroup"));
            Assert.IsNull(_settings.FindAssetEntry(ctx.Guid));
        }

        [Test]
        public void Apply_AutoCreateOn_ExistingGroup_BehavesAsNormalApply()
        {
            // settings.CreateOrMoveEntry に実際に到達する（エントリを新規作成する）ため、
            // guid がプロジェクト内の実アセットに対応している必要がある(readOnly プレースホルダ回避)。
            var ctx = RealCtx(StubFolder + "/Stub2.prefab");
            var resolution = Resolution(new AddressCandidate("ExistingGroup", "addr"));

            var result = AddressTellerApplier.Apply(ctx, resolution, _settings, ExistingGroupNames(), autoCreateMissingGroups: true);

            Assert.AreEqual(ValidationStatus.Ok, result.Status);

            var entry = _settings.FindAssetEntry(ctx.Guid);
            Assert.IsNotNull(entry);
            Assert.AreEqual("ExistingGroup", entry.parentGroup.Name);

            // 既存グループが再利用されていること（新規作成されていない）。
            Assert.AreSame(_existingGroup, entry.parentGroup);
        }

        [Test]
        public void Apply_AutoCreateOn_SameMissingGroupTwice_SecondAssetReusesCreatedGroup_WithoutDuplicateWarning()
        {
            // 同じ existingGroupNames インスタンスを2件のアセットの Apply 呼び出しに使い回すことで、
            // 1件目でグループが作成された後、2件目では GroupWillBeCreated ではなく Ok になり、
            // EnsureGroup が再度呼ばれないこと（= 新規グループが1個だけ作成されること）を検証する。
            // settings.CreateOrMoveEntry に実際に到達するため、両方とも実アセットの guid を使う。
            var ctx1 = RealCtx(StubFolder + "/Stub3.prefab");
            var ctx2 = RealCtx(StubFolder + "/Stub4.prefab");
            var existingGroupNames = ExistingGroupNames();
            var resolution1 = Resolution(new AddressCandidate("NewGroup", "addr1"));
            var resolution2 = Resolution(new AddressCandidate("NewGroup", "addr2"));

            var result1 = AddressTellerApplier.Apply(ctx1, resolution1, _settings, existingGroupNames, autoCreateMissingGroups: true);
            var result2 = AddressTellerApplier.Apply(ctx2, resolution2, _settings, existingGroupNames, autoCreateMissingGroups: true);

            Assert.AreEqual(ValidationStatus.GroupWillBeCreated, result1.Status);
            Assert.AreEqual(ValidationStatus.Ok, result2.Status,
                "existingGroupNames に作成済みグループが反映されていれば、2件目は GroupWillBeCreated ではなく Ok になるはず。");

            // NewGroup という名前のグループはちょうど1個だけ作成されていること。
            var newGroups = _settings.groups.Where(g => g != null && g.Name == "NewGroup").ToList();
            Assert.AreEqual(1, newGroups.Count);

            var entry1 = _settings.FindAssetEntry(ctx1.Guid);
            var entry2 = _settings.FindAssetEntry(ctx2.Guid);
            Assert.AreSame(entry1.parentGroup, entry2.parentGroup, "2件目のアセットも1件目で作成されたグループへ書き込まれるべき。");
        }

        /// <summary>Target だけにマッチし、存在しない NewGroup へ固定のアドレス "dup" を割り当てるルール。</summary>
        private sealed class AssignsDupToNewGroupRule : AddressRuleBase
        {
            public override int Order => 0;

            public override void Configure(IAddressRuleBuilder rules)
            {
                rules.Group("NewGroup")
                    .Where(Match.InFolder(StubFolder).And(ctx => ctx.FileNameWithoutExtension == "Target"))
                    .Address(ctx => "dup");
            }
        }

        [Test]
        public void ApplyAll_AutoCreateOn_AddressWrittenIntoACreatedGroup_CountsAsWrittenForDuplicateDetection()
        {
            // グループ自動作成の経路（Status は GroupWillBeCreated）でも、書き込んだアドレスは「このランで書いた」ものとして
            // 重複検出の入力になる。数えていないと、新規グループへ書いたアドレスが他のアセットと重なっても報告されない。
            var originalCleanup = AddressTellerSettings.CleanupStaleEntries;
            AddressTellerSettings.AutoCreateMissingGroups = true;
            AddressTellerSettings.CleanupStaleEntries = false;

            // ApplyAll は settings.ConfigFolder を参照するので、テスト用 settings は ConfigFolder を持つ非永続のものを使う。
            // ConfigFolder は対象アセットの外（StubFolder の外）にする（ConfigFolder 配下は処理対象から外れるため）。
            var settings = AddressTellerTestSettingsFactory.CreateInMemory(
                "Assets/_AddressTellerTestTempGroupAutoCreateConfig", "AddressTellerGroupAutoCreateApplyAllSettings");
            try
            {
                var existingGroup = settings.CreateGroup("ExistingGroup", false, false, false, null);
                var other = RealCtx(StubFolder + "/Other.prefab");
                settings.CreateOrMoveEntry(other.Guid, existingGroup).address = "dup";
                var target = RealCtx(StubFolder + "/Target.prefab");

                var issues = AddressTellerService.ApplyAll(new[] { target.Path }, settings, NullProgressReporter.Instance,
                    new AddressRuleBase[] { new AssignsDupToNewGroupRule() });

                var entry = settings.FindAssetEntry(target.Guid);
                Assert.IsNotNull(entry);
                Assert.AreEqual("NewGroup", entry.parentGroup.Name, "グループは自動作成され、アドレスが書き込まれている。");
                var duplicate = issues.SingleOrDefault(i => i.Status == ValidationStatus.DuplicateAddress);
                Assert.IsNotNull(duplicate, "新規グループへ書いたアドレスが別アセットと重なるので、DuplicateAddress が報告されるべき。");
                Assert.IsTrue(duplicate.HasWritableDuplicate);
            }
            finally
            {
                AddressTellerSettings.CleanupStaleEntries = originalCleanup;
                foreach (var group in settings.groups.Where(g => g != null).ToList())
                    UnityEngine.Object.DestroyImmediate(group, true);
                UnityEngine.Object.DestroyImmediate(settings, true);
            }
        }

        // --- AddressTellerGroupFactory.EnsureGroup ---

        [Test]
        public void EnsureGroup_ExistingGroup_ReturnsExisting()
        {
            var ok = AddressTellerGroupFactory.EnsureGroup(_settings, "ExistingGroup", out var group, out var failureReason);

            Assert.IsTrue(ok);
            Assert.AreSame(_existingGroup, group);
            Assert.IsNull(failureReason);
        }

        [Test]
        public void EnsureGroup_MissingGroup_CreatesFromDefaultGroup()
        {
            var ok = AddressTellerGroupFactory.EnsureGroup(_settings, "BrandNewGroup", out var group, out var failureReason);

            Assert.IsTrue(ok);
            Assert.IsNotNull(group);
            Assert.AreEqual("BrandNewGroup", group.Name);
            Assert.IsNull(failureReason);

            var defaultGroup = _settings.DefaultGroup;
            CollectionAssert.AreEquivalent(
                defaultGroup.Schemas.Select(s => s.GetType()),
                group.Schemas.Select(s => s.GetType()));
        }

        // Addressables 4.0.0 以降は Include in Build がグループ側の値になり、schemasToCopy では写らない。
        // スキーマの型だけでなく、この値が DefaultGroup から引き継がれることを固定する。
        [TestCase(false)]
        [TestCase(true)]
        public void EnsureGroup_MissingGroup_InheritsIncludeInBuildFromDefaultGroup(bool includeInBuild)
        {
            var defaultGroup = _settings.CreateGroup("IncludeInBuildDefault", true, false, false, null, typeof(BundledAssetGroupSchema));
            defaultGroup.GetSchema<BundledAssetGroupSchema>().IncludeInBuild = includeInBuild;

            var ok = AddressTellerGroupFactory.EnsureGroup(_settings, "IncludeInBuildNew", out var group, out _);

            Assert.IsTrue(ok);
            Assert.AreEqual(includeInBuild, group.GetSchema<BundledAssetGroupSchema>().IncludeInBuild);
        }

        // --- AutoCreateMissingGroups 関連ステータスの IsOk 値そのものの検証 ---
        //
        // GroupWillBeCreated は IsOk=true（情報提供）、GroupNotFound は IsOk=false（実際の問題）であることを
        // 確認する。実際の中止判定（AddressTellerApplyFlow.Run / AddressTellerMenu.ApplyWithValidateCLI が
        // 共有する判定）そのものは、DuplicateAddress の除外を含めて下の IsBlocking_* が検証する
        // （このブロックは中止判定のロジックを再実装しない。実装を変えてもテストが追従しない事態を避けるため）。

        [Test]
        public void ValidateIssues_OnlyGroupWillBeCreated_DoesNotTriggerAbort()
        {
            var resolution = Resolution(new AddressCandidate("Missing", "addr"));
            var result = AddressTellerApplier.Validate(Ctx(), resolution, ExistingGroupNames(), autoCreateMissingGroups: true);

            var issues = new List<ValidationResult> { result };

            Assert.AreEqual(ValidationStatus.GroupWillBeCreated, result.Status);
            Assert.IsFalse(issues.Any(i => !i.IsOk),
                "GroupWillBeCreated（IsOk=true）のみの場合、ApplyFlow/Menu の中止判定は false（中止しない）になるべき。");
        }

        [Test]
        public void ValidateIssues_ContainsRealError_TriggersAbort()
        {
            var resolution = Resolution(new AddressCandidate("Missing", "addr"));
            var result = AddressTellerApplier.Validate(Ctx(), resolution, ExistingGroupNames(), autoCreateMissingGroups: false);

            var issues = new List<ValidationResult> { result };

            Assert.AreEqual(ValidationStatus.GroupNotFound, result.Status);
            Assert.IsTrue(issues.Any(i => !i.IsOk),
                "GroupNotFound（IsOk=false）が含まれる場合、ApplyFlow/Menu の中止判定は true（中止する）になるべき。");
        }

        [Test]
        public void ApplyAutoCreate_RealErrorMixedWithGroupWillBeCreated_StillTriggersAbort()
        {
            // 1件は AutoCreate により GroupWillBeCreated（IsOk=true）、もう1件は別アセットで
            // GroupNotFound（IsOk=false、AutoCreate無効相当）となるケースを混在させる。
            var willBeCreated = AddressTellerApplier.Validate(
                Ctx("guid-1"), Resolution(new AddressCandidate("Missing", "addr")), ExistingGroupNames(), autoCreateMissingGroups: true);
            var notFound = AddressTellerApplier.Validate(
                Ctx("guid-2"), Resolution(new AddressCandidate("StillMissing", "addr")), ExistingGroupNames(), autoCreateMissingGroups: false);

            var issues = new List<ValidationResult> { willBeCreated, notFound };

            Assert.IsTrue(issues.Any(i => !i.IsOk), "IsOk=false の要素が1件でも含まれれば中止判定は true になるべき。");
        }

        // --- ValidationResult.IsBlocking に対する判定（AddressTellerApplyFlow.Run /
        //     AddressTellerMenu.ApplyWithValidateCLI が共有する中止判定の基準） ---
        //
        // DuplicateAddress は書き込みを止めない報告専用ステータスであり、IsOk=false（HasWritableDuplicate=true）
        // であっても Apply/Validate 自体を中止する理由にしてはならない（design-decisions.md 参照）。
        // ここでは ValidationResult.IsBlocking そのものを直接検証する（上の ValidateIssues_* が古い
        // `issues.Any(i => !i.IsOk)` を再実装していたことで、実装を変えてもテストが追従しない問題が
        // あったため、実物の公開プロパティを使う）。

        [Test]
        public void IsBlocking_OnlyManagedDuplicateAddress_ReturnsFalse()
        {
            var duplicate = new ValidationResult(null, ValidationStatus.DuplicateAddress, "dup", hasWritableDuplicate: true);
            Assert.IsFalse(duplicate.IsOk, "前提条件: HasWritableDuplicate=true は IsOk=false のはず。");

            var issues = new List<ValidationResult> { duplicate };

            Assert.IsFalse(issues.Any(i => i.IsBlocking),
                "DuplicateAddress は IsOk=false であっても、書き込みを止めない報告専用ステータスのため中止理由にしてはならない。");
        }

        [Test]
        public void IsBlocking_DuplicateAddressMixedWithRealError_ReturnsTrue()
        {
            var duplicate = new ValidationResult(null, ValidationStatus.DuplicateAddress, "dup", hasWritableDuplicate: true);
            var notFound = AddressTellerApplier.Validate(
                Ctx("guid-1"), Resolution(new AddressCandidate("Missing", "addr")), ExistingGroupNames(), autoCreateMissingGroups: false);

            var issues = new List<ValidationResult> { duplicate, notFound };

            Assert.IsTrue(issues.Any(i => i.IsBlocking),
                "DuplicateAddress とは無関係な実際の問題（GroupNotFound）が1件でもあれば中止すべき。");
        }

        [Test]
        public void IsBlocking_OnlyUnmanagedDuplicateAddress_ReturnsFalse()
        {
            var duplicate = new ValidationResult(null, ValidationStatus.DuplicateAddress, "dup", hasWritableDuplicate: false);
            Assert.IsTrue(duplicate.IsOk, "前提条件: HasWritableDuplicate=false は IsOk=true のはず。");

            var issues = new List<ValidationResult> { duplicate };

            Assert.IsFalse(issues.Any(i => i.IsBlocking));
        }

        // --- AddressTellerApplyFlow.HasNoChanges に対する判定 ---
        //
        // 差分ゼロでも Warning 相当の issue（IsOk=true。例: 管理外同士の DuplicateAddress）だけが残っている場合、
        // 「変化なし」として毎回のダイアログ表示を抑止すべきで、Error（IsOk=false）が1件でもあれば
        // 「変化なし」扱いにしてはならない。

        [Test]
        public void HasNoChanges_EmptyDiffNoIssues_ReturnsTrue()
        {
            var dryRun = new DryRunResult(new SnapshotDiff(), new List<ValidationResult>());

            Assert.IsTrue(AddressTellerApplyFlow.HasNoChanges(dryRun));
        }

        [Test]
        public void HasNoChanges_EmptyDiffWarningOnlyIssue_ReturnsTrue()
        {
            var warning = new ValidationResult(null, ValidationStatus.DuplicateAddress, "dup", hasWritableDuplicate: false);
            var dryRun = new DryRunResult(new SnapshotDiff(), new List<ValidationResult> { warning });

            Assert.IsTrue(AddressTellerApplyFlow.HasNoChanges(dryRun),
                "AddressTeller に直しようが無い通知専用の issue だけなら「変化なし」として扱うべき。");
        }

        [Test]
        public void HasNoChanges_EmptyDiffUnmatchedEntryKeptOnlyIssue_ReturnsTrue()
        {
            var notice = new ValidationResult(Ctx("guid-1"), ValidationStatus.UnmatchedEntryKept, "kept");
            var dryRun = new DryRunResult(new SnapshotDiff(), new List<ValidationResult> { notice });

            Assert.IsTrue(AddressTellerApplyFlow.HasNoChanges(dryRun),
                "UnmatchedEntryKept は IsOk=true の通知専用ステータスであり、これだけなら「変化なし」として扱うべき。");
        }

        [Test]
        public void HasNoChanges_EmptyDiffWithRealError_ReturnsFalse()
        {
            var notFound = AddressTellerApplier.Validate(
                Ctx("guid-1"), Resolution(new AddressCandidate("Missing", "addr")), ExistingGroupNames(), autoCreateMissingGroups: false);
            var dryRun = new DryRunResult(new SnapshotDiff(), new List<ValidationResult> { notFound });

            Assert.IsFalse(AddressTellerApplyFlow.HasNoChanges(dryRun),
                "書き込みを見送るべき実際の問題（GroupNotFound）が1件でもあれば「変化なし」扱いにしてはならない。");
        }
    }
}

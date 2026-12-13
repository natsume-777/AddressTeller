using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// <see cref="AddressTellerAutomation.Describe"/> が、公開メソッド・結果の語彙・設定値と食い違わないことの確認。
    /// 公開メソッドを反射で列挙して Describe の操作一覧と照合するので、操作を足したのに Describe を更新し忘れると落ちる。
    /// 設定は専用の一時ファイルへ切り替える（本番の設定を読み書きしない）。
    /// </summary>
    public class AddressTellerAutomationDescribeTests : AddressTellerOperationDialogFixture
    {
        private bool _playing;
        private bool _compiling;
        private bool _updating;
        private Func<bool> _originalIsPlaying;
        private Func<bool> _originalIsCompiling;
        private Func<bool> _originalIsUpdating;

        [SetUp]
        public void SetUpDescribe()
        {
            _originalIsPlaying = AutomationGuard.s_isPlaying;
            _originalIsCompiling = AutomationGuard.s_isCompiling;
            _originalIsUpdating = AutomationGuard.s_isUpdating;
            _playing = false;
            _compiling = false;
            _updating = false;
            AutomationGuard.s_isPlaying = () => _playing;
            AutomationGuard.s_isCompiling = () => _compiling;
            AutomationGuard.s_isUpdating = () => _updating;
        }

        [TearDown]
        public void TearDownDescribe()
        {
            AutomationGuard.s_isPlaying = _originalIsPlaying;
            AutomationGuard.s_isCompiling = _originalIsCompiling;
            AutomationGuard.s_isUpdating = _originalIsUpdating;
        }

        private static AutomationDescription Describe()
            => JsonUtility.FromJson<AutomationDescription>(AddressTellerAutomation.Describe());

        private static MethodInfo[] PublicOperations()
            => typeof(AddressTellerAutomation)
                .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName)
                .ToArray();

        private static string TypeText(Type type)
        {
            if (type == typeof(bool)) return "bool";
            if (type == typeof(int?)) return "int?";
            if (type == typeof(string)) return "string";
            if (type == typeof(IReadOnlyList<string>)) return "IReadOnlyList<string>";
            if (type == typeof(AddressTellerOperationResult)) return "AddressTellerOperationResult";
            if (type == typeof(ClearScope)) return "ClearScope";
            if (type == typeof(SnapshotRestoreMode)) return "SnapshotRestoreMode";
            Assert.Fail($"Describe の型表記を決めていない型: {type}。表記を足し、AutomationOperationCatalog と合わせること。");
            return null;
        }

        private static string DefaultText(ParameterInfo parameter)
        {
            if (!parameter.HasDefaultValue) return string.Empty;
            var value = parameter.DefaultValue;
            if (value == null || value is DBNull) return "null";
            if (value is bool flag) return flag ? "true" : "false";
            if (value is Enum) return value.ToString();
            return Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        // ---------------------------------------------------------------------------------
        // 公開メソッドとの一致
        // ---------------------------------------------------------------------------------

        [Test]
        public void Operations_AreExactlyThePublicMethodsOfTheFacade()
        {
            var methods = PublicOperations();
            var described = Describe().Operations.Select(o => o.Name).ToList();

            Assert.AreEqual(methods.Length, methods.Select(m => m.Name).Distinct().Count(), "公開メソッドの名前は重複させない（オーバーロードを持たない）。");
            CollectionAssert.AreEquivalent(methods.Select(m => m.Name).ToList(), described,
                "AddressTellerAutomation の公開メソッドと Describe() の操作一覧が食い違う。AutomationOperationCatalog に足すこと。");
            Assert.AreEqual(described.Count, described.Distinct().Count());
        }

        [Test]
        public void Operations_ParametersAndReturnsMatchTheMethodSignatures()
        {
            var described = Describe().Operations.ToDictionary(o => o.Name);

            foreach (var method in PublicOperations())
            {
                var operation = described[method.Name];
                Assert.AreEqual(TypeText(method.ReturnType), operation.Returns, method.Name);

                var parameters = method.GetParameters();
                CollectionAssert.AreEqual(parameters.Select(p => p.Name).ToList(), operation.Parameters.Select(p => p.Name).ToList(), method.Name);
                for (var i = 0; i < parameters.Length; i++)
                {
                    Assert.AreEqual(TypeText(parameters[i].ParameterType), operation.Parameters[i].Type, $"{method.Name}.{parameters[i].Name}");
                    Assert.AreEqual(DefaultText(parameters[i]), operation.Parameters[i].Default, $"{method.Name}.{parameters[i].Name}");
                    Assert.IsNotEmpty(operation.Parameters[i].Description, $"{method.Name}.{parameters[i].Name}");
                }
            }
        }

        [Test]
        public void Operations_EachHasAKnownCategoryAndASummary()
        {
            var description = Describe();
            var categories = description.Categories.Select(c => c.Name).ToList();

            CollectionAssert.AreEquivalent(new[] { "Read", "AppendOnly", "TwoStep", "Sync" }, categories);
            foreach (var operation in description.Operations)
            {
                CollectionAssert.Contains(categories, operation.Category, operation.Name);
                Assert.IsNotEmpty(operation.Summary, operation.Name);
            }

            Assert.AreEqual("Sync", description.Operations.Single(o => o.Name == "RefreshAssetDatabase").Category);
            Assert.AreEqual("Read", description.Operations.Single(o => o.Name == "Validate").Category);
        }

        [Test]
        public void Operations_DefaultsAreDescribed_ForValidateAndTheDetailLimit()
        {
            var operations = Describe().Operations.ToDictionary(o => o.Name);

            var failOnUnmatched = operations["Validate"].Parameters.Single(p => p.Name == "failOnUnmatched");
            Assert.AreEqual("false", failOnUnmatched.Default);

            var detailLimit = operations["Validate"].Parameters.Single(p => p.Name == "detailLimit");
            Assert.AreEqual("null", detailLimit.Default);
            StringAssert.Contains(AddressTellerOperationResult.DefaultDetailLimit.ToString(CultureInfo.InvariantCulture), detailLimit.Description);
        }

        // ---------------------------------------------------------------------------------
        // 語彙
        // ---------------------------------------------------------------------------------

        [Test]
        public void Outcomes_CoverTheWholeVocabulary_WithAMeaningAndAnAction()
        {
            var outcomes = Describe().Outcomes;

            CollectionAssert.AreEquivalent(AddressTellerOutcomes.All, outcomes.Select(o => o.Name).ToList());
            foreach (var outcome in outcomes)
            {
                Assert.IsNotEmpty(outcome.Meaning, outcome.Name);
                Assert.IsNotEmpty(outcome.RecommendedAction, outcome.Name);
            }
        }

        [Test]
        public void RefusalReasons_CoverTheWholeVocabulary_WithAMeaningAndAnAction()
        {
            var reasons = Describe().RefusalReasons;

            CollectionAssert.AreEquivalent(AddressTellerRefusalReasons.All, reasons.Select(r => r.Name).ToList());
            foreach (var reason in reasons)
            {
                Assert.IsNotEmpty(reason.Meaning, reason.Name);
                Assert.IsNotEmpty(reason.RecommendedAction, reason.Name);
            }
        }

        [Test]
        public void RefusalReasons_RecommendedActionsFollowThePolicy()
        {
            var reasons = Describe().RefusalReasons.ToDictionary(r => r.Name, r => r.RecommendedAction);

            StringAssert.Contains("human", reasons[AddressTellerRefusalReasons.PlayMode]);
            StringAssert.Contains("Wait", reasons[AddressTellerRefusalReasons.Compiling]);
            StringAssert.Contains("Wait", reasons[AddressTellerRefusalReasons.Updating]);
            StringAssert.Contains("Wait", reasons[AddressTellerRefusalReasons.Reentrant]);
            StringAssert.Contains("human", reasons[AddressTellerRefusalReasons.AddressablesNotConfigured]);
            StringAssert.Contains("Fix the argument", reasons[AddressTellerRefusalReasons.PathOutOfScope]);
            StringAssert.Contains("Fix the argument", reasons[AddressTellerRefusalReasons.InvalidArgument]);
            StringAssert.Contains("Do not loop automatically", reasons[AddressTellerRefusalReasons.PlanMismatch]);
            StringAssert.Contains("human", reasons[AddressTellerRefusalReasons.PlanMismatch]);
            StringAssert.Contains("RefreshAssetDatabase", reasons[AddressTellerRefusalReasons.UnresolvedPackages]);
            StringAssert.Contains("Show the Validate result", reasons[AddressTellerRefusalReasons.ValidationFailed]);
            StringAssert.Contains("Do nothing", reasons[AddressTellerRefusalReasons.NoUndoTarget]);
            StringAssert.Contains("Do nothing", reasons[AddressTellerRefusalReasons.AutoSnapshotProtected]);
        }

        // ---------------------------------------------------------------------------------
        // 案内の中身
        // ---------------------------------------------------------------------------------

        [Test]
        public void Identity_HasSchemaVersionPackageVersionAndEditorPid()
        {
            var description = Describe();

            Assert.AreEqual(AddressTellerOperationResult.CurrentSchemaVersion, description.SchemaVersion);
            Assert.AreEqual(AddressTellerSnapshotService.GetPackageVersion(), description.PackageVersion);
            Assert.AreEqual(System.Diagnostics.Process.GetCurrentProcess().Id, description.EditorPid);
            Assert.AreEqual(AddressTellerOperationResult.DefaultDetailLimit, description.DefaultDetailLimit);
            Assert.IsNotEmpty(description.Purpose);
            Assert.IsEmpty(description.Error);
        }

        [Test]
        public void Workflow_StartsWithRefreshAssetDatabase_AndMentionsAutoApplyOnImport()
        {
            var workflow = Describe().Workflow;

            Assert.GreaterOrEqual(workflow.Count, 3);
            StringAssert.StartsWith("Call RefreshAssetDatabase first", workflow[0]);
            StringAssert.Contains("Auto-apply on import", workflow[0]);
            StringAssert.Contains("CompilationStarted", workflow[0]);
            Assert.IsTrue(workflow.Any(step => step.Contains("planId") && step.Contains("human")), "プレビュー → 人間に提示 → 実行の手順。");
        }

        [Test]
        public void ReadingResults_SayThatExecutedOnAReadMeansNothingWasWritten()
        {
            var notes = Describe().ReadingResults;

            Assert.IsTrue(notes.Any(n => n.Contains("\"Executed\"") && n.Contains("Read") && n.Contains("does not mean anything was written")));
            Assert.IsTrue(notes.Any(n => n.Contains("Truncated")));
            Assert.IsTrue(notes.Any(n => n.Contains("open vocabularies")));
        }

        [Test]
        public void Safety_SaysToConfirmWithAHumanOnExceedsConfiguredLimit_AndNotToLoopOnPlanMismatch()
        {
            var safety = Describe().Safety;

            Assert.IsTrue(safety.Any(s => s.Contains("ExceedsConfiguredLimit=true") && s.Contains("ask a human")));
            Assert.IsTrue(safety.Any(s => s.Contains("PlanMismatch") && s.Contains("do not retry automatically")));
            Assert.IsTrue(safety.Any(s => s.Contains("not a human's approval")));
        }

        [Test]
        public void Results_DescribeTheFileAndHowToMatchARecoveredResult()
        {
            var results = Describe().Results;

            Assert.AreEqual("Library/AddressTeller/LastOperationResult.json", results.FileRelativePath);
            Assert.AreEqual(LastOperationResultFile.AbsolutePath, results.FileAbsolutePath);
            var notes = string.Join("\n", results.Notes);
            StringAssert.Contains("return value", notes);
            StringAssert.Contains("timeout", notes);
            StringAssert.Contains("GetLastResultJson before calling the operation again", notes);
            StringAssert.Contains("RequestedPlanId", notes);
            StringAssert.Contains("EditorPid", notes);
            StringAssert.Contains("PreExecutionSnapshotPath", notes);
            StringAssert.Contains("never a second application", notes);
        }

        [Test]
        public void Description_DoesNotContainAnyExecutionMechanismSyntax()
        {
            var json = AddressTellerAutomation.Describe();

            foreach (var forbidden in new[] { "unity command", "script eval", "-executeMethod", "-batchmode", "unity job", "--timeout", "--detach" })
                StringAssert.DoesNotContain(forbidden, json);
            StringAssert.Contains("automation.md", json, "実行手段ごとの手順は文書を指す。");
        }

        [Test]
        public void Description_IsEnglishOnly()
        {
            // 絶対パスはプロジェクトの置き場所しだいで日本語を含みうるので、文面の検査からは外す。
            var description = Describe();
            description.Results.FileAbsolutePath = string.Empty;
            foreach (var value in description.Settings.Values.Where(v => v.Name == "SnapshotFolder"))
                value.Value = string.Empty;
            var json = JsonUtility.ToJson(description);

            // JsonUtility はエスケープせず UTF-8 のまま出す。日本語（かな・漢字）が混ざっていないこと。
            Assert.IsFalse(json.Any(c => (c >= '぀' && c <= 'ヿ') || (c >= '一' && c <= '鿿')));
        }

        // ---------------------------------------------------------------------------------
        // 設定値
        // ---------------------------------------------------------------------------------

        [Test]
        public void Settings_ReflectTheCurrentValues()
        {
            AddressTellerSettings.MaxStaleRemovalsPerRun = 7;
            AddressTellerSettings.AutoSnapshotBeforeApplyAll = false;
            AddressTellerSettings.AutoSnapshotRetention = 4;
            AddressTellerSettings.PostprocessEnabled = true;
            AddressTellerSettings.CleanupStaleEntries = true;

            var settings = Describe().Settings;
            string Value(string name) => settings.Values.Single(v => v.Name == name).Value;

            Assert.IsTrue(settings.Available);
            Assert.IsEmpty(settings.Error);
            Assert.AreEqual("7", Value("MaxStaleRemovalsPerRun"));
            Assert.AreEqual("false", Value("AutoSnapshotBeforeApplyAll"));
            Assert.AreEqual("4", Value("AutoSnapshotRetention"));
            Assert.AreEqual("true", Value("AutoApplyOnImport"));
            Assert.AreEqual("true", Value("CleanupStaleEntries"));
            Assert.AreEqual("false", Value("StrictRuleOverlaps"));
            Assert.AreEqual(AddressTellerSettings.GetSnapshotFolderAbsolutePath(), Value("SnapshotFolder"));
            Assert.IsTrue(settings.Values.All(v => !string.IsNullOrEmpty(v.Meaning)));
        }

        [Test]
        public void Settings_BrokenSettingsFile_LeavesTheValuesEmptyWithTheReason_AndStillDescribes()
        {
            File.WriteAllText(AddressTellerSettingsAsset.AbsoluteFilePath, "not a settings file");
            AddressTellerSettingsAsset.ResetInMemoryState();

            var description = Describe();

            Assert.IsFalse(description.Settings.Available);
            Assert.IsNotEmpty(description.Settings.Error);
            Assert.IsNotEmpty(description.Settings.Values, "名前と意味は載せる。");
            Assert.IsTrue(description.Settings.Values.All(v => v.Value == string.Empty));
            Assert.IsNotEmpty(description.Operations, "設定が壊れていても操作一覧は返す。");
            Assert.IsEmpty(description.Error);
        }

        [Test]
        public void Describe_InPlayModeCompilingOrUpdating_StillDescribes_WhereGuardedOperationsRefuse()
        {
            _playing = true;
            _compiling = true;
            _updating = true;

            // Describe はガード（AutomationGuard.Run）を通らない。同じ状態で、ガードを通る操作は断られることを先に確かめて、
            // 「ガードが効く状態で Describe が通った」ことを検査にする。
            var guarded = AddressTellerAutomation.ListSnapshots();
            Assert.AreEqual(AddressTellerOutcomes.Refused, guarded.Outcome, "前提: この状態ではガードを通る操作は断られる。");

            var description = Describe();

            Assert.IsNotEmpty(description.Operations);
            Assert.IsNotEmpty(description.RefusalReasons);
            Assert.IsEmpty(description.Error);
            Assert.IsTrue(description.Settings.Available);
        }

        [Test]
        public void Categories_ReadMeaning_SaysTheTextOperationsAreNotGuardedAndHaveNoOutcome()
        {
            var read = Describe().Categories.Single(c => c.Name == "Read").Meaning;

            StringAssert.Contains("GetLastResultJson", read);
            StringAssert.Contains("Describe", read);
            StringAssert.Contains("not refused", read);
            StringAssert.Contains("no Outcome", read);
        }

        [Test]
        public void RefusalReasons_RuleConfigureFailed_DoesNotBlameACompileError()
        {
            // Configure() が投げるのは実行時の例外。コンパイルエラーはそもそも Configure まで届かない。
            var meaning = Describe().RefusalReasons.Single(r => r.Name == AddressTellerRefusalReasons.RuleConfigureFailed).Meaning;

            StringAssert.DoesNotContain("compile error", meaning);
            StringAssert.Contains("exception", meaning);
        }

        [Test]
        public void Settings_AutoSnapshotBeforeApplyAll_SaysAutoApplyOnImportAndTheCliAreNotCovered()
        {
            var meaning = Describe().Settings.Values.Single(v => v.Name == "AutoSnapshotBeforeApplyAll").Meaning;

            StringAssert.Contains("Auto-apply on import", meaning);
            StringAssert.Contains("CLI", meaning);
            StringAssert.Contains("never take one", meaning);
        }

        [Test]
        public void Describe_WhenTheSettingsGateCheckThrows_ReportsTheReasonInsteadOfThrowing()
        {
            var original = AutomationDescriptionBuilder.s_settingsGateError;
            AutomationDescriptionBuilder.s_settingsGateError = () => throw new InvalidOperationException("gate exploded");
            try
            {
                var description = Describe();

                Assert.IsFalse(description.Settings.Available);
                StringAssert.Contains("gate exploded", description.Settings.Error);
                Assert.IsNotEmpty(description.Operations);
            }
            finally
            {
                AutomationDescriptionBuilder.s_settingsGateError = original;
            }
        }
    }
}

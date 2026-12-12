using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// 結果 JSON の契約（キー名・語彙・SchemaVersion の扱い）を固定するテスト。キー名の変更は SchemaVersion を上げる事案なので、
    /// ここが落ちたら意図した変更かどうかを確認する。
    /// </summary>
    public class AutomationResultContractTests
    {
        private static readonly Regex KeyLine = new Regex(@"^(?<indent>\s*)""(?<key>[A-Za-z]+)"":", RegexOptions.Multiline);

        // 全パーツを 1 件ずつ埋めた結果。キー骨格の抽出に使う（空配列は要素のキーが出ないため）。
        private static AddressTellerOperationResult Populated()
        {
            var state = new AddressTellerEntryState { Address = "a", GroupName = "g", Labels = new List<string> { "l" } };
            var entry = new AddressTellerEntryChange { Guid = "g1", Path = "p", ChangeType = "Changed", Before = state, After = state, Note = "n" };
            return new AddressTellerOperationResult
            {
                Outcome = AddressTellerOutcomes.Previewed,
                RefusalReason = AddressTellerRefusalReasons.PlanMismatch,
                Summary = new AddressTellerResultSummary { ItemCounts = new List<AddressTellerResultCount> { new AddressTellerResultCount() } },
                Cautions = new List<string> { "c" },
                Issues = new List<AddressTellerResultIssue> { new AddressTellerResultIssue() },
                PlannedChanges = new AddressTellerChangeSet { Entries = new List<AddressTellerEntryChange> { entry } },
                AppliedChanges = new AddressTellerChangeSet { Entries = new List<AddressTellerEntryChange> { entry } },
                Items = new List<AddressTellerResultItem> { new AddressTellerResultItem { Labels = new List<string> { "l" } } },
                Snapshots = new List<AddressTellerSnapshotInfo> { new AddressTellerSnapshotInfo() },
                ExplainAssets = new List<AddressTellerExplainAsset>
                {
                    new AddressTellerExplainAsset
                    {
                        Rules = new List<AddressTellerExplainRule> { new AddressTellerExplainRule { ProducedLabels = new List<string> { "l" } } },
                    },
                },
                PlanMismatch = new AddressTellerPlanMismatch { Examples = new List<AddressTellerPlanMismatchExample> { new AddressTellerPlanMismatchExample() } },
                Details = new AddressTellerOperationDetails { PackageCheck = new AddressTellerPackageCheckInfo { Names = new List<string> { "x" } } },
            };
        }

        // キーを入れ子のパス（A.B.C）で出現順に並べる。深さはインデント幅の相対的な大きさで決めるので、
        // インデントが何スペース（またはタブ）でも結果は変わらない。配列要素の繰り返しは先頭の出現だけ数える。
        private static List<string> KeySkeleton(string json)
        {
            var seen = new HashSet<string>();
            var keys = new List<string>();
            var path = new List<string>();
            var indents = new List<int>();
            foreach (System.Text.RegularExpressions.Match m in KeyLine.Matches(json))
            {
                var indent = m.Groups["indent"].Length;
                while (indents.Count > 0 && indents[indents.Count - 1] > indent)
                {
                    indents.RemoveAt(indents.Count - 1);
                    path.RemoveAt(path.Count - 1);
                }
                if (indents.Count > 0 && indents[indents.Count - 1] == indent)
                    path.RemoveAt(path.Count - 1);
                else
                    indents.Add(indent);
                path.Add(m.Groups["key"].Value);
                var full = string.Join(".", path);
                if (seen.Add(full)) keys.Add(full);
            }
            // 最上位（ルートオブジェクトの直下）を基準にするため、先頭の深さ分の入れ子は無い前提（ルートの "{" 行はキーではない）。
            return keys;
        }

        [Test]
        public void ToJson_TopLevelKeys_AreExactlyTheContract()
        {
            var keys = KeySkeleton(Populated().ToJson()).Where(k => !k.Contains('.')).ToArray();

            CollectionAssert.AreEqual(new[]
            {
                "SchemaVersion", "PackageVersion", "Operation", "Outcome", "RefusalReason", "Message", "OperationId", "PlanId", "RequestedPlanId",
                "StartedAtUtc", "FinishedAtUtc", "EditorPid", "WriteStarted", "PartiallyApplied", "PreExecutionSnapshotPath",
                "PlannedMatchesActual", "Truncated", "Summary", "Cautions", "Issues", "PlannedChanges", "AppliedChanges", "Items",
                "Snapshots", "ExplainAssets", "PlanMismatch", "Details",
            }.OrderBy(k => k, StringComparer.Ordinal), keys.OrderBy(k => k, StringComparer.Ordinal));
        }

        [Test]
        public void ToJson_NestedKeys_AreExactlyTheContract()
        {
            var keys = new HashSet<string>(KeySkeleton(Populated().ToJson()));

            var expected = new[]
            {
                "Summary.Text", "Summary.IssueCount", "Summary.NoticeCount", "Summary.ItemCount", "Summary.ItemCounts", "Summary.ItemCounts.Name", "Summary.ItemCounts.Count",
                "Issues.Path", "Issues.Status", "Issues.Message", "Issues.Blocking", "Issues.Ok",
                "Items.Kind", "Items.Id", "Items.Name", "Items.GroupName", "Items.Path", "Items.Reason", "Items.Detail", "Items.Labels",
                "Snapshots.Path", "Snapshots.FileName", "Snapshots.Kind", "Snapshots.CapturedAtIso", "Snapshots.Comment", "Snapshots.EntryCount", "Snapshots.LoadError",
                "ExplainAssets.Path", "ExplainAssets.ValidationStatus", "ExplainAssets.ValidationMessage", "ExplainAssets.IsExcluded", "ExplainAssets.Rules",
                "ExplainAssets.Rules.RuleSource", "ExplainAssets.Rules.GroupName", "ExplainAssets.Rules.Description", "ExplainAssets.Rules.Outcome",
                "ExplainAssets.Rules.ProducedAddress", "ExplainAssets.Rules.ProducedLabels", "ExplainAssets.Rules.ErrorMessage",
                "PlanMismatch.PreviousPlanId", "PlanMismatch.CurrentPlanId", "PlanMismatch.PreviousPlanAvailable", "PlanMismatch.Complete",
                "PlanMismatch.AppearedCount", "PlanMismatch.DisappearedCount", "PlanMismatch.ModifiedCount", "PlanMismatch.Examples",
                "PlanMismatch.Examples.Change", "PlanMismatch.Examples.Kind", "PlanMismatch.Examples.Id", "PlanMismatch.Examples.Path", "PlanMismatch.Examples.Description",
                "Details.StaleRemovalCount", "Details.MaxStaleRemovalsPerRun", "Details.ExceedsConfiguredLimit", "Details.UndoAvailable", "Details.CheckExitCode",
                "Details.CompilationStarted", "Details.AutoApplyOnImport", "Details.SnapshotEntryCount", "Details.PendingImportCount", "Details.PackageCheck",
                "Details.PackageCheck.Checked", "Details.PackageCheck.Names", "Details.PackageCheck.Error",
            };
            // PlannedChanges と AppliedChanges は同じ型なので、期待値も 1 つの一覧から両方に展開する（手書きで片方を落とさない）。
            var changeSetKeys = new[]
            {
                "AddedCount", "RemovedCount", "ChangedCount", "Entries",
                "Entries.Guid", "Entries.Path", "Entries.ChangeType", "Entries.Note",
                "Entries.Before", "Entries.Before.Address", "Entries.Before.GroupName", "Entries.Before.Labels",
                "Entries.After", "Entries.After.Address", "Entries.After.GroupName", "Entries.After.Labels",
            };
            expected = expected
                .Concat(changeSetKeys.Select(k => "PlannedChanges." + k))
                .Concat(changeSetKeys.Select(k => "AppliedChanges." + k))
                .ToArray();
            var nested = keys.Where(k => k.Contains('.')).ToArray();

            CollectionAssert.AreEquivalent(expected, nested);
        }

        [Test]
        public void ToJson_OutcomeAndRefusalReason_AreStrings()
        {
            var json = Populated().ToJson();

            StringAssert.Contains("\"Outcome\": \"Previewed\"", json);
            StringAssert.Contains("\"RefusalReason\": \"PlanMismatch\"", json);
        }

        [Test]
        public void FromJson_RoundTripsFields()
        {
            var original = Populated();
            original.PlanId = "plan-1";
            original.Message = "m";

            var back = AddressTellerOperationResult.FromJson(original.ToJson());

            Assert.IsNotNull(back);
            Assert.AreEqual("plan-1", back.PlanId);
            Assert.AreEqual(AddressTellerOutcomes.Previewed, back.Outcome);
            Assert.AreEqual(1, back.PlannedChanges.Entries.Count);
            Assert.AreEqual("l", back.PlannedChanges.Entries[0].Before.Labels[0]);
        }

        [Test]
        public void FromJson_NewerSchemaVersion_ReturnsNullAndWarns()
        {
            var result = new AddressTellerOperationResult { SchemaVersion = AddressTellerOperationResult.CurrentSchemaVersion + 1 };
            LogAssert.Expect(LogType.Warning, new Regex(".*"));

            Assert.IsNull(AddressTellerOperationResult.FromJson(result.ToJson()));
        }

        [Test]
        public void NewResult_HasCurrentSchemaVersion()
        {
            Assert.AreEqual(AddressTellerOperationResult.CurrentSchemaVersion, new AddressTellerOperationResult().SchemaVersion);
        }

        [Test]
        public void Outcomes_AreExactlyTheContract()
        {
            CollectionAssert.AreEquivalent(
                new[] { "Previewed", "NoChanges", "Executed", "Refused", "Failed" },
                AddressTellerOutcomes.All);
            Assert.AreEqual(AddressTellerOutcomes.All.Length, AddressTellerOutcomes.All.Distinct().Count());
        }

        [Test]
        public void RefusalReasons_AreExactlyTheContract()
        {
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "PlayMode", "Compiling", "Updating", "AddressablesNotConfigured", "SettingsLoadFailed", "LedgerLoadFailed",
                    "RuleConfigureFailed", "ValidationFailed", "DuplicateAssetEntry", "SnapshotSaveFailed", "SnapshotLoadFailed",
                    "NoUndoTarget", "PathOutOfScope", "InvalidArgument", "OwnershipUnknown", "PlanMismatch", "Reentrant", "UnresolvedPackages", "AutoSnapshotProtected",
                },
                AddressTellerRefusalReasons.All);
            Assert.AreEqual(AddressTellerRefusalReasons.All.Length, AddressTellerRefusalReasons.All.Distinct().Count());
        }

        [Test]
        public void VocabularyAllArrays_MatchThePublicConstants()
        {
            Assert.AreEqual(ConstValues(typeof(AddressTellerOutcomes)), AddressTellerOutcomes.All.OrderBy(v => v, StringComparer.Ordinal).ToArray());
            Assert.AreEqual(ConstValues(typeof(AddressTellerRefusalReasons)), AddressTellerRefusalReasons.All.OrderBy(v => v, StringComparer.Ordinal).ToArray());
        }

        private static string[] ConstValues(Type type)
            => type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
                .Where(f => f.IsLiteral)
                .Select(f => (string)f.GetRawConstantValue())
                .OrderBy(v => v, StringComparer.Ordinal)
                .ToArray();

        [Test]
        public void ExplainReport_ToJson_KeysAreStable()
        {
            var report = new AddressTellerExplainReport
            {
                Assets = new List<AddressTellerExplainAsset>
                {
                    new AddressTellerExplainAsset { Rules = new List<AddressTellerExplainRule> { new AddressTellerExplainRule { ProducedLabels = new List<string> { "l" } } } },
                },
            };

            var keys = KeySkeleton(report.ToJson());

            CollectionAssert.AreEqual(new[]
            {
                "Assets", "Assets.Path", "Assets.IsExcluded", "Assets.ValidationStatus", "Assets.ValidationMessage", "Assets.Rules",
                "Assets.Rules.RuleSource", "Assets.Rules.GroupName", "Assets.Rules.Description", "Assets.Rules.Outcome",
                "Assets.Rules.ProducedAddress", "Assets.Rules.ProducedLabels", "Assets.Rules.ErrorMessage",
            }, keys);
        }
    }
}

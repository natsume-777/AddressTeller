using System;
using System.Collections.Generic;

namespace AddressTeller.Editor
{
    // Describe() が返す JSON の形。JsonUtility でシリアライズするため、フィールドは public で継承は使わない。
    // 利用者（エージェント）が読むための説明文書で、結果 DTO のような固定された契約ではない
    // （キーは追加されうる）。型は internal のまま、JSON の文字列だけを公開する。

    /// <summary>Describe() の全体。</summary>
    [Serializable]
    internal sealed class AutomationDescription
    {
        /// <summary>結果 JSON のスキーマ版（<see cref="AddressTellerOperationResult.SchemaVersion"/>）。</summary>
        public int SchemaVersion = AddressTellerOperationResult.CurrentSchemaVersion;

        public string PackageVersion = "";

        /// <summary>この API が何かの 1 文の説明。</summary>
        public string Purpose = "";

        /// <summary>この Editor のプロセス ID。結果ファイルの EditorPid と比べて、書き込み中のクラッシュを見分けるのに使う。</summary>
        public int EditorPid;

        /// <summary>Describe 自体の組み立てで問題があったときの理由。通常は空。</summary>
        public string Error = "";

        /// <summary>自動化 API を実行する手順を書いた文書への案内（特定の実行手段の構文は載せない）。</summary>
        public string Documentation = "";

        public List<AutomationVocabularyEntry> Categories = new();
        public List<AutomationOperationDescription> Operations = new();
        public List<AutomationVocabularyEntry> Outcomes = new();
        public List<AutomationVocabularyEntry> RefusalReasons = new();

        /// <summary>推奨ワークフロー（順番に行う手順）。</summary>
        public List<string> Workflow = new();

        /// <summary>結果の読み方。</summary>
        public List<string> ReadingResults = new();

        /// <summary>安全のために守ること。</summary>
        public List<string> Safety = new();

        /// <summary>結果の受け取り方（返り値と結果ファイル）。</summary>
        public AutomationResultFileDescription Results = new();

        public int DefaultDetailLimit;

        /// <summary>判断に効く設定値。</summary>
        public AutomationSettingsDescription Settings = new();
    }

    /// <summary>名前・意味・推奨行動の組。操作の分類、Outcome、RefusalReason の説明に使う。</summary>
    [Serializable]
    internal sealed class AutomationVocabularyEntry
    {
        public string Name = "";
        public string Meaning = "";

        /// <summary>呼び出し側が取るべき行動。意味だけで足りるときは空。</summary>
        public string RecommendedAction = "";
    }

    /// <summary>操作 1 つの説明。</summary>
    [Serializable]
    internal sealed class AutomationOperationDescription
    {
        /// <summary><see cref="AddressTellerAutomation"/> の public メソッド名。</summary>
        public string Name = "";

        /// <summary>Categories のいずれか（"Read" / "AppendOnly" / "TwoStep" / "Sync"）。</summary>
        public string Category = "";

        /// <summary>返り値の型（"AddressTellerOperationResult" か "string"）。</summary>
        public string Returns = "";

        public string Summary = "";
        public List<AutomationParameterDescription> Parameters = new();
    }

    /// <summary>操作の引数 1 つの説明。</summary>
    [Serializable]
    internal sealed class AutomationParameterDescription
    {
        public string Name = "";

        /// <summary>C# の型名（"bool"、"int?"、"string"、"IReadOnlyList&lt;string&gt;" など）。</summary>
        public string Type = "";

        /// <summary>既定値の C# リテラル（"false"、"null" など）。必須の引数は空。</summary>
        public string Default = "";

        public string Description = "";
    }

    /// <summary>結果の受け取り方。</summary>
    [Serializable]
    internal sealed class AutomationResultFileDescription
    {
        /// <summary>プロジェクトルートからの相対パス。</summary>
        public string FileRelativePath = "";

        public string FileAbsolutePath = "";
        public List<string> Notes = new();
    }

    /// <summary>設定値の一覧。読めなかったときは Available が false で、各値は空文字になる。</summary>
    [Serializable]
    internal sealed class AutomationSettingsDescription
    {
        public bool Available;

        /// <summary>Available が false のとき、その理由。</summary>
        public string Error = "";

        public List<AutomationSettingValue> Values = new();
    }

    /// <summary>設定値 1 つ。値は文字列にそろえる（"true"、"10"、パスなど）。</summary>
    [Serializable]
    internal sealed class AutomationSettingValue
    {
        public string Name = "";

        /// <summary>現在の値。読めなかったときは空。</summary>
        public string Value = "";

        /// <summary>この値が操作の判断にどう効くか。</summary>
        public string Meaning = "";
    }
}

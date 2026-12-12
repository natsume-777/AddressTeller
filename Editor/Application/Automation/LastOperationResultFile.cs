using System;
using System.IO;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 最後に実行した操作の結果を残すファイル（<c>Library/AddressTeller/LastOperationResult.json</c>）。
    /// 返り値を受け取り損ねた呼び出し側（実行手段のタイムアウトなど）が回収するための口で、ファイルの内容は
    /// <see cref="AddressTellerOperationResult.ToJson"/> そのもの。ここは読む側だけを持つ。
    /// </summary>
    internal static class LastOperationResultFile
    {
        /// <summary>プロジェクトルートからの相対パス（"/" 区切り）。</summary>
        internal const string RelativePath = "Library/AddressTeller/LastOperationResult.json";

        /// <summary>ファイルの場所の上書き（テスト用。null なら既定の場所）。差し替えたら TearDown で戻すこと。</summary>
        internal static string s_pathOverride;

        /// <summary>結果ファイルの絶対パス。</summary>
        internal static string AbsolutePath
        {
            get
            {
                if (!string.IsNullOrEmpty(s_pathOverride)) return s_pathOverride;
                var projectRoot = Path.GetDirectoryName(Application.dataPath);
                return Path.GetFullPath(Path.Combine(projectRoot, RelativePath));
            }
        }

        /// <summary>
        /// 結果ファイルの内容をそのまま返す。ファイルが無ければ空文字。読めない・結果の形でないときは、
        /// 理由を載せた <see cref="AddressTellerOutcomes.Failed"/> の結果の JSON を返す（例外は投げない）。
        /// </summary>
        internal static string ReadJson()
        {
            try
            {
                var path = AbsolutePath;
                if (!File.Exists(path)) return string.Empty;

                var text = File.ReadAllText(path);

                // 書き込み中のクラッシュなどで壊れたファイルを、結果として返さない。必須フィールドを確かめる。
                // FromJson が null を返す理由は 2 つある（JSON として読めた結果が null＝空・"null" など、スキーマ版が新しすぎる）。
                // 利用者に正しい対処を伝えるため、先に素の読み込みで区別する。
                if (JsonUtility.FromJson<AddressTellerOperationResult>(text) == null)
                    return FailedJson($"The last result file is empty or is not a JSON object, so it is not an operation result: {path}");

                var parsed = AddressTellerOperationResult.FromJson(text);
                if (parsed == null)
                    return FailedJson($"The last result file was written by a newer schema version and cannot be read: {path}");
                if (parsed.SchemaVersion <= 0 || string.IsNullOrEmpty(parsed.Operation))
                    return FailedJson($"The last result file is not a valid operation result (SchemaVersion or Operation is missing): {path}");

                return text;
            }
            catch (Exception e)
            {
                return FailedJson($"The last result file could not be read: {e.Message}");
            }
        }

        private static string FailedJson(string message)
            => AutomationResultConverter.Fail(AutomationResultConverter.Begin("GetLastResultJson"), message).ToJson();
    }
}

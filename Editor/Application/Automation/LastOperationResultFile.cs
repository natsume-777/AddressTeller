using System;
using System.IO;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 最後に実行した操作の結果を残すファイル（<c>Library/AddressTeller/LastOperationResult.json</c>）。
    /// 返り値を受け取り損ねた呼び出し側（実行手段のタイムアウトなど）が回収するための口で、ファイルの内容は
    /// <see cref="AddressTellerOperationResult.ToJson"/> そのもの。書くのは 2 段階操作の実行呼び出し（planId あり）だけで、
    /// 書き込み着手時の Running（Outcome と FinishedAtUtc が空）と、終了時の最終結果で上書きする。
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
        /// 結果をファイルへ書く（既存の内容は上書き）。書き込みの失敗は操作の結果に影響させない: 例外にせず、Warning を出すだけにする。
        /// 書き込み中のクラッシュで壊れたファイルが残らないよう、一時ファイルへ書いてから置き換える。
        /// </summary>
        internal static void TryWrite(AddressTellerOperationResult result)
        {
            var temp = string.Empty;
            try
            {
                var path = AbsolutePath;
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                temp = path + ".tmp";
                File.WriteAllText(temp, result.ToJson());
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[AddressTeller] The last-result file could not be written ({e.GetType().Name}: {e.Message}). The result of the operation is not affected.");
                try
                {
                    if (!string.IsNullOrEmpty(temp) && File.Exists(temp)) File.Delete(temp);
                }
                catch (Exception)
                {
                    // 一時ファイルの掃除に失敗しても、できることはない（次の書き込みで上書きされる）。
                }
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

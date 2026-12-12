using System;
using UnityEditor;

namespace AddressTeller.Editor
{
    /// <summary>
    /// メニュー・管理ウィンドウが確認や通知に使うモーダルダイアログの差し替え点。既定では
    /// <see cref="EditorUtility.DisplayDialog(string, string, string, string)"/> を呼ぶが、EditMode テストが実モーダルを開かずに
    /// 本文・ボタン名・呼び出し順を検証し、選択を決め打ちできるようにしている
    /// （<see cref="AddressTellerApplyFlow.s_confirmApply"/> と同じ「テスト用シーム」の考え方。
    /// テストは差し替え後、TearDown で必ず既定値へ戻すこと）。
    /// </summary>
    internal static class AddressTellerDialogs
    {
        /// <summary>
        /// 確認ダイアログ（2択）を表示する処理。引数は順にタイトル・メッセージ・ok・cancel のボタン名、
        /// 戻り値は <see cref="EditorUtility.DisplayDialog(string, string, string, string)"/> と同じ（ok が選ばれたら true）。
        /// </summary>
        internal static Func<string, string, string, string, bool> s_confirm =
            (title, message, ok, cancel) => EditorUtility.DisplayDialog(title, message, ok, cancel);

        /// <summary>
        /// 「OK」だけのお知らせダイアログを表示する処理。引数はタイトルとメッセージ。
        /// 既定では <see cref="EditorUtility.DisplayDialog(string, string, string)"/> を "OK" で呼ぶ。
        /// </summary>
        internal static Action<string, string> s_notify =
            (title, message) => EditorUtility.DisplayDialog(title, message, "OK");
    }
}

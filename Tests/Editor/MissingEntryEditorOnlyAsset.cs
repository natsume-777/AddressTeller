using UnityEngine;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// テストアセンブリ（Editor 専用）で定義した ScriptableObject。<c>Editor/</c> フォルダ配下に保存すると
    /// 「パスがエントリとして無効」かつ「メインの型が Editor アセンブリに属する」アセットになり、Addressables の
    /// <c>CreateOrMoveEntry</c> が null を返す状況を作れる（AddressTellerMissingEntryRepairTests が使う）。
    /// ScriptableObject はファイル名とクラス名を一致させる必要があるため、専用ファイルに置いている。
    /// </summary>
    public sealed class MissingEntryEditorOnlyAsset : ScriptableObject
    {
    }
}

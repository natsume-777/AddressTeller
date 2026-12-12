using System;

namespace AddressTeller.Editor
{
    /// <summary>
    /// 設定ゲート（<see cref="AddressTellerSettingsAsset.EnsureLoaded"/>）が失敗した理由。設定ファイルが読めなかったのか、
    /// ラベル台帳が読めなかったのかを、Plan に持たせて結果 DTO の拒否理由（SettingsLoadFailed / LedgerLoadFailed）に使う。
    /// ゲートはこの 2 つをまとめて 1 つの失敗として返すため、見分けは設定ファイルだけを読む
    /// <see cref="AddressTellerSettingsAsset.LoadSettingsFile"/> で行う（設定ファイルが読めるのに失敗したなら台帳）。
    /// </summary>
    internal sealed class SettingsGateFailure
    {
        internal SettingsGateFailure(bool isLedger, string error)
        {
            IsLedger = isLedger;
            Error = error ?? string.Empty;
        }

        /// <summary>true ならラベル台帳の失敗、false なら設定ファイルの失敗。</summary>
        internal bool IsLedger { get; }

        /// <summary>ゲートが返した失敗理由。</summary>
        internal string Error { get; }

        /// <summary>失敗したゲートの結果から作る。成功していれば null。</summary>
        internal static SettingsGateFailure From(SettingsGateResult gate)
        {
            if (gate.Success) return null;
            var isLedger = AddressTellerSettingsAsset.LoadSettingsFile().Success;
            return new SettingsGateFailure(isLedger, gate.Error);
        }
    }
}

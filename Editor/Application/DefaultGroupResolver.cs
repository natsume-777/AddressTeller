using System.Linq;
using UnityEditor.AddressableAssets.Settings;

namespace AddressTeller.Editor
{
    /// <summary>
    /// GroupDefault() の解決先グループを、副作用なしで求める。
    /// </summary>
    internal static class DefaultGroupResolver
    {
        /// <summary>
        /// <see cref="AddressableAssetSettings.DefaultGroup"/> と同じ選び方でデフォルトグループを返す。
        /// m_DefaultGroup が指すグループが書き込み可能ならそれ、参照先が無い／ReadOnly なら、先頭の書き込み可能なグループ。
        /// 書き込み可能なグループが 1 つも無ければ null を返す。
        /// </summary>
        /// <remarks>
        /// グループを作らず、m_DefaultGroup も書き換えない。<see cref="AddressableAssetSettings.DefaultGroup"/> の getter は、
        /// 書き込み可能なグループが 0 個のときに Default Local Group を作成して保存し、参照先が無い／ReadOnly のときは
        /// m_DefaultGroup を書き換えるため、Plan・Validate・CLI のような「何も書かない」経路から呼べない。
        /// <see cref="AddressableAssetGroup.IsDefaultGroup"/> も内部でその getter を呼ぶので使わない。
        /// 代わりに、副作用のない <see cref="AddressableAssetGroup.Default"/> と
        /// <see cref="AddressableAssetGroup.CanBeSetAsDefault"/> だけで同じ選び方を再現する。
        /// 注意: <c>g.Default</c> は group.Settings 経由で m_DefaultGroup と比べる。グループの m_Settings が null だと、
        /// 渡した settings ではなくプロジェクト既定の settings と比べることになる。settings.groups にあるグループは、
        /// CreateGroup とデシリアライズ後の Initialize で m_Settings が入る前提で書いているが、この前提は未検証。
        /// </remarks>
        /// <returns>解決できたグループ。書き込み可能なグループが無ければ null。</returns>
        internal static AddressableAssetGroup Resolve(AddressableAssetSettings settings)
        {
            var referenced = settings.groups.FirstOrDefault(g => g != null && g.Default);
            if (referenced != null && referenced.CanBeSetAsDefault())
                return referenced;

            return settings.groups.FirstOrDefault(g => g != null && g.CanBeSetAsDefault());
        }
    }
}

using System;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// スナップショットのファイルが増減したことを、開いている管理ウィンドウなどへ知らせる口。
    /// ファサード（Application 層）が、EntryPoints 層のウィンドウを直接参照せずに「保存・削除した」と伝えるために使う
    /// （層の依存は EntryPoints → Application の一方向）。管理ウィンドウは開いている間だけ購読して一覧を作り直す。
    /// ドメインリロードで購読は消え、ウィンドウは OnEnable で購読し直す。
    /// </summary>
    internal static class SnapshotFilesChanged
    {
        /// <summary>スナップショットのファイルが増減した。</summary>
        internal static event Action Raised;

        /// <summary>
        /// 購読者へ知らせる。購読者の例外は互いと呼び出し元へ伝えず、Console に残す（知らせる側の操作は成功済みのため）。
        /// </summary>
        internal static void Notify()
        {
            var handlers = Raised;
            if (handlers == null) return;

            foreach (var handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action)handler)();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }
    }
}

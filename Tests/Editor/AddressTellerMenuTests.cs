using NUnit.Framework;
using System;
using System.Text.RegularExpressions;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using UnityEngine.TestTools;

namespace AddressTeller.Editor.Tests
{
    /// <summary>
    /// AddressableAssetSettings が存在しない環境でメニューが安全に失敗することを確認する。
    /// </summary>
    /// <remarks>
    /// メニューが読む設定は AddressTellerMenu.s_getAddressableSettings で null に差し替える。
    /// 実プロジェクトの設定には触れず、設定があるプロジェクトでも必ず実行される。
    /// </remarks>
    public class AddressTellerMenuTests
    {
        private Func<AddressableAssetSettings> _originalGetSettings;

        [SetUp]
        public void SetUp()
        {
            _originalGetSettings = AddressTellerMenu.s_getAddressableSettings;
            AddressTellerMenu.s_getAddressableSettings = () => null;
        }

        [TearDown]
        public void TearDown()
        {
            AddressTellerMenu.s_getAddressableSettings = _originalGetSettings;
        }

        [Test]
        public void ApplyAll_WhenSettingsNull_LogsError()
        {
            LogAssert.Expect(LogType.Error, new Regex("AddressableAssetSettings"));
            AddressTellerMenu.ApplyAll();
        }

        [Test]
        public void Validate_WhenSettingsNull_LogsError()
        {
            LogAssert.Expect(LogType.Error, new Regex("AddressableAssetSettings"));
            AddressTellerMenu.Validate();
        }
    }
}

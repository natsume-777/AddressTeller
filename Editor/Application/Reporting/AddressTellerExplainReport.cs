using System;
using System.Collections.Generic;
using UnityEngine;

namespace AddressTeller.Editor
{
    /// <summary>
    /// Structured result of explaining how rules evaluate assets, for CI and external tools.
    /// Composed of public fields since it is serialized with JsonUtility.
    /// </summary>
    [Serializable]
    public sealed class AddressTellerExplainReport
    {
        /// <summary>One element per explained asset, in Ordinal order of path.</summary>
        public List<AddressTellerExplainAsset> Assets = new();

        /// <summary>Serializes this report to pretty-printed JSON via <see cref="JsonUtility"/>.</summary>
        public string ToJson() => JsonUtility.ToJson(this, true);

        /// <summary>Deserializes a report previously produced by <see cref="ToJson"/>.</summary>
        public static AddressTellerExplainReport FromJson(string json) => JsonUtility.FromJson<AddressTellerExplainReport>(json);
    }

    /// <summary>Explain result for one asset.</summary>
    [Serializable]
    public sealed class AddressTellerExplainAsset
    {
        /// <summary>Asset path.</summary>
        public string Path;

        /// <summary>True when the asset was excluded from evaluation (by the asset filter).</summary>
        public bool IsExcluded;

        /// <summary>Name of the <see cref="AddressTeller.Editor.ValidationStatus"/> value (for example "ConflictingAddress"). Empty string when excluded.</summary>
        public string ValidationStatus;

        /// <summary>Human-readable validation message. Empty string when excluded.</summary>
        public string ValidationMessage;

        /// <summary>Evaluation details, one per rule.</summary>
        public List<AddressTellerExplainRule> Rules = new();
    }

    /// <summary>Evaluation detail of one rule for one asset.</summary>
    [Serializable]
    public sealed class AddressTellerExplainRule
    {
        /// <summary>Description of where the rule came from (rule class and condition).</summary>
        public string RuleSource;

        /// <summary>Name of the group the rule targets.</summary>
        public string GroupName;

        /// <summary>Description of the rule's condition.</summary>
        public string Description;

        /// <summary>Name of the evaluation outcome (for example "Matched"). A string because JsonUtility cannot serialize enums by name.</summary>
        public string Outcome;

        /// <summary>The address the rule produced. Empty string unless the rule matched and produces an address.</summary>
        public string ProducedAddress;

        /// <summary>Labels the rule produced.</summary>
        public List<string> ProducedLabels = new();

        /// <summary>Exception message when the rule threw. Empty string otherwise.</summary>
        public string ErrorMessage;
    }
}

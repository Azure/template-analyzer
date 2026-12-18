// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Microsoft.Azure.Templates.Analyzer.Types;
using Newtonsoft.Json;

namespace Microsoft.Azure.Templates.Analyzer.Core.BuiltInRuleTests
{
    [JsonObject]
    public class TestConfiguration
    {
        [JsonProperty]
        public string Template;

        [JsonProperty]
        public ExpectedRuleFailure[] ReportedFailures;

        public string RuleId { get; set; }

        public string DisplayName { get; set; }
    }

    [JsonObject]
    public class ExpectedRuleFailure
    {
        [JsonProperty]
        public int LineNumber;

        [JsonProperty]
        public ValueOrigin ValueOrigin = ValueOrigin.Literal;
    }
}

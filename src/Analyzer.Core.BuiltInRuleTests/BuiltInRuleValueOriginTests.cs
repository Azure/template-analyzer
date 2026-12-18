// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;

namespace Microsoft.Azure.Templates.Analyzer.Core.BuiltInRuleTests
{
    /// <summary>
    /// Checks which built-in rule failures are supported by the template and supplied inputs.
    /// </summary>
    [TestClass]
    public class BuiltInRuleValueOriginTests
    {
        private static readonly TemplateAnalyzer analyzer = TemplateAnalyzer.Create(
            includeNonSecurityRules: false, includePowerShellRules: false);

        [TestMethod]
        [DataRow(null, DisplayName = "Backend URL contains a placeholder")]
        [DataRow("""
            { "parameters": { "serviceName": { "value": "apim" }, "functionAppName": { "value": "app" } } }
            """, DisplayName = "Backend URL uses supplied names")]
        public void AnalyzeTemplate_BackendUrlExists_RetainsAllAuthenticationFailures(string parameters)
        {
            const string ruleId = "TA-000038";
            var config = JsonConvert.DeserializeObject<TestConfiguration[]>(
                File.ReadAllText(Path.Combine("Tests", ruleId, $"{ruleId}.json")))
                .Single(test => test.Template == "APIMService.json");
            var expectedLines = config.ReportedFailures.Select(f => f.LineNumber).ToArray();

            var failures = Analyze(ruleId, config.Template, parameters).Where(e => !e.Passed).ToArray();
            var results = failures.SelectMany(e => e.GetFailedResults()).ToArray();

            Assert.AreEqual(6, failures.Length);
            CollectionAssert.AreEquivalent(expectedLines, results.Select(r => r.SourceLocation.LineNumber).ToArray());
            CollectionAssert.AreEquivalent(expectedLines, results.Where(IsSourceBacked).Select(r => r.SourceLocation.LineNumber).ToArray());
        }

        [TestMethod]
        [DataRow(null, ValueOrigin.UnresolvedExpression, DisplayName = "The second protocol is a placeholder")]
        [DataRow("http", ValueOrigin.ResolvedExpression, DisplayName = "The second protocol is HTTP")]
        [DataRow("https", null, DisplayName = "The second protocol is HTTPS")]
        public void AnalyzeTemplate_MixedProtocols_LiteralHttpProvesTheRuleFails(string protocol, ValueOrigin? secondFailure)
        {
            var parameters = protocol == null ? null : $$"""{ "parameters": { "protocol": { "value": "{{protocol}}" } } }""";
            var evaluation = Analyze("TA-000029", "MixedProtocols.json", parameters).Single();
            Assert.IsFalse(evaluation.Passed);

            // The literal also rules out both the empty-array and missing-property alternatives.
            const string protocols = "resources[0].properties.protocols";
            var expected = new[]
            {
                (protocols + "[0]", ValueOrigin.Literal),
                (protocols, ValueOrigin.Literal),
                (protocols, ValueOrigin.Literal)
            }.ToList();
            if (secondFailure.HasValue)
            {
                expected.Add((protocols + "[1]", secondFailure.Value));
            }

            CollectionAssert.AreEquivalent(expected, evaluation.GetFailedResults().Select(r => (r.JsonPath, r.ValueOrigin)).ToArray());
        }

        [TestMethod]
        [DataRow("direct", ValueOrigin.UnresolvedExpression, DisplayName = "Secure Bicep property")]
        [DataRow("aliased", ValueOrigin.UnresolvedExpression, DisplayName = "Property with a secure type alias")]
        [DataRow("ordinary", ValueOrigin.ResolvedExpression, DisplayName = "Non-secure sibling property")]
        public void AnalyzeTemplate_SuppliedObject_UsesTheAccessedMembersSecurity(string member, ValueOrigin expectedOrigin)
        {
            const string parameters = """
                { "parameters": { "input": { "value": { "direct": "false", "aliased": "false", "ordinary": "false" } } } }
                """;
            var result = Analyze("TA-000004", "SecureMembers.bicep", parameters)
                .Where(e => !e.Passed)
                .SelectMany(e => e.GetFailedResults())
                .Single(r => r.JsonPath == $"resources.{member}.properties.httpsOnly");

            Assert.AreEqual(expectedOrigin, result.ValueOrigin);
        }

        [TestMethod]
        public void AnalyzeTemplate_ComputedPropertyName_MissingHttpsOnlyDependsOnTheInput()
        {
            IEvaluation Scan(string input = null) =>
                Analyze("TA-000004", "ComputedProperty.bicep",
                    input == null ? null : $$"""{ "parameters": { "input": { "value": "{{input}}" } } }""").Single();

            Assert.IsTrue(Scan("httpsOnly").Passed);
            var otherKey = Scan("clientCertEnabled");
            Assert.IsFalse(otherKey.Passed);
            Assert.IsTrue(IsSourceBacked(otherKey.GetFailedResults().Single()));

            var placeholder = Scan();
            Assert.IsFalse(placeholder.Passed);
            var failure = placeholder.GetFailedResults().Single();
            Assert.AreEqual("resources[0].properties.httpsOnly", failure.JsonPath);
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, failure.ValueOrigin);
        }

        private static bool IsSourceBacked(Result result) =>
            result.ValueOrigin is ValueOrigin.Literal or ValueOrigin.ResolvedExpression;

        private static IEvaluation[] Analyze(string ruleId, string template, string parameters = null)
        {
            var path = Path.GetFullPath(Path.Combine("Tests", ruleId, template));
            return analyzer.AnalyzeTemplate(File.ReadAllText(path), path, parameters)
                .Where(e => e.RuleId == ruleId && e.HasResults)
                .ToArray();
        }
    }
}

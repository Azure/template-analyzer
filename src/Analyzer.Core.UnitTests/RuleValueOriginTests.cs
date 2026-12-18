// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Linq;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Microsoft.Azure.Templates.Analyzer.Core.UnitTests
{
    [TestClass]
    public class RuleValueOriginTests
    {
        private const string Template = """
            {
              "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
              "contentVersion": "1.0.0.0",
              "parameters": {
                "kind": { "type": "string", "allowedValues": [ "other", "special" ] },
                "flag": { "type": "bool" }
              },
              "resources": [{
                "type": "Contoso.ScannerTests/widgets", "apiVersion": "2021-04-01", "name": "widget", "location": "eastus",
                "kind": "[parameters('kind')]",
                "properties": {
                  "mode": "insecure",
                  "enabled": true,
                  "flag": "[parameters('flag')]"
                }
              }]
            }
            """;

        [TestMethod]
        public void AnalyzeTemplate_DeclaredContainerAndKey_OnlyTheValueDependsOnThePlaceholder()
        {
            const string alternatives = """
                { "allOf": [
                  { "path": "properties", "hasValue": false },
                  { "path": "properties.flag", "exists": false },
                  { "path": "properties.flag", "equals": false }
                ] }
                """;

            var results = Analyze(alternatives);
            CollectionAssert.AreEqual(
                new[] { ValueOrigin.Literal, ValueOrigin.Literal, ValueOrigin.UnresolvedExpression },
                results.Select(result => result.ValueOrigin).ToArray());
        }

        [TestMethod]
        public void AnalyzeTemplate_WhereSkipsAPotentiallyPassingAlternative_RequiresAKnownCondition()
        {
            const string alternatives = """
                { "path": "properties.mode", "equals": "secure" },
                {
                  "where": { "path": "kind", "equals": "special" },
                  "allOf": [ { "path": "properties.enabled", "equals": true } ]
                }
                """;

            var failure = Analyze(alternatives).Single();
            Assert.AreEqual("resources[0].properties.mode", failure.JsonPath);
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, failure.ValueOrigin);
            CollectionAssert.Contains(failure.ConditionJsonPaths.ToArray(), "resources[0].kind");

            Assert.AreEqual(ValueOrigin.ResolvedExpression, Analyze(alternatives, "other").Single().ValueOrigin);
            Assert.AreEqual(0, Analyze(alternatives, "special").Length);
        }

        [TestMethod]
        public void AnalyzeTemplate_AllOfHasNoApplicableChildren_PreservesTheSkippedCondition()
        {
            const string alternatives = """
                { "path": "properties.mode", "equals": "secure" },
                { "allOf": [{
                  "where": { "path": "kind", "equals": "special" },
                  "allOf": [ { "path": "properties.enabled", "equals": true } ]
                }] }
                """;

            Assert.AreEqual(ValueOrigin.UnresolvedExpression, Analyze(alternatives).Single().ValueOrigin);
            Assert.AreEqual(0, Analyze(alternatives, "special").Length);
        }

        [TestMethod]
        public void AnalyzeTemplate_NestedAlternativesHaveIndependentFailures_ReportsOnlyTheKnownFailures()
        {
            const string alternatives = """
                { "allOf": [
                  { "path": "properties.mode", "equals": "secure" },
                  { "anyOf": [ { "path": "properties.flag", "equals": false }, { "path": "kind", "equals": "special" } ] }
                ] },
                { "allOf": [
                  { "path": "properties.enabled", "equals": false },
                  { "anyOf": [ { "path": "kind", "equals": "special" }, { "path": "properties.flag", "equals": false } ] }
                ] }
                """;

            var results = Analyze(alternatives);
            Assert.AreEqual(6, results.Length);
            CollectionAssert.AreEquivalent(
                new[] { "resources[0].properties.mode", "resources[0].properties.enabled" },
                results.Where(r => r.ValueOrigin == ValueOrigin.Literal).Select(r => r.JsonPath).ToArray());
            Assert.AreEqual(4, results.Count(r => r.ValueOrigin == ValueOrigin.UnresolvedExpression));
        }

        [TestMethod]
        [DataRow("other", DisplayName = "Both the placeholder and the literal match")]
        [DataRow("special", DisplayName = "Only the literal matches")]
        public void AnalyzeTemplate_WhereHasAnIndependentMatch_AnUnknownAlternativeDoesNotChangeApplicability(string kind)
        {
            string alternatives = $$"""
                {
                  "where": { "anyOf": [ { "path": "kind", "equals": "{{kind}}" }, { "path": "properties.enabled", "equals": true } ] },
                  "allOf": [ { "path": "properties.mode", "equals": "secure" } ]
                }
                """;

            Assert.AreEqual(ValueOrigin.Literal, Analyze(alternatives).Single().ValueOrigin);
        }

        private static Result[] Analyze(string alternatives, string kind = null)
        {
            var rules = $$"""
                [{
                  "id": "TEST", "name": "Alternatives", "severity": 2,
                  "shortDescription": "Test alternatives", "fullDescription": "Test alternatives",
                  "evaluation": { "resourceType": "Contoso.ScannerTests/widgets", "anyOf": [ {{alternatives}} ] }
                }]
                """;
            var parameters = kind == null ? null : $$"""
                { "parameters": { "kind": { "value": "{{kind}}" }, "flag": { "value": true } } }
                """;

            return TemplateAnalyzer.Create(false, false, rules).AnalyzeTemplate(Template, "widget.json", parameters)
                .Where(evaluation => !evaluation.Passed)
                .SelectMany(evaluation => evaluation.GetFailedResults())
                .ToArray();
        }
    }
}

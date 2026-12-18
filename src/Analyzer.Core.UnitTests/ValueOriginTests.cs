// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Microsoft.Azure.Templates.Analyzer.Core.UnitTests
{
    /// <summary>
    /// Tests that failed results report where the value that failed the rule comes from.
    /// The templates use a resource type that is not defined in Azure, so only the rules of the tests apply to them.
    /// </summary>
    [TestClass]
    public class ValueOriginTests
    {
        private const string Rules = """
            [
              {
                "id": "TEST-ENABLED", "name": "EnabledMustBeFalse", "severity": 2,
                "shortDescription": "The enabled property must be false.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/widgets",
                  "allOf": [ { "path": "properties.enabled", "equals": false } ]
                }
              },
              {
                "id": "TEST-MISSING", "name": "RequiredSettingMustExist", "severity": 2,
                "shortDescription": "The required setting must exist.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/widgets",
                  "where": { "path": "name", "equals": "missingSetting" },
                  "allOf": [ { "path": "properties.requiredSetting", "exists": true } ]
                }
              },
              {
                "id": "TEST-WHERE", "name": "ConditionalMustBeFalse", "severity": 2,
                "shortDescription": "The conditional property must be false for the special kind.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/widgets",
                  "where": { "path": "kind", "equals": "special" },
                  "allOf": [ { "path": "properties.conditional", "equals": false } ]
                }
              },
              {
                "id": "TEST-RULES", "name": "RulesMustBeDisabled", "severity": 2,
                "shortDescription": "The rules must be disabled.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/widgets",
                  "allOf": [ { "path": "properties.rules[*].enabled", "equals": false } ]
                }
              },
              {
                "id": "TEST-ANYOF", "name": "PrimaryOrSecureModeMustBeSet", "severity": 2,
                "shortDescription": "The primary property must be true, or the mode must be secure.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/alternatives",
                  "anyOf": [
                    { "path": "properties.primary", "equals": true },
                    { "path": "properties.mode", "equals": "secure" }
                  ]
                }
              },
              {
                "id": "TEST-GROUPS", "name": "AuditMustBeMonitoredOrRetained", "severity": 2,
                "shortDescription": "The audit must go to the monitor and not to an endpoint, or be retained at least 90 days (or forever).", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/audits",
                  "anyOf": [
                    {
                      "allOf": [
                        { "path": "properties.monitor", "equals": true },
                        { "path": "properties.endpoint", "hasValue": false }
                      ]
                    },
                    { "path": "properties.retentionDays", "equals": 0 },
                    { "path": "properties.retentionDays", "greaterOrEquals": 90 }
                  ]
                }
              },
              {
                "id": "TEST-WILDCARD", "name": "AnyItemMustBeEnabledOrOtherMustExist", "severity": 2,
                "shortDescription": "An item must be enabled, or the other property must exist.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/wildcards",
                  "anyOf": [
                    { "path": "properties.items[*].enabled", "equals": true },
                    { "path": "properties.other", "exists": true }
                  ]
                }
              },
              {
                "id": "TEST-WILDCARD-WHERE", "name": "EnabledItemAllowsFallback", "severity": 2,
                "shortDescription": "An enabled item allows the fallback.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/guardedWildcards",
                  "anyOf": [
                    {
                      "where": { "path": "properties.items[*].enabled", "equals": true },
                      "allOf": [ { "path": "properties.fallback", "equals": true } ]
                    },
                    { "path": "properties.other", "exists": true }
                  ]
                }
              },
              {
                "id": "TEST-NESTEDWHERE", "name": "ModeMustBeSecureOrTheConditionalValuesBeSet", "severity": 2,
                "shortDescription": "The mode must be secure, or a must be true for the special kind and b must be false.", "fullDescription": "Rule for the tests.",
                "evaluation": {
                  "resourceType": "Contoso.ScannerTests/conditionals",
                  "anyOf": [
                    { "path": "properties.mode", "equals": "secure" },
                    {
                      "allOf": [
                        {
                          "where": { "path": "properties.kind", "equals": "special" },
                          "allOf": [ { "path": "properties.a", "equals": true } ]
                        },
                        { "path": "properties.b", "equals": false }
                      ]
                    }
                  ]
                }
              }
            ]
            """;

        private const string Enabled = "TEST-ENABLED:";
        private const string Missing = "TEST-MISSING:";
        private const string Conditional = "TEST-WHERE:";
        private const string PropertyRules = "TEST-RULES:";
        private const string ResolvedValuesJson = "ResolvedValues.json:";
        private const string ResolvedValuesBicep = "ResolvedValues.bicep:";
        private const string Resolved = ":" + nameof(ValueOrigin.ResolvedExpression);
        private const string Unresolved = ":" + nameof(ValueOrigin.UnresolvedExpression);
        private const string Literal = ":" + nameof(ValueOrigin.Literal);

        private static readonly TemplateAnalyzer analyzer = TemplateAnalyzer.Create(false, false, Rules);

        [TestMethod]
        [DataRow(
            "ResolvedValues.json",
            new[]
            {
                Enabled + ResolvedValuesJson + "20" + Resolved,
                Enabled + ResolvedValuesJson + "27" + Resolved,
                Enabled + ResolvedValuesJson + "34" + Resolved,
                Enabled + ResolvedValuesJson + "48" + Unresolved,
                Enabled + ResolvedValuesJson + "55" + Unresolved,
                Enabled + ResolvedValuesJson + "62" + Unresolved,
                Enabled + ResolvedValuesJson + "69" + Literal,
                Missing + ResolvedValuesJson + "76" + Literal,
            },
            DisplayName = "ARM template: parameters, variables and functions are resolved; missing and secure inputs, and the deployment are not")]
        [DataRow(
            "ResolvedValues.bicep",
            new[]
            {
                Enabled + ResolvedValuesBicep + "13" + Resolved,
                Enabled + ResolvedValuesBicep + "18" + Resolved,
                Enabled + ResolvedValuesBicep + "23" + Resolved,
                Enabled + ResolvedValuesBicep + "33" + Unresolved,
                Enabled + ResolvedValuesBicep + "38" + Unresolved,
                Enabled + ResolvedValuesBicep + "43" + Unresolved,
                Enabled + ResolvedValuesBicep + "48" + Literal,
                Missing + ResolvedValuesBicep + "53" + Literal,
            },
            DisplayName = "Bicep template: parameters, variables and functions are resolved; missing and secure inputs, and the deployment are not")]
        [DataRow(
            "ResolvedObjects.json",
            new[]
            {
                Enabled + "ResolvedObjects.json:17" + Resolved,
                Enabled + "ResolvedObjects.json:24" + Resolved,
                Enabled + "ResolvedObjects.json:31" + Unresolved,
                Enabled + "ResolvedObjects.json:38" + Literal,
            },
            DisplayName = "ARM template: objects supplied by parameters and variables")]
        [DataRow(
            "ResolvedObjects.bicep",
            new[]
            {
                Enabled + "ResolvedObjects.bicep:9" + Resolved,
                Enabled + "ResolvedObjects.bicep:14" + Resolved,
                Enabled + "ResolvedObjects.bicep:19" + Unresolved,
                Enabled + "ResolvedObjects.bicep:24" + Literal,
            },
            DisplayName = "Bicep template: objects supplied by parameters and variables")]
        [DataRow(
            "NestedResolvedValues.json",
            new[]
            {
                Enabled + "NestedResolvedValues.json:23" + Unresolved,
                Enabled + "NestedResolvedValues.json:30" + Literal,
            },
            DisplayName = "ARM template: nested templates have a scope of their own")]
        [DataRow(
            "NestedResolvedValues.bicep",
            new[]
            {
                Enabled + "NestedResolvedValuesModule.bicep:6" + Unresolved,
                Enabled + "NestedResolvedValuesModule.bicep:11" + Literal,
            },
            DisplayName = "Bicep template: modules have a scope of their own")]
        [DataRow(
            "ResolvedValuesLanguageVersion2.json",
            new[]
            {
                Enabled + "ResolvedValuesLanguageVersion2.json:15" + Resolved,
                Enabled + "ResolvedValuesLanguageVersion2.json:22" + Unresolved,
                Enabled + "ResolvedValuesLanguageVersion2.json:29" + Literal,

                // The copies of a resource with a symbolic name can't be located in the original template
                Enabled + "ResolvedValuesLanguageVersion2.json:1" + Unresolved,
                Enabled + "ResolvedValuesLanguageVersion2.json:1" + Unresolved,
            },
            DisplayName = "ARM template with language version 2: resources have symbolic names")]
        [DataRow(
            "ResolvedValuesLambdaAndCopy.json",
            new[]
            {
                Enabled + "ResolvedValuesLambdaAndCopy.json:14" + Resolved,
                Enabled + "ResolvedValuesLambdaAndCopy.json:22" + Resolved,
                Enabled + "ResolvedValuesLambdaAndCopy.json:22" + Resolved,
            },
            DisplayName = "ARM template: lambdas over known values, and the copies of a resource")]
        public void AnalyzeTemplate_TemplateWithExpressions_SetsValueOriginOfFailedResults(string templateName, string[] expectedResults)
        {
            CollectionAssert.AreEquivalent(expectedResults, GetFailedResults(templateName));
        }

        [TestMethod]
        [DataRow(
            "ResolvedValues.json",
            new[]
            {
                Enabled + ResolvedValuesJson + "34" + Resolved,
                Enabled + ResolvedValuesJson + "48" + Resolved,
                Enabled + ResolvedValuesJson + "55" + Unresolved,
                Enabled + ResolvedValuesJson + "62" + Unresolved,
                Enabled + ResolvedValuesJson + "69" + Literal,
                Missing + ResolvedValuesJson + "76" + Literal,
            },
            DisplayName = "ARM template")]
        [DataRow(
            "ResolvedValues.bicep",
            new[]
            {
                Enabled + ResolvedValuesBicep + "23" + Resolved,
                Enabled + ResolvedValuesBicep + "33" + Resolved,
                Enabled + ResolvedValuesBicep + "38" + Unresolved,
                Enabled + ResolvedValuesBicep + "43" + Unresolved,
                Enabled + ResolvedValuesBicep + "48" + Literal,
                Missing + ResolvedValuesBicep + "53" + Literal,
            },
            DisplayName = "Bicep template")]
        public void AnalyzeTemplate_ParametersWithSuppliedValues_UseTheSuppliedValues(string templateName, string[] expectedResults)
        {
            // Supplying a value for the parameter that has no default value makes the expressions that use it known.
            // The parameter that has a default value and the one that is secure are supplied or not as they were before.
            const string parameters = """
                {
                  "parameters": {
                    "enabledByDefault": { "value": false },
                    "withoutDefault": { "value": true }
                  }
                }
                """;

            CollectionAssert.AreEquivalent(expectedResults, GetFailedResults(templateName, parameters));
        }

        [TestMethod]
        public void AnalyzeTemplate_ExternalInputOverridesBicepDefault_DoesNotAffectOtherScenarios()
        {
            const string external = """
                {
                  "parameters": {
                    "enabledByDefault": { "expression": "[bool(externalInput('0'))]" },
                    "withoutDefault": { "value": true }
                  },
                  "externalInputDefinitions": { "0": { "kind": "test.value", "config": {} } }
                }
                """;
            const string supplied = """
                {
                  "parameters": {
                    "enabledByDefault": { "value": true },
                    "disabledByDefault": { "value": true },
                    "withoutDefault": { "value": true }
                  }
                }
                """;

            // The same parameter is read directly and through a variable.
            var unknown = GetEnabledFailures(external);
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, unknown[13]);
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, unknown[18]);

            var known = GetEnabledFailures(supplied);
            Assert.AreEqual(ValueOrigin.ResolvedExpression, known[13]);
            Assert.AreEqual(ValueOrigin.ResolvedExpression, known[18]);
            Assert.AreEqual(ValueOrigin.ResolvedExpression, known[28], "Supplied value overrides the passing default");
        }

        [TestMethod]
        [DataRow("""{ "value": "true" }""", DisplayName = "Supplied secure string")]
        [DataRow("""
            { "reference": {
                "keyVault": { "id": "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg/providers/Microsoft.KeyVault/vaults/kv" },
                "secretName": "flag"
            } }
            """, DisplayName = "Key Vault reference")]
        public void AnalyzeTemplate_SuppliedSecureBicepParameter_LeavesNonSecureInputsResolved(string assignment)
        {
            var failures = GetEnabledFailures($$"""
                { "parameters": { "withoutDefault": { "value": true }, "secretFlag": {{assignment}} } }
                """);

            Assert.AreEqual(ValueOrigin.ResolvedExpression, failures[13], "Omitted parameter with a default");
            Assert.AreEqual(ValueOrigin.ResolvedExpression, failures[33], "Supplied non-secure parameter");
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, failures[38], "Secure parameter");
        }

        [TestMethod]
        public void AnalyzeTemplate_SuppliedBicepObject_ResolvesPropertiesThroughVariables()
        {
            const string parameters = """
                {
                  "parameters": {
                    "settings": { "value": { "enabled": true } },
                    "withoutDefault": { "value": { "enabled": true } }
                  }
                }
                """;

            CollectionAssert.AreEquivalent(
                new[]
                {
                    Enabled + "ResolvedObjects.bicep:9" + Resolved,
                    Enabled + "ResolvedObjects.bicep:14" + Resolved,
                    Enabled + "ResolvedObjects.bicep:19" + Resolved,
                    Enabled + "ResolvedObjects.bicep:24" + Literal,
                },
                GetFailedResults("ResolvedObjects.bicep", parameters));
        }

        [TestMethod]
        [DataRow("[bool(parameters('items')[0].ordinary)]", ValueOrigin.ResolvedExpression, DisplayName = "Known sibling in a typed array")]
        [DataRow("[equals(parameters('items')[0].ordinary, parameters('items')[0].secret)]", ValueOrigin.UnresolvedExpression, DisplayName = "A known read cannot mask a later secure read")]
        [DataRow("[bool(parameters('items')[0][parameters('member')])]", ValueOrigin.UnresolvedExpression, DisplayName = "Computed member selection")]
        [DataRow("[contains(string(parameters('items')), 'true')]", ValueOrigin.UnresolvedExpression, DisplayName = "Reading the whole array includes secure values")]
        public void AnalyzeTemplate_TypedArrayDefault_FollowsMemberTypes(string expression, ValueOrigin expected)
        {
            var template = $$"""
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "languageVersion": "2.0",
                  "contentVersion": "1.0.0.0",
                  "definitions": {
                    "Settings": { "type": "object", "properties": {
                      "ordinary": { "type": "string" }, "secret": { "type": "securestring" }
                    } }
                  },
                  "parameters": {
                    "member": { "type": "string", "defaultValue": "secret" },
                    "items": { "type": "array", "items": { "$ref": "#/definitions/Settings" },
                      "defaultValue": [ { "ordinary": "true", "secret": "true" } ] }
                  },
                  "resources": {
                    "widget": {
                      "type": "Contoso.ScannerTests/widgets", "apiVersion": "2021-04-01", "name": "widget", "location": "eastus",
                      "properties": { "enabled": "{{expression}}" }
                    }
                  }
                }
                """;

            var failure = analyzer.AnalyzeTemplate(template, "typed.json").Single(e => e.RuleId == "TEST-ENABLED" && !e.Passed);
            Assert.AreEqual(expected, failure.GetFailedResults().Single().ValueOrigin);
        }

        [TestMethod]
        public void AnalyzeTemplate_ComputedNameFailedToEvaluate_CannotEstablishAbsence()
        {
            const string template = """
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "resources": [{
                    "type": "Contoso.ScannerTests/widgets", "apiVersion": "2021-04-01", "name": "missingSetting",
                    "properties": { "[string(div(1, 0))]": true }
                  }]
                }
                """;

            var failure = analyzer.AnalyzeTemplate(template, "computed.json").Single(e => e.RuleId == "TEST-MISSING" && !e.Passed);
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, failure.GetFailedResults().Single().ValueOrigin);
        }

        [TestMethod]
        public void AnalyzeTemplate_ParameterWithReferenceToSecret_DoesNotResolveTheExpressionsThatUseIt()
        {
            // The reference is replaced with a placeholder, which fails to be evaluated as the type of the parameter.
            // The expressions that the template processing could not evaluate are not resolved, even if their inputs are known.
            // As the processing stops because of the error, it can't be known that the template does not define the property that the rule needs.
            const string parameters = """
                {
                  "parameters": {
                    "enabledByDefault": { "value": false },
                    "withoutDefault": {
                      "reference": {
                        "keyVault": { "id": "/subscriptions/00000000-0000-0000-0000-000000000000/resourceGroups/rg/providers/Microsoft.KeyVault/vaults/kv" },
                        "secretName": "flag"
                      }
                    }
                  }
                }
                """;

            CollectionAssert.AreEquivalent(
                new[]
                {
                    Enabled + ResolvedValuesJson + "27" + Unresolved,
                    Enabled + ResolvedValuesJson + "34" + Resolved,
                    Enabled + ResolvedValuesJson + "48" + Unresolved,
                    Enabled + ResolvedValuesJson + "55" + Unresolved,
                    Enabled + ResolvedValuesJson + "62" + Unresolved,
                    Enabled + ResolvedValuesJson + "69" + Literal,
                    Missing + ResolvedValuesJson + "76" + Unresolved,
                },
                GetFailedResults("ResolvedValues.json", parameters));
        }

        [TestMethod]
        public void AnalyzeTemplate_RuleThatAppliesDependingOnValues_TakesThoseValuesIntoAccount()
        {
            // The properties that fail are literals in all of the resources, but the rule only applies to the ones of the special kind.
            // The kind of one of the resources comes from a placeholder, so the rule applies to it only because of the placeholder.
            CollectionAssert.AreEquivalent(
                new[]
                {
                    Conditional + "ResolvedConditions.json:15" + Literal,
                    Conditional + "ResolvedConditions.json:23" + Resolved,
                    Conditional + "ResolvedConditions.json:31" + Unresolved,
                },
                GetFailedResults("ResolvedConditions.json", ruleId: "TEST-WHERE"));
        }

        [TestMethod]
        public void AnalyzeTemplate_RuleThatAppliesDependingOnValuesSuppliedByParameters_UsesTheSuppliedValues()
        {
            const string parameters = """{ "parameters": { "placeholderKind": { "value": "special" } } }""";

            CollectionAssert.AreEquivalent(
                new[]
                {
                    Conditional + "ResolvedConditions.json:15" + Literal,
                    Conditional + "ResolvedConditions.json:23" + Resolved,
                    Conditional + "ResolvedConditions.json:31" + Resolved,
                },
                GetFailedResults("ResolvedConditions.json", parameters, ruleId: "TEST-WHERE"));
        }

        [TestMethod]
        public void AnalyzeTemplate_PropertiesCreatedByCopies_ReportTheOriginOfTheDefinitionOfTheCopy()
        {
            // The properties of the copies are not in the original template, so the origin is the one of the definition of the copy
            CollectionAssert.AreEquivalent(
                new[]
                {
                    PropertyRules + "ResolvedValuesPropertyCopy.json:14" + Literal,
                    PropertyRules + "ResolvedValuesPropertyCopy.json:23" + Resolved,
                    PropertyRules + "ResolvedValuesPropertyCopy.json:23" + Resolved,
                    PropertyRules + "ResolvedValuesPropertyCopy.json:32" + Unresolved,
                    PropertyRules + "ResolvedValuesPropertyCopy.json:41" + Unresolved,
                },
                GetFailedResults("ResolvedValuesPropertyCopy.json", ruleId: "TEST-RULES"));
        }

        [TestMethod]
        public void AnalyzeTemplate_PathsBelowExpressions_DistinguishesResolvedArraysFromFailedEvaluation()
        {
            const string template = """
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "parameters": { "settings": { "type": "array", "defaultValue": [ { "enabled": true } ] } },
                  "resources": [],
                  "outputs": {
                    "known": { "type": "array", "value": "[parameters('settings')]" },
                    "failed": { "type": "object", "value": "[createObject('enabled', div(1, 0))]" }
                  }
                }
                """;
            const string rules = """
                [{
                  "id": "TEST-OUTPUT", "name": "DisabledOutputs", "severity": 2,
                  "shortDescription": "Check outputs", "fullDescription": "Check outputs",
                  "evaluation": { "allOf": [
                    { "path": "outputs.known.value[0].enabled", "equals": false },
                    { "path": "outputs.failed.value.enabled", "equals": false }
                  ] }
                }]
                """;

            var failures = TemplateAnalyzer.Create(false, false, rules).AnalyzeTemplate(template, "outputs.json")
                .Single(evaluation => !evaluation.Passed).GetFailedResults();

            CollectionAssert.AreEquivalent(
                new[] { ("outputs.known.value[0].enabled", ValueOrigin.ResolvedExpression), ("outputs.failed.value.enabled", ValueOrigin.UnresolvedExpression) },
                failures.Select(result => (result.JsonPath, result.ValueOrigin)).ToArray());
        }

        [TestMethod]
        public void AnalyzeTemplate_RuleThatFailsWhenAllOfItsAlternativesFail_TakesTheValuesOfAllAlternativesIntoAccount()
        {
            // The rule only fails if the primary property is not true and the mode is not secure. If the value of any of them comes from a placeholder,
            // the rule could pass in a real deployment, so the origin of both failed results is the one that deserves less trust.
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "TEST-ANYOF:resources[0].properties.primary" + Literal,
                    "TEST-ANYOF:resources[0].properties.mode" + Literal,
                    "TEST-ANYOF:resources[1].properties.primary" + Unresolved,
                    "TEST-ANYOF:resources[1].properties.mode" + Unresolved,
                    "TEST-ANYOF:resources[2].properties.primary" + Resolved,
                    "TEST-ANYOF:resources[2].properties.mode" + Resolved,
                    "TEST-ANYOF:resources[3].properties.primary" + Literal,
                    "TEST-ANYOF:resources[3].properties.mode" + Literal,
                },
                GetFailedResultsByPath("ResolvedAlternatives.json", ruleId: "TEST-ANYOF"));
        }

        [TestMethod]
        public void AnalyzeTemplate_RuleThatFailsWhenAllOfItsAlternativesFailAndAValueIsSupplied_UsesTheSuppliedValue()
        {
            // The placeholder is not used for the mode that the parameters file supplies, so all of the values that failed the rule are known
            const string parameters = """{ "parameters": { "placeholderMode": { "value": "insecure" } } }""";

            CollectionAssert.AreEquivalent(
                new[]
                {
                    "TEST-ANYOF:resources[0].properties.primary" + Literal,
                    "TEST-ANYOF:resources[0].properties.mode" + Literal,
                    "TEST-ANYOF:resources[1].properties.primary" + Resolved,
                    "TEST-ANYOF:resources[1].properties.mode" + Resolved,
                    "TEST-ANYOF:resources[2].properties.primary" + Resolved,
                    "TEST-ANYOF:resources[2].properties.mode" + Resolved,
                    "TEST-ANYOF:resources[3].properties.primary" + Literal,
                    "TEST-ANYOF:resources[3].properties.mode" + Literal,
                },
                GetFailedResultsByPath("ResolvedAlternatives.json", parameters, ruleId: "TEST-ANYOF"));
        }

        [TestMethod]
        public void AnalyzeTemplate_AlternativeThatFailsBecauseOfOneValueThatIsKnown_DoesNotDependOnTheOtherValuesThatFailedInIt()
        {
            // The audit is not monitored and has an endpoint, or it is not retained long enough. The first alternative fails for sure
            // when the monitor is not enabled (a literal), whatever the endpoint is, so the retention days (also a literal) decide the failure.
            // If both values of the first alternative come from placeholders, it could pass, so nothing that failed can be trusted.
            CollectionAssert.AreEquivalent(
                new[]
                {
                    // The endpoint comes from a parameter: it is not what decides the failure
                    "TEST-GROUPS:resources[0].properties.monitor" + Literal,
                    "TEST-GROUPS:resources[0].properties.endpoint" + Unresolved,
                    "TEST-GROUPS:resources[0].properties.retentionDays" + Literal,
                    "TEST-GROUPS:resources[0].properties.retentionDays" + Literal,

                    // Both values of the first alternative come from parameters
                    "TEST-GROUPS:resources[1].properties.monitor" + Unresolved,
                    "TEST-GROUPS:resources[1].properties.endpoint" + Unresolved,
                    "TEST-GROUPS:resources[1].properties.retentionDays" + Unresolved,
                    "TEST-GROUPS:resources[1].properties.retentionDays" + Unresolved,

                    // The endpoint is not set
                    "TEST-GROUPS:resources[2].properties.monitor" + Literal,
                    "TEST-GROUPS:resources[2].properties.retentionDays" + Literal,
                    "TEST-GROUPS:resources[2].properties.retentionDays" + Literal,
                },
                GetFailedResultsByPath("ResolvedAlternativeGroups.json", ruleId: "TEST-GROUPS"));
        }

        [TestMethod]
        public void AnalyzeTemplate_ConditionInsideAnAlternative_ItsValuesDecideTheFailureOfTheOtherAlternatives()
        {
            // The second alternative only has to have a true for the special kind. The kind of the first resource is a placeholder:
            // if it is another kind, a is not evaluated, there is less to evaluate in the alternative, and it can pass. Then the rule does not fail,
            // even if the mode and a are literals that fail it.
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "TEST-NESTEDWHERE:resources[0].properties.mode" + Unresolved,
                    "TEST-NESTEDWHERE:resources[0].properties.a" + Unresolved,
                    "TEST-NESTEDWHERE:resources[0].properties.b" + Unresolved,

                    // The kind of the second resource is known, so a fails for sure (the value of b does not matter)
                    "TEST-NESTEDWHERE:resources[1].properties.mode" + Literal,
                    "TEST-NESTEDWHERE:resources[1].properties.a" + Literal,
                    "TEST-NESTEDWHERE:resources[1].properties.b" + Unresolved,
                },
                GetFailedResultsByPath("ResolvedAlternativeConditions.json", ruleId: "TEST-NESTEDWHERE"));

            // That is what happens in a deployment of the first resource when the placeholders are other values
            const string parameters = """{ "parameters": { "kindFromParameter": { "value": "other" }, "placeholderFlag": { "value": false } } }""";
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "TEST-NESTEDWHERE:resources[1].properties.mode" + Literal,
                    "TEST-NESTEDWHERE:resources[1].properties.a" + Literal,
                },
                GetFailedResultsByPath("ResolvedAlternativeConditions.json", parameters, ruleId: "TEST-NESTEDWHERE"));
        }

        [TestMethod]
        [DataRow("wildcards", null, ValueOrigin.UnresolvedExpression, DisplayName = "Wildcard over a placeholder array")]
        [DataRow("wildcards", "[]", ValueOrigin.ResolvedExpression, DisplayName = "Wildcard over a known empty array")]
        [DataRow("wildcards", """[{"enabled":true}]""", null, DisplayName = "An enabled item satisfies the alternative")]
        [DataRow("guardedWildcards", null, ValueOrigin.UnresolvedExpression, DisplayName = "Wildcard in where over a placeholder array")]
        [DataRow("guardedWildcards", "[]", ValueOrigin.ResolvedExpression, DisplayName = "Wildcard in where over a known empty array")]
        [DataRow("guardedWildcards", """[{"enabled":true}]""", null, DisplayName = "An enabled item makes the passing alternative applicable")]
        public void AnalyzeTemplate_WildcardInAnAlternative_UsesTheCollectionOrigin(string resourceType, string items, ValueOrigin? expectedFailure)
        {
            var template = $$"""
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "parameters": { "items": { "type": "array" } },
                  "resources": [{
                    "type": "Contoso.ScannerTests/{{resourceType}}", "apiVersion": "2021-04-01", "name": "wildcard",
                    "properties": { "items": "[parameters('items')]", "fallback": true }
                  }]
                }
                """;

            var parameters = items == null ? null : $$"""{ "parameters": { "items": { "value": {{items}} } } }""";
            var evaluation = analyzer.AnalyzeTemplate(template, "wildcards.json", parameters).Single(e => e.HasResults);
            if (expectedFailure == null)
            {
                Assert.IsTrue(evaluation.Passed);
                return;
            }

            Assert.IsFalse(evaluation.Passed);
            var failure = evaluation.GetFailedResults().Single();
            Assert.AreEqual("resources[0].properties.other", failure.JsonPath);
            Assert.AreEqual(expectedFailure.Value, failure.ValueOrigin);
            CollectionAssert.Contains(failure.ConditionJsonPaths.ToArray(), "resources[0].properties.items");
        }

        [TestMethod]
        public void AnalyzeTemplate_WildcardAlternatives_AllocateInProportionToTheNumberOfResults()
        {
            static long AnalyzeItems(int items)
            {
                string template = $$"""
                    {
                      "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                      "contentVersion": "1.0.0.0",
                      "resources": [{
                        "type": "Contoso.ScannerTests/wildcards", "apiVersion": "2021-04-01", "name": "wildcard", "location": "eastus",
                        "properties": { "items": [ {{string.Join(", ", Enumerable.Repeat("{ \"enabled\": false }", items))}} ] }
                      }]
                    }
                    """;

                long start = GC.GetAllocatedBytesForCurrentThread();
                var results = analyzer.AnalyzeTemplate(template, "wildcards.json")
                    .Single(evaluation => !evaluation.Passed && evaluation.RuleId == "TEST-WILDCARD")
                    .GetFailedResults();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - start;

                Assert.AreEqual(items + 1, results.Count);
                Assert.IsTrue(results.All(result => result.ValueOrigin == ValueOrigin.Literal));
                Assert.AreEqual(items, results.Last().AlternativeJsonPaths.Count);
                return allocated;
            }

            AnalyzeItems(10);
            long small = AnalyzeItems(250);
            long large = AnalyzeItems(1000);
            // Four times the input should not allocate a copy of every sibling list for every result.
            Assert.IsTrue(large < 6 * small, $"Allocated {small:N0} bytes for 250 items and {large:N0} for 1,000.");
        }

        [TestMethod]
        public void AnalyzeTemplate_EvaluationThatPassed_ItsFailedResultsHaveNoValueOrigin()
        {
            // The alternative that does not pass is not a failure when another one does, so the value of its origin is not needed
            var passedEvaluation = Analyze("ResolvedAlternatives.json").Single(evaluation => evaluation.RuleId == "TEST-ANYOF" && evaluation.Passed);
            var resultsThatDidNotPass = passedEvaluation.GetFailedResults();

            Assert.AreEqual(1, resultsThatDidNotPass.Count);
            Assert.AreEqual("resources[4].properties.mode", resultsThatDidNotPass[0].JsonPath);
            Assert.AreEqual(ValueOrigin.NotDetermined, resultsThatDidNotPass[0].ValueOrigin);
        }

        [TestMethod]
        public void AnalyzeTemplate_ParametersFileThatDoesNotSupplyAllTheParameters_DoesNotTrustWhatTheTemplateDoesNotDefine()
        {
            // A parameter without a value stops the processing of the template, which leaves it as it was in the original: the copies and
            // child resources that could define the property that the rule needs were not expanded, so it can't be known that it is missing.
            // The values that are in the template are still known.
            const string parameters = """{ "parameters": { "supplied": { "value": "synthetic" } } }""";

            CollectionAssert.AreEquivalent(
                new[]
                {
                    "TEST-ENABLED:resources[0].properties.enabled" + Literal,
                    "TEST-MISSING:resources[1].properties.requiredSetting" + Unresolved,
                },
                GetFailedResultsByPath("ResolvedPartialProcessing.json", parameters));
        }

        [TestMethod]
        [DataRow(null, DisplayName = "No parameters file, so placeholders are used")]
        [DataRow("""{ "parameters": { "supplied": { "value": "synthetic" }, "notSupplied": { "value": "synthetic" } } }""", DisplayName = "Parameters file that supplies all the parameters")]
        public void AnalyzeTemplate_TemplateThatIsFullyProcessed_TrustsWhatTheTemplateDoesNotDefine(string parameters)
        {
            CollectionAssert.AreEquivalent(
                new[]
                {
                    "TEST-ENABLED:resources[0].properties.enabled" + Literal,
                    "TEST-MISSING:resources[1].properties.requiredSetting" + Literal,
                },
                GetFailedResultsByPath("ResolvedPartialProcessing.json", parameters));
        }

        [TestMethod]
        public void AnalyzeTemplate_PassedResults_HaveNoValueOrigin()
        {
            // The origin is only determined for the results that failed
            var results = GetAllResults("ResolvedValues.json");

            Assert.IsTrue(results.Any(result => result.Passed), "The template should have results that passed");
            Assert.IsTrue(results.Where(result => result.Passed).All(result => result.ValueOrigin == ValueOrigin.NotDetermined));
            Assert.IsTrue(results.Where(result => !result.Passed).All(result => result.ValueOrigin != ValueOrigin.NotDetermined));
        }

        [TestMethod]
        public void AnalyzeTemplate_EvaluationsEnumeratedTwice_SetValueOriginEachTime()
        {
            string path = Path.Combine(Directory.GetCurrentDirectory(), "templates", "ResolvedValues.json");
            var evaluations = analyzer.AnalyzeTemplate(File.ReadAllText(path), path);

            var firstEnumeration = evaluations.Where(e => !e.Passed).SelectMany(e => e.GetFailedResults()).Select(result => result.ValueOrigin).ToList();
            var secondEnumeration = evaluations.Where(e => !e.Passed).SelectMany(e => e.GetFailedResults()).Select(result => result.ValueOrigin).ToList();

            Assert.IsTrue(firstEnumeration.Count > 0);
            CollectionAssert.AreEqual(firstEnumeration, secondEnumeration);
            Assert.IsTrue(firstEnumeration.Contains(ValueOrigin.ResolvedExpression));
        }

        private static Dictionary<int, ValueOrigin> GetEnabledFailures(string parameters) =>
            Analyze("ResolvedValues.bicep", parameters)
                .Where(evaluation => !evaluation.Passed && evaluation.RuleId == "TEST-ENABLED")
                .SelectMany(evaluation => evaluation.GetFailedResults())
                .ToDictionary(result => result.SourceLocation.LineNumber, result => result.ValueOrigin);

        private static List<string> GetFailedResults(string templateName, string parameters = null, string ruleId = null)
        {
            return Analyze(templateName, parameters)
                .Where(evaluation => !evaluation.Passed && (ruleId == null || evaluation.RuleId == ruleId))
                .SelectMany(evaluation => evaluation.GetFailedResults().Select(result =>
                    $"{evaluation.RuleId}:{Path.GetFileName(result.SourceLocation.FilePath)}:{result.SourceLocation.LineNumber}:{result.ValueOrigin}"))
                .ToList();
        }

        /// <summary>
        /// Gets the failed results of the evaluations that failed, as the rule, the path of the value in the processed template, and its origin.
        /// </summary>
        private static List<string> GetFailedResultsByPath(string templateName, string parameters = null, string ruleId = null)
        {
            return Analyze(templateName, parameters)
                .Where(evaluation => !evaluation.Passed && (ruleId == null || evaluation.RuleId == ruleId))
                .SelectMany(evaluation => evaluation.GetFailedResults().Select(result => $"{evaluation.RuleId}:{result.JsonPath}:{result.ValueOrigin}"))
                .ToList();
        }

        private static List<Result> GetAllResults(string templateName)
        {
            static IEnumerable<Result> Flatten(IEvaluation evaluation) =>
                (evaluation.Result == null ? Enumerable.Empty<Result>() : new[] { evaluation.Result })
                .Concat(evaluation.Evaluations.SelectMany(Flatten));

            return Analyze(templateName).SelectMany(Flatten).ToList();
        }

        private static IEnumerable<IEvaluation> Analyze(string templateName, string parameters = null)
        {
            string path = Path.Combine(Directory.GetCurrentDirectory(), "templates", templateName);

            // Bicep templates are compiled from the file
            string template = path.EndsWith(".bicep", StringComparison.OrdinalIgnoreCase) ? string.Empty : File.ReadAllText(path);

            return analyzer.AnalyzeTemplate(template, path, parameters);
        }
    }
}

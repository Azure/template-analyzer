// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Generic;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Microsoft.Azure.Templates.Analyzer.TemplateProcessor.UnitTests
{
    [TestClass]
    public class ValueOriginAnalyzerTests
    {
        [TestMethod]
        [DataRow("[[parameters('unknown')]", ValueOrigin.Literal, DisplayName = "Escaped bracket")]
        [DataRow("[parameters('enabled')..]", ValueOrigin.UnresolvedExpression, DisplayName = "Malformed expression")]
        [DataRow("[CONCAT('parameters(', PARAMETERS('Enabled'))]", ValueOrigin.ResolvedExpression, DisplayName = "Quoted text and case-insensitive names")]
        [DataRow("[parameters(concat('ena', 'bled'))]", ValueOrigin.UnresolvedExpression, DisplayName = "Computed parameter name")]
        [DataRow("[parameters('region')]", ValueOrigin.UnresolvedExpression, DisplayName = "Default depends on deployment")]
        [DataRow("[variables('settings')[parameters('unknown')]]", ValueOrigin.UnresolvedExpression, DisplayName = "Unknown property index")]
        [DataRow("[variables('cycleA')]", ValueOrigin.UnresolvedExpression, DisplayName = "Cyclic references")]
        [DataRow("[map(createArray(1), lambda('x', parameters('unknown')))]", ValueOrigin.UnresolvedExpression, DisplayName = "Unknown input captured by lambda")]
        [DataRow("[contoso.concat('a', 'b')]", ValueOrigin.UnresolvedExpression, DisplayName = "User function named like a built-in")]
        [DataRow("[reference('other').enabled]", ValueOrigin.UnresolvedExpression, DisplayName = "Runtime reference")]
        [DataRow("[utcNow()]", ValueOrigin.UnresolvedExpression, DisplayName = "Nondeterministic function")]
        public void GetValueOrigin_Expression_RequiresKnownInputs(string expression, ValueOrigin expected)
        {
            var template = JObject.Parse("""
                {
                  "parameters": {
                    "enabled": { "type": "bool", "defaultValue": true },
                    "unknown": { "type": "string" },
                    "region": { "type": "string", "defaultValue": "[resourceGroup().location]" }
                  },
                  "variables": {
                    "settings": { "enabled": true },
                    "cycleA": "[variables('cycleB')]",
                    "cycleB": "[variables('cycleA')]"
                  }
                }
                """);
            template["value"] = expression;

            Assert.AreEqual(expected, ValueOriginAnalyzer.GetValueOrigin(template["value"]));
        }

        [TestMethod]
        [DataRow(40, ValueOrigin.ResolvedExpression, DisplayName = "Shared subexpressions")]
        [DataRow(300, ValueOrigin.UnresolvedExpression, DisplayName = "Excessive depth")]
        public void GetValueOrigin_RepeatedVariableReferences_BoundsTraversal(int levels, ValueOrigin expected)
        {
            var variables = new JObject { ["v0"] = "literal" };
            for (int level = 1; level <= levels; level++)
            {
                variables[$"v{level}"] = $"[concat(variables('v{level - 1}'), variables('v{level - 1}'))]";
            }

            var template = new JObject { ["variables"] = variables, ["value"] = $"[variables('v{levels}')]" };

            Assert.AreEqual(expected, ValueOriginAnalyzer.GetValueOrigin(template["value"]));
        }

        [TestMethod]
        [DataRow("plain", ValueOrigin.ResolvedExpression, DisplayName = "Non-secure alias")]
        [DataRow("secret", ValueOrigin.UnresolvedExpression, DisplayName = "Secure alias")]
        [DataRow("missing", ValueOrigin.UnresolvedExpression, DisplayName = "Unknown type")]
        [DataRow("alias", ValueOrigin.UnresolvedExpression, DisplayName = "Recursive alias")]
        public void GetValueOrigin_UserDefinedType_FollowsAliasesConservatively(string type, ValueOrigin expected)
        {
            var template = JObject.Parse($$"""
                {
                  "definitions": {
                    "plain": { "type": "string" },
                    "secret": { "type": "secureString" },
                    "alias": { "$ref": "#/definitions/{{type}}" }
                  },
                  "parameters": { "typed": { "$ref": "#/definitions/alias", "defaultValue": "test" } },
                  "value": "[parameters('typed')]"
                }
                """);

            Assert.AreEqual(expected, ValueOriginAnalyzer.GetValueOrigin(template["value"]));
        }

        [TestMethod]
        [DataRow("""{ "value": "[resourceGroup().location]" }""", ValueOrigin.ResolvedExpression, DisplayName = "Assigned text is not evaluated")]
        [DataRow("""{ "expression": "[externalInput('key')]" }""", ValueOrigin.UnresolvedExpression, DisplayName = "External input overrides default")]
        [DataRow("""{ "reference": { "keyVault": { "id": "test" }, "secretName": "test" } }""", ValueOrigin.UnresolvedExpression, DisplayName = "Secret reference overrides default")]
        public void GetValueOrigin_SuppliedAssignment_TakesPrecedenceOverDefault(string assignment, ValueOrigin expected)
        {
            var template = JObject.Parse("""
                {
                  "parameters": { "setting": { "type": "string", "defaultValue": "default" } },
                  "value": "[parameters('setting')]"
                }
                """);
            var supplied = new JObject { ["SETTING"] = JToken.Parse(assignment) };

            Assert.AreEqual(expected, ValueOriginAnalyzer.GetValueOrigin(template["value"], supplied));
        }

        [TestMethod]
        public void GetValueOrigin_ObjectWithComputedKeysOrNestedScope_DoesNotAssumeParentInputs()
        {
            var template = JObject.Parse("""
                {
                  "parameters": { "key": { "type": "string", "defaultValue": "known" } },
                  "dynamic": { "[parameters('key')]": true },
                  "nested": { "$SCHEMA": "nested", "values": [ "[parameters('key')]" ] }
                }
                """);

            Assert.AreEqual(ValueOrigin.UnresolvedExpression, ValueOriginAnalyzer.GetValueOrigin(template["dynamic"]));
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, ValueOriginAnalyzer.GetValueOrigin(template["nested"]));
        }

        [TestMethod]
        [DataRow(null, ValueOrigin.UnresolvedExpression, DisplayName = "Condition depends on a placeholder")]
        [DataRow("""{ "parameters": { "guard": { "value": true } } }""", ValueOrigin.ResolvedExpression, DisplayName = "Known condition and one independent failure")]
        public void GetValueOrigin_StandaloneResult_CombinesConditionsAndAlternativeGroups(string parameters, ValueOrigin expected)
        {
            const string template = """
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "parameters": { "guard": { "type": "bool" } },
                  "resources": [{
                    "type": "Contoso.ScannerTests/widgets", "apiVersion": "2021-04-01", "name": "widget",
                    "properties": { "guard": "[parameters('guard')]", "endpoint": "[resourceGroup().location]", "monitor": false }
                  }]
                }
                """;
            var processor = new ArmTemplateProcessor(template);
            var context = new TemplateContext
            {
                OriginalTemplate = JObject.Parse(template),
                ExpandedTemplate = processor.ProcessTemplate(parameters),
                ResourceMappings = processor.ResourceMappings
            };
            var result = new Result(jsonPath: "resources[0].properties.missing")
            {
                ConditionJsonPaths = ["resources[0].properties.guard"],
                AlternativeJsonPaths = [["resources[0].properties.endpoint", "resources[0].properties.monitor"]]
            };
            var supplied = parameters == null ? null : (JObject)JObject.Parse(parameters)["parameters"];
            var cache = new Dictionary<string, ValueOrigin>();

            Assert.AreEqual(expected, ValueOriginAnalyzer.GetValueOrigin(context, result, supplied, cache));
            Assert.AreEqual(ValueOrigin.Literal, ValueOriginAnalyzer.GetValueOrigin(context, result.JsonPath, supplied));
            Assert.AreEqual(ValueOrigin.NotDetermined, ValueOriginAnalyzer.GetValueOrigin(context, new Result()));
        }
    }
}

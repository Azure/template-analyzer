// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Azure.Templates.Analyzer.BicepProcessor;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Microsoft.Azure.Templates.Analyzer.Core.UnitTests
{
    /// <summary>
    /// Tests the analysis of Bicep templates with the values assigned in Bicep parameters files.
    /// </summary>
    [TestClass]
    public class BicepParametersFileAnalysisTests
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
              }
            ]
            """;

        private const string TemplateWithParameter = """
            param enabled bool

            resource first 'Contoso.ScannerTests/widgets@2021-04-01' = {
              name: 'first'
              location: 'eastus'
              properties: { enabled: enabled }
            }
            resource second 'Contoso.ScannerTests/widgets@2021-04-01' = {
              name: 'second'
              location: 'eastus'
              properties: { enabled: enabled }
            }
            """;

        private static readonly TemplateAnalyzer analyzer = TemplateAnalyzer.Create(false, false, Rules);

        private string directory;

        [TestInitialize]
        public void SetUp()
        {
            this.directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
        }

        [TestCleanup]
        public void TearDown()
        {
            Directory.Delete(this.directory, recursive: true);
        }

        [TestMethod]
        public void AnalyzeTemplate_ParametersFilesOfTheSameTemplate_AreAnalyzedIndependently()
        {
            this.WriteFile("main.bicep", TemplateWithParameter);
            string prod = this.WriteFile("settings/prod.bicepparam", "using '../main.bicep'\nparam enabled = true\n");
            string canary = this.WriteFile("canary.bicepparam", "using './main.bicep'\nparam enabled = true\n");
            string dev = this.WriteFile("dev.bicepparam", "using './main.bicep'\nparam enabled = false\n");

            AssertAnalysis(prod, passed: 0, failedLines: [6, 11]);
            AssertAnalysis(canary, passed: 0, failedLines: [6, 11]);
            AssertAnalysis(dev, passed: 2);
            AssertAnalysis(prod, passed: 0, failedLines: [6, 11]);
        }

        [TestMethod]
        public void AnalyzeTemplate_InvalidScenarioRetainsTheTemplate_ValidScenarioStillOverridesDefaults()
        {
            var templatePath = this.WriteFile("main.bicep", TemplateWithParameter.Replace("param enabled bool", "param enabled bool = true"));
            var invalid = this.WriteFile("settings/invalid.bicepparam", "using '../main.bicep'\nparam enabled = 'sensitive-test-marker'\n");
            var valid = this.WriteFile("settings/valid.bicepparam", "using '../main.bicep'\nparam enabled = false\n");

            // A caller that lost the association and analyzed with defaults would report two unrelated failures.
            Assert.AreEqual(2, analyzer.AnalyzeTemplate(string.Empty, templatePath).Count(e => !e.Passed));
            var scenario = BicepTemplateProcessor.ConvertBicepParamToJson(invalid);

            Assert.AreEqual(templatePath, scenario.TemplatePath);
            Assert.IsNull(scenario.ParametersJson);
            Assert.IsTrue(scenario.DiagnosticCodes.Count > 0);
            Assert.IsTrue(scenario.DiagnosticCodes.All(code => Regex.IsMatch(code, @"^BCP\d+$")));
            Assert.IsFalse(scenario.ToString().Contains("sensitive-test-marker"));
            AssertAnalysis(valid, passed: 2);
        }

        [TestMethod]
        [DataRow("false", "true", 0, new int[] { 6, 11 }, DisplayName = "Default value passes, supplied value fails")]
        [DataRow("true", "false", 2, new int[0], DisplayName = "Default value fails, supplied value passes")]
        public void AnalyzeTemplate_ParametersFile_UsesTheSuppliedValuesInsteadOfTheDefaults(string defaultValue, string suppliedValue, int passed, int[] failedLines)
        {
            this.WriteFile("main.bicep", TemplateWithParameter.Replace("param enabled bool", $"param enabled bool = {defaultValue}", StringComparison.Ordinal));
            string parametersPath = this.WriteFile("prod.bicepparam", $"using './main.bicep'\nparam enabled = {suppliedValue}\n");

            AssertAnalysis(parametersPath, passed, failedLines);
        }

        [TestMethod]
        public void AnalyzeTemplate_ParametersFileWithoutTheParameter_UsesTheDefaultValueOfTheTemplate()
        {
            this.WriteFile("main.bicep", TemplateWithParameter.Replace("param enabled bool", "param enabled bool = false\nparam other string = 'default'", StringComparison.Ordinal));
            string parametersPath = this.WriteFile("prod.bicepparam", "using './main.bicep'\nparam other = 'prod'\n");

            AssertAnalysis(parametersPath, passed: 2);
        }

        [TestMethod]
        public void AnalyzeTemplate_ObjectAssignedInParametersFile_IsResolvedThroughVariables()
        {
            this.WriteFile("main.bicep", """
                param settings object
                var alias = settings
                resource test 'Contoso.ScannerTests/widgets@2021-04-01' = {
                  name: 'test'
                  properties: alias
                }
                """);
            string parametersPath = this.WriteFile("prod.bicepparam", """
                using './main.bicep'
                param settings = { enabled: true }
                """);

            AssertAnalysis(parametersPath, passed: 0, failedLines: [5]);
        }

        [TestMethod]
        public void AnalyzeTemplate_DeploymentTimeInputs_PreservesReferencesAndExpressionsAlongsideKnownValues()
        {
            this.WriteFile("main.bicep", """
                param enabled bool = false
                @secure()
                param secret string
                param label string = 'default'

                resource test 'Contoso.ScannerTests/widgets@2021-04-01' = {
                  name: 'test'
                  properties: {
                    enabled: enabled
                    secret: secret
                    label: label
                  }
                }
                """);
            string parametersPath = this.WriteFile("prod.bicepparam", """
                using './main.bicep'
                param enabled = true
                param secret = az.getSecret('00000000-0000-0000-0000-000000000000', 'resourceGroup', 'vault', 'secretName')
                param label = string(externalInput('test.value', {}))
                """);

            var scenario = AssertAnalysis(parametersPath, passed: 0, failedLines: [9]);
            var document = JObject.Parse(scenario.ParametersJson);
            var parameters = document["parameters"];
            Assert.AreEqual("secretName", parameters["secret"]["reference"]["secretName"].Value<string>());
            Assert.IsNull(parameters["secret"]["value"]);

            var input = document["externalInputDefinitions"].Children<JProperty>().Single();
            Assert.AreEqual("test.value", input.Value["kind"].Value<string>());
            Assert.AreEqual($"[string(externalInputs('{input.Name}'))]", parameters["label"]["expression"].Value<string>());
            Assert.IsNull(parameters["label"]["value"]);
        }

        [TestMethod]
        public void AnalyzeTemplate_ParametersFileLoadsChangedContent_UsesTheCurrentValue()
        {
            this.WriteFile("main.bicep", TemplateWithParameter);
            string parameters = this.WriteFile("prod.bicepparam", "using './main.bicep'\nparam enabled = loadJsonContent('./settings.json').enabled\n");

            this.WriteFile("settings.json", """{ "enabled": true }""");
            AssertAnalysis(parameters, passed: 0, failedLines: [6, 11]);
            this.WriteFile("settings.json", """{ "enabled": false }""");
            AssertAnalysis(parameters, passed: 2);
        }

        private BicepParameterCompilation AssertAnalysis(string parametersPath, int passed, params int[] failedLines)
        {
            var scenario = BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath);
            Assert.AreEqual(Path.Combine(this.directory, "main.bicep"), scenario.TemplatePath);
            Assert.IsNotNull(scenario.ParametersJson, string.Join(", ", scenario.DiagnosticCodes));
            Assert.AreEqual(0, scenario.DiagnosticCodes.Count);

            var evaluations = analyzer.AnalyzeTemplate(string.Empty, scenario.TemplatePath, scenario.ParametersJson)
                .Where(evaluation => evaluation.HasResults)
                .ToArray();
            Assert.AreEqual(passed, evaluations.Count(evaluation => evaluation.Passed));
            var failures = evaluations
                .Where(evaluation => !evaluation.Passed)
                .SelectMany(evaluation => evaluation.GetFailedResults())
                .Select(result => result.SourceLocation)
                .ToArray();
            var expected = failedLines.Select(line => new SourceLocation(scenario.TemplatePath, line)).ToArray();
            CollectionAssert.AreEquivalent(expected, failures);
            return scenario;
        }

        private string WriteFile(string relativePath, string content)
        {
            string path = Path.Combine(this.directory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
            return path;
        }
    }
}

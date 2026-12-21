// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.IO;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.BicepProcessor;
using Microsoft.Azure.Templates.Analyzer.Core;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace Analyzer.BicepProcessor.UnitTests
{
    [TestClass]
    public class BicepTemplateProcessorTests
    {
        private const string Template = """
            param enabled bool
            param name string = 'default'
            param settings object = {}
            @secure()
            param secret string = 'default'
            """;

        private const string HttpsOnlyRule = """
            [
              {
                "id": "TEST-HTTPS", "name": "HttpsOnly", "severity": 2,
                "shortDescription": "Require HTTPS.", "fullDescription": "HTTPS must be enabled.",
                "evaluation": {
                  "resourceType": "Microsoft.Web/sites",
                  "allOf": [ { "path": "properties.httpsOnly", "equals": true } ]
                }
              }
            ]
            """;

        private string directory;
        private string templatePath;

        [TestInitialize]
        public void SetUp()
        {
            this.directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).FullName;
            this.templatePath = this.WriteFile("main.bicep", Template);
        }

        [TestCleanup]
        public void TearDown()
        {
            Directory.Delete(this.directory, recursive: true);
        }

        [TestMethod]
        public void AnalyzeTemplate_LoadedJsonChanges_UsesTheCurrentValue()
        {
            var analyzer = TemplateAnalyzer.Create(false, false, HttpsOnlyRule);
            string path = this.WriteFile("site.bicep", """
                resource site 'Microsoft.Web/sites@2022-03-01' = {
                  name: 'site'
                  location: 'eastus'
                  properties: {
                    httpsOnly: loadJsonContent('input.json').flag
                  }
                }
                """);

            bool Passes() => analyzer.AnalyzeTemplate(string.Empty, path).Single(e => e.HasResults).Passed;

            this.WriteFile("input.json", """{"flag":true}""");
            Assert.IsTrue(Passes());
            this.WriteFile("input.json", """{"flag":false}""");
            Assert.IsFalse(Passes());
        }

        [TestMethod]
        public void AnalyzeTemplate_ArmModuleLinesChange_ReportsTheCurrentSourceLocation()
        {
            var analyzer = TemplateAnalyzer.Create(false, false, HttpsOnlyRule);
            string path = this.WriteFile("wrapper.bicep", "module site './site.json' = { name: 'site' }\n");
            const string module = """
                {
                  "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#",
                  "contentVersion": "1.0.0.0",
                  "resources": [{
                    "type": "Microsoft.Web/sites", "apiVersion": "2022-03-01",
                    "name": "site", "location": "eastus",
                    "properties": {
                      "httpsOnly": false
                    }
                  }]
                }
                """;
            string modulePath = this.WriteFile("site.json", module);

            void AssertFailure(int expectedLine)
            {
                var location = analyzer.AnalyzeTemplate(string.Empty, path)
                    .Single(e => !e.Passed).GetFailedResults().Single().SourceLocation;
                Assert.AreEqual(modulePath, location.FilePath);
                Assert.AreEqual(expectedLine, location.LineNumber);
            }

            AssertFailure(8);
            this.WriteFile("site.json", "\n\n\n" + module);
            AssertFailure(11);
        }

        [TestMethod]
        public void ConvertBicepParamToJson_ValidParametersFile_ReturnsTheTemplateAndTheValues()
        {
            string parametersPath = this.WriteFile("prod.bicepparam", """
                using './main.bicep'

                param enabled = true
                param name = 'sensitive-test-marker'
                param settings = { enabled: true, tags: ['a', 'b'] }
                """);

            var compilation = BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath);

            Assert.AreEqual(this.templatePath, compilation.TemplatePath);
            Assert.IsFalse(compilation.ToString().Contains("sensitive-test-marker"));

            var values = JObject.Parse(compilation.ParametersJson)["parameters"] as JObject;
            Assert.AreEqual(3, values.Count, "Only the parameters with a value assigned in the file are expected");
            Assert.AreEqual(true, values["enabled"]["value"].Value<bool>());
            Assert.AreEqual("sensitive-test-marker", values["name"]["value"].Value<string>());
            Assert.AreEqual(true, values["settings"]["value"]["enabled"].Value<bool>());
            Assert.AreEqual(2, ((JArray)values["settings"]["value"]["tags"]).Count);
        }

        [TestMethod]
        public void ConvertBicepParamToJson_ParameterAssignedASecretReference_HasAReferenceInsteadOfAValue()
        {
            string parametersPath = this.WriteFile("prod.bicepparam", """
                using './main.bicep'
                param enabled = true
                param secret = az.getSecret('00000000-0000-0000-0000-000000000000', 'resourceGroup', 'vault', 'secretName')
                """);

            var compilation = BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath);

            var values = JObject.Parse(compilation.ParametersJson)["parameters"] as JObject;
            Assert.IsNotNull(values["secret"]["reference"]);
            Assert.IsNull(values["secret"]["value"]);
            Assert.IsNotNull(values["enabled"]["value"]);
        }

        [TestMethod]
        [DataRow("param name = 'prod'", DisplayName = "Required assignment missing")]
        [DataRow("param enabled =", DisplayName = "Incomplete assignment")]
        public void ConvertBicepParamToJson_InvalidAssignment_ReturnsTheTemplateAndDiagnosticCodes(string assignment)
        {
            string parametersPath = this.WriteFile("invalid.bicepparam", $"using './main.bicep'\n{assignment}\n");

            var compilation = BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath);

            Assert.AreEqual(this.templatePath, compilation.TemplatePath);
            Assert.IsNull(compilation.ParametersJson);
            Assert.IsTrue(compilation.DiagnosticCodes.Count > 0);
            StringAssert.StartsWith(compilation.DiagnosticCodes[0], "BCP");
        }

        [TestMethod]
        [DataRow("readEnvironmentVariable('TEMPLATE_ANALYZER_TEST_VARIABLE')", DisplayName = "Variable without a default value")]
        [DataRow("readEnvironmentVariable('TEMPLATE_ANALYZER_TEST_VARIABLE', 'true')", DisplayName = "Variable with a default value")]
        public void ConvertBicepParamToJson_ReadsEnvironmentVariable_RejectsTheScenarioAndRetainsTheTemplate(string expression)
        {
            string parametersPath = this.WriteFile("environment.bicepparam", $"using './main.bicep'\nparam enabled = bool({expression})\n");

            var compilation = BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath);

            Assert.AreEqual(this.templatePath, compilation.TemplatePath);
            Assert.IsNull(compilation.ParametersJson);
            Assert.AreEqual("EnvironmentVariableUnavailable", compilation.DiagnosticCodes[0]);
        }

        [TestMethod]
        [DataRow("using './missing.bicep'", DisplayName = "Template that does not exist")]
        [DataRow("using 'br:contoso.example/modules/template:1.0'", DisplayName = "Template in a registry")]
        [DataRow("using './template.json'", DisplayName = "ARM template")]
        [DataRow("using none", DisplayName = "No template")]
        [DataRow("param enabled = true", DisplayName = "No using declaration")]
        public void ConvertBicepParamToJson_TemplateNotLocalBicepFile_Throws(string usingDeclaration)
        {
            this.WriteFile("template.json", """{ "$schema": "https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#", "contentVersion": "1.0.0.0", "resources": [] }""");
            string parametersPath = this.WriteFile("prod.bicepparam", usingDeclaration + "\n");

            var exception = Assert.ThrowsExactly<InvalidOperationException>(() => BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath, restoreModules: false));

            StringAssert.Contains(exception.Message, "must use a local Bicep template");
        }

        [TestMethod]
        public void ConvertBicepParamToJson_ParametersFileDoesNotExist_ThrowsFileNotFoundException()
        {
            string path = Path.Combine(this.directory, "missing.bicepparam");

            var exception = Assert.ThrowsExactly<FileNotFoundException>(() => BicepTemplateProcessor.ConvertBicepParamToJson(path));

            Assert.AreEqual(path, exception.FileName);
        }

        [TestMethod]
        [DataRow(true, DisplayName = "Modules are restored")]
        [DataRow(false, DisplayName = "Modules are not restored")]
        public void ConvertBicepParamToJson_TemplateWithLocalModules_IsConvertedWhetherOrNotModulesAreRestored(bool restoreModules)
        {
            this.WriteFile("module.bicep", "param enabled bool\n");
            this.WriteFile("withModule.bicep", """
                param enabled bool
                module local './module.bicep' = {
                  name: 'local'
                  params: { enabled: enabled }
                }
                """);
            string parametersPath = this.WriteFile("prod.bicepparam", "using './withModule.bicep'\nparam enabled = true\n");

            var compilation = BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath, restoreModules);

            Assert.AreEqual(Path.Combine(this.directory, "withModule.bicep"), compilation.TemplatePath);
            Assert.IsTrue(JObject.Parse(compilation.ParametersJson)["parameters"]["enabled"]["value"].Value<bool>());
        }

        [TestMethod]
        public void ConvertBicepParamToJson_UnavailableRegistryModule_RetainsTheLocalTemplate()
        {
            // The module can't be found in the local cache, and restoring it would need access to the registry
            this.WriteFile("withRegistryModule.bicep", """
                param enabled bool
                module registryModule 'br:contoso.example/modules/storage:1.0' = {
                  name: 'registryModule'
                  params: { enabled: enabled }
                }
                """);
            string parametersPath = this.WriteFile("prod.bicepparam", "using './withRegistryModule.bicep'\nparam enabled = true\n");

            var compilation = BicepTemplateProcessor.ConvertBicepParamToJson(parametersPath, restoreModules: false);

            Assert.AreEqual(Path.Combine(this.directory, "withRegistryModule.bicep"), compilation.TemplatePath);
            Assert.IsNull(compilation.ParametersJson);
            Assert.IsTrue(compilation.DiagnosticCodes.Count > 0);
        }

        [TestMethod]
        [DataRow((string)null, DisplayName = "Null path")]
        [DataRow("", DisplayName = "Empty path")]
        [DataRow("  ", DisplayName = "Whitespace path")]
        public void ConvertBicepParamToJson_PathIsMissing_ThrowsArgumentException(string path)
        {
            Assert.ThrowsExactly<ArgumentException>(() => BicepTemplateProcessor.ConvertBicepParamToJson(path));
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

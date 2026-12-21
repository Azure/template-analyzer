// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.BicepProcessor;
using Microsoft.Azure.Templates.Analyzer.RuleEngines.JsonEngine;
using Microsoft.Azure.Templates.Analyzer.RuleEngines.PowerShellEngine;
using Microsoft.Azure.Templates.Analyzer.TemplateProcessor;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.Azure.Templates.Analyzer.Utilities;
using Microsoft.Extensions.Logging;
using Microsoft.WindowsAzure.ResourceStack.Common.Extensions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Microsoft.Azure.Templates.Analyzer.Core
{
    /// <summary>
    /// This class runs the TemplateAnalyzer logic given the template and parameters passed to it.
    /// </summary>
    public class TemplateAnalyzer
    {
        /// <summary>
        /// Exception message when error during Bicep template compilation.
        /// </summary>
        public static readonly string BicepCompileErrorMessage = "Error compiling Bicep template";

        private JsonRuleEngine jsonRuleEngine;
        private PowerShellRuleEngine powerShellRuleEngine;

        private ILogger logger;

        /// <summary>
        /// Private constructor to enforce using one of the TemplateAnalyzer.Create methods for creating new instances.
        /// </summary>
        /// <param name="jsonRuleEngine">The <see cref="JsonRuleEngine"/> to use in analyzing templates.</param>
        /// <param name="powerShellRuleEngine">The <see cref="PowerShellRuleEngine"/> to use in analyzing templates.</param>
        /// <param name="logger">A logger to report errors and debug information</param>
        private TemplateAnalyzer(JsonRuleEngine jsonRuleEngine, PowerShellRuleEngine powerShellRuleEngine, ILogger logger)
        {
            this.jsonRuleEngine = jsonRuleEngine;
            this.powerShellRuleEngine = powerShellRuleEngine;
            this.logger = logger;
        }

        /// <summary>
        /// Creates a new <see cref="TemplateAnalyzer"/> instance with the default built-in rules.
        /// </summary>
        /// <param name="includeNonSecurityRules">Whether or not to run also non-security rules against the template.</param>
        /// <param name="logger">A logger to report errors and debug information</param>
        /// <param name="customJsonRulesPath">An optional custom rules json file path.</param>
        /// <param name="includePowerShellRules">Whether or not to run also powershell rules against the template.</param>
        /// <returns>A new <see cref="TemplateAnalyzer"/> instance.</returns>
        public static TemplateAnalyzer Create(bool includeNonSecurityRules, ILogger logger = null, FileInfo customJsonRulesPath = null, bool includePowerShellRules = true)
        {
            string rules;
            try
            {
                rules = LoadRules(customJsonRulesPath);
            }
            catch (Exception e)
            {
                throw new TemplateAnalyzerException("Failed to read rules.", e);
            }

            return Create(includeNonSecurityRules: includeNonSecurityRules, includePowerShellRules: includePowerShellRules, rulesJsonAsString: rules, logger: logger);
        }

        /// <summary>
        /// Creates a new <see cref="TemplateAnalyzer"/> instance.
        /// </summary>
        /// <param name="includeNonSecurityRules">Whether or not to run also non-security rules against the template.</param>
        /// <param name="rulesJsonAsString">The rules to evaluate, in JSON string format.</param>
        /// <param name="logger">A logger to report errors and debug information</param>
        /// <param name="includePowerShellRules">Whether or not to run also powershell rules against the template.</param>
        /// <returns>A new <see cref="TemplateAnalyzer"/> instance.</returns>
        public static TemplateAnalyzer Create(bool includeNonSecurityRules, bool includePowerShellRules, string rulesJsonAsString, ILogger logger = null)
        {
            return new TemplateAnalyzer(
                JsonRuleEngine.Create(
                    rulesJsonAsString,
                    templateContext => templateContext.IsBicep
                        ? new BicepSourceLocationResolver(templateContext)
                        : new JsonSourceLocationResolver(templateContext),
                    logger),
                includePowerShellRules ? new PowerShellRuleEngine(includeNonSecurityRules, logger) : null,
                logger);
        }

        /// <summary>
        /// Runs the TemplateAnalyzer logic given the template and parameters passed to it.
        /// </summary>
        /// <param name="template">The template contents.</param>
        /// <param name="templateFilePath">The template file path. It's needed to analyze Bicep files and to run the PowerShell based rules.</param>
        /// <param name="parameters">The parameters for the template.</param>
        /// <returns>
        /// An enumerable of TemplateAnalyzer evaluations.
        /// The failed results of the evaluations that failed have <see cref="Result.ValueOrigin"/> set,
        /// to tell if the value that failed the rule is known from the template or comes from a placeholder.
        /// </returns>
        public IEnumerable<IEvaluation> AnalyzeTemplate(string template, string templateFilePath, string parameters = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (templateFilePath == null) throw new ArgumentNullException(nameof(templateFilePath));

            // If the template is Bicep, convert to JSON and get source map:
            var isBicep = templateFilePath != null && templateFilePath.ToLower().EndsWith(".bicep", StringComparison.OrdinalIgnoreCase);
            object bicepMetadata = null;
            if (isBicep)
            {
                try
                {
                    (template, bicepMetadata) = BicepTemplateProcessor.ConvertBicepToJson(templateFilePath);
                }
                catch (Exception e)
                {
                    throw new TemplateAnalyzerException(BicepCompileErrorMessage, e);
                }
            }

            var templateContext = new TemplateContext
            {
                OriginalTemplate = null,
                ExpandedTemplate = null,
                IsMainTemplate = true,
                ResourceMappings = null,
                TemplateIdentifier = templateFilePath,
                IsBicep = isBicep,
                BicepMetadata = bicepMetadata,
                PathPrefix = "",
                ParentContext = null
            };

            return AnalyzeAllIncludedTemplates(template, parameters, templateFilePath, templateContext, string.Empty);
        }

        /// <summary>
        /// Analyzes ARM templates, recursively going through the nested templates
        /// </summary>
        /// <param name="template">The ARM Template JSON with inherited parameters, variables, and functions, if applicable</param>
        /// <param name="parameters">The parameters for the ARM Template JSON</param>
        /// <param name="templateFilePath">The ARM Template file path</param>
        /// <param name="parentContext">Template context for the immediate parent template</param>
        /// <param name="pathPrefix"> Prefix for resources' path used for line number mapping in nested templates</param>
        /// <returns>An enumerable of TemplateAnalyzer evaluations.</returns>
        private IEnumerable<IEvaluation> AnalyzeAllIncludedTemplates(string template, string parameters, string templateFilePath, TemplateContext parentContext, string pathPrefix)
        {
            JToken expandedTemplate;
            var armTemplateProcessor = new ArmTemplateProcessor(template, logger: this.logger);

            try
            {
                expandedTemplate = armTemplateProcessor.ProcessTemplate(parameters);
            }
            catch (Exception e)
            {
                throw new TemplateAnalyzerException("Error while processing template.", e);
            }

            var templateContext = new TemplateContext
            {
                OriginalTemplate = JObject.Parse(template),
                ExpandedTemplate = expandedTemplate,
                IsMainTemplate = parentContext.OriginalTemplate == null, // Even the top level context will have a parent defined, but it won't represent a processed template
                ResourceMappings = armTemplateProcessor.ResourceMappings,
                TemplateIdentifier = templateFilePath,
                IsBicep = parentContext.IsBicep,
                BicepMetadata = parentContext.BicepMetadata,
                PathPrefix = pathPrefix,
                ParentContext = parentContext,
                LanguageVersion = armTemplateProcessor.LanguageVersion,
                IsPartiallyProcessed = armTemplateProcessor.IsPartiallyProcessed,
            };

            try
            {
                IEnumerable<IEvaluation> evaluations = AnalyzeJsonRules(templateContext, GetSuppliedParameters(parameters));

                if (this.powerShellRuleEngine is not null)
                {
                    evaluations = evaluations.Concat(this.powerShellRuleEngine.AnalyzeTemplate(templateContext));
                }

                var pathResolver = new JsonPathResolver(expandedTemplate, expandedTemplate.Path);
                var deploymentResources = pathResolver.ResolveResourceType("Microsoft.Resources/deployments");

                // Recursively handle nested templates
                foreach (var deploymentResource in deploymentResources)
                {
                    var currentProcessedResource = deploymentResource.JToken;
                    var nestedTemplate = currentProcessedResource.InsensitiveToken("properties.template");
                    if (nestedTemplate == null)
                    {
                        this.logger?.LogWarning($"A linked template was found on: {templateFilePath}, linked templates are currently not supported");

                        continue;
                    }
                    var populatedNestedTemplate = nestedTemplate.DeepClone();

                    // Check whether scope is set to inner or outer
                    var scope = currentProcessedResource.InsensitiveToken("properties.expressionEvaluationOptions.scope")?.ToString();
                    string nestedParameters = null;

                    if (scope == null || scope.Equals("outer", StringComparison.OrdinalIgnoreCase))
                    {
                        // Variables, parameters and functions inherited from parent template
                        string functionsKey = populatedNestedTemplate.InsensitiveToken("functions")?.Parent.Path ?? "functions";
                        string variablesKey = populatedNestedTemplate.InsensitiveToken("variables")?.Parent.Path ?? "variables";
                        string parametersKey = populatedNestedTemplate.InsensitiveToken("parameters")?.Parent.Path ?? "parameters";

                        populatedNestedTemplate[functionsKey] = templateContext.OriginalTemplate.InsensitiveToken("functions");
                        populatedNestedTemplate[variablesKey] = templateContext.OriginalTemplate.InsensitiveToken("variables");
                        populatedNestedTemplate[parametersKey] = templateContext.OriginalTemplate.InsensitiveToken("parameters");
                        nestedParameters = parameters;
                    }
                    else // scope is inner
                    {
                        // Pass variables and functions to child template
                        (populatedNestedTemplate.InsensitiveToken("variables") as JObject)?.Merge(currentProcessedResource.InsensitiveToken("properties.variables"));
                        (populatedNestedTemplate.InsensitiveToken("functions") as JObject)?.Merge(currentProcessedResource.InsensitiveToken("properties.functions)"));

                        // Wrap the inputs without changing the deployment seen by the parent's rules.
                        var parametersToPass = currentProcessedResource.InsensitiveToken("properties.parameters");
                        if (parametersToPass != null)
                        {
                            nestedParameters = new JObject
                            {
                                ["$schema"] = "https://schema.management.azure.com/schemas/2019-04-01/deploymentParameters.json#",
                                ["contentVersion"] = "1.0.0.0",
                                ["parameters"] = parametersToPass.DeepClone()
                            }.ToString(Formatting.None);
                        }
                    }

                    string jsonPopulatedNestedTemplate = JsonConvert.SerializeObject(populatedNestedTemplate);

                    IEnumerable<IEvaluation> result = AnalyzeAllIncludedTemplates(jsonPopulatedNestedTemplate, nestedParameters, templateFilePath, templateContext, nestedTemplate.Path);
                    evaluations = evaluations.Concat(result);
                }
                return evaluations;
            }
            catch (Exception e)
            {
                throw new TemplateAnalyzerException("Error while evaluating rules.", e);
            }
        }

        private static string LoadRules(FileInfo rulesFile)
        {
            rulesFile ??= new FileInfo(Path.Combine(
                    Path.GetDirectoryName(AppContext.BaseDirectory),
                    "Rules/BuiltInRules.json"));

            using var fileStream = rulesFile.OpenRead();
            using var streamReader = new StreamReader(fileStream);

            return streamReader.ReadToEnd();
        }

        /// <summary>
        /// Gets the values supplied for the parameters of a template.
        /// </summary>
        /// <param name="parameters">The parameters for the template, as a parameters file in <c>JSON</c>. It was already used to process the template, so it's valid.</param>
        /// <returns>The <c>parameters</c> object of the parameters file, or null if there are no supplied values.</returns>
        private static JObject GetSuppliedParameters(string parameters)
        {
            return string.IsNullOrEmpty(parameters)
                ? null
                : JObject.Parse(parameters).InsensitiveToken("parameters") as JObject;
        }

        /// <summary>
        /// Resolves each input at most once per template and parameter scenario. The JSON engine combines
        /// those inputs according to the rule tree. PowerShell results have no JSON paths.
        /// </summary>
        private IEnumerable<IEvaluation> AnalyzeJsonRules(TemplateContext templateContext, JObject suppliedParameters)
        {
            var source = new JsonSourceLocationResolver(templateContext);
            var originsByPath = new Dictionary<(string Path, RuleInput Input), ValueOrigin>();

            ValueOrigin GetOrigin(string path, RuleInput input)
            {
                if (originsByPath.TryGetValue((path, input), out var origin))
                {
                    return origin;
                }

                try
                {
                    // A declared key or container has a fixed structure even when its contents depend on placeholders.
                    // If the path itself came from an expression, follow that expression instead.
                    origin = input switch
                    {
                        RuleInput.Presence when source.ResolveOriginalToken(path) != null &&
                            templateContext.ExpandedTemplate.InsensitiveToken(path) != null => ValueOrigin.Literal,
                        RuleInput.ContainerShape when source.ResolveOriginalToken(path) is JContainer => ValueOrigin.Literal,
                        _ => ValueOriginAnalyzer.GetValueOrigin(templateContext, path, suppliedParameters)
                    };
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or JsonException)
                {
                    this.logger?.LogDebug(e, "The origin of the value at {jsonPath} could not be determined", path);
                    origin = ValueOrigin.NotDetermined;
                }

                return originsByPath[(path, input)] = origin;
            }

            foreach (var evaluation in this.jsonRuleEngine.AnalyzeTemplate(templateContext, GetOrigin))
            {
                yield return evaluation;
            }
        }

        /// <summary>
        /// Modifies the rules to run based on values defined in the configuration file.
        /// </summary>
        /// <param name="configuration">The configuration specifying rule modifications.</param>
        public void FilterRules(ConfigurationDefinition configuration)
        {
            jsonRuleEngine.FilterRules(configuration);
        }
    }
}

// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;
using Azure.Deployments.Core.Configuration;
using Azure.Deployments.Core.Definitions.Schema;
using Azure.Deployments.Core.Entities;
using Azure.Deployments.Core.Exceptions;
using Azure.Deployments.Core.Resources;
using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Azure.Deployments.Templates.Engines;
using Azure.Deployments.Templates.Exceptions;
using Azure.Deployments.Templates.Expressions;
using Azure.Deployments.Templates.Extensions;
using Microsoft.Azure.Templates.Analyzer.Utilities;
using Microsoft.Extensions.Logging;
using Microsoft.WindowsAzure.ResourceStack.Common.Collections;
using Microsoft.WindowsAzure.ResourceStack.Common.Extensions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Microsoft.Azure.Templates.Analyzer.TemplateProcessor
{
    /// <summary>
    /// Contains functionality to process all language expressions in ARM templates. 
    /// Generates placeholder values when parameter values are not provided.
    /// </summary>
    public class ArmTemplateProcessor
    {
        /// <summary>
        /// The value of the outputs of the processed template that could not be evaluated.
        /// </summary>
        internal const string NotParsedOutputValue = "NOT_PARSED";

        private readonly string armTemplate;
        private readonly string apiVersion;
        private readonly ILogger logger;
        private readonly Dictionary<string, List<string>> originalToExpandedMapping = [];
        private readonly Dictionary<string, string> expandedToOriginalMapping = [];
        private readonly List<FlattenedResource> flattenedResources = [];
        private readonly Dictionary<string, FlattenedResource> resolvedResources = new(StringComparer.OrdinalIgnoreCase);

        private sealed record FlattenedResource(
            TemplateResource Resource, string ExpandedPath, string Name, string Type, bool HasResolvedName, bool IsUnconditional);

        /// <summary>
        /// Mapping between resources in the expanded template to their original resource in 
        /// the original template. Used to get line numbers.
        /// The key is the path in the expanded template with value being the path
        /// in the original template.
        /// </summary>
        public Dictionary<string, string> ResourceMappings { get; } = [];

        /// <summary>
        /// The language version of the ARM template processed.
        /// This is used to determine the language features available in the template.
        /// </summary>
        /// <value>
        /// <c>2</c> if <c>"languageVersion": "2.0"</c> is specified in the template processed; otherwise, <c>1</c>.
        /// </value>
        public int LanguageVersion { get; private set; } = 1;

        /// <summary>
        /// Whether the processing of the language expressions of the template stopped because of an error, which leaves part of the template
        /// as it is in the original: for example, the values of the parameters, and the copies and child resources that were not expanded.
        /// The error is reported to the logger.
        /// </summary>
        public bool IsPartiallyProcessed { get; private set; }

        /// <summary>
        ///  Constructor for the ARM Template Processing library
        /// </summary>
        /// <param name="armTemplate">The ARM Template <c>JSON</c>. Must follow this schema: https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#</param>
        /// <param name="apiVersion">The deployment API version. Must be a valid version from the deploymetns list here: https://docs.microsoft.com/azure/templates/microsoft.resources/allversions</param>
        /// <param name="logger">A logger to report errors and debug information</param>
        public ArmTemplateProcessor(string armTemplate, string apiVersion = "2020-01-01", ILogger logger = null)
        {
            this.armTemplate = armTemplate;
            this.apiVersion = apiVersion;
            this.logger = logger;
        }

        /// <summary>
        /// Processes the ARM template with placeholder parameters and deployment metadata.
        /// </summary>
        /// <returns>The processed template as a <c>JSON</c> object.</returns>
        public JToken ProcessTemplate()
        {
            return ProcessTemplate(null, null);
        }

        /// <summary>
        /// Processes the ARM template with provided parameters and placeholder deployment metadata.
        /// </summary>
        /// <param name="parameters">The template parameters and their values <c>JSON</c>. Must follow this schema: https://schema.management.azure.com/schemas/2015-01-01/deploymentParameters.json#</param>
        /// <returns>The processed template as a <c>JSON</c> object.</returns>
        public JToken ProcessTemplate(string parameters)
        {
            return ProcessTemplate(parameters, null);
        }

        /// <summary>
        /// Processes the ARM template with provided parameters and deployment metadata.
        /// </summary>
        /// <param name="parameters">The template parameters and their values <c>JSON</c>. Must follow this schema: https://schema.management.azure.com/schemas/2015-01-01/deploymentParameters.json#</param>
        /// <param name="metadata">The deployment metadata <c>JSON</c>.</param>
        /// <returns>The processed template as a <c>JSON</c> object.</returns>
        public JToken ProcessTemplate(string parameters, string metadata)
        {
            string actualParams = string.IsNullOrEmpty(parameters)
             ? PlaceholderInputGenerator.GeneratePlaceholderParameters(armTemplate, parameters)
             : parameters;

            InsensitiveDictionary<JToken> parametersDictionary = PopulateParameters(actualParams);
            InsensitiveDictionary<JToken> metadataDictionary = string.IsNullOrEmpty(metadata) ? PlaceholderInputGenerator.GeneratePlaceholderDeploymentMetadata() : PopulateDeploymentMetadata(metadata);

            var template = ParseAndValidateTemplate(parametersDictionary, metadataDictionary);

            return template.ToJToken();
        }

        /// <summary>
        /// Parses and validates the template.
        /// </summary>
        /// <param name="parameters">The template parameters</param>
        /// <param name="metadata">The deployment metadata</param>
        /// <returns>The processed template as a Template object.</returns>
        internal Template ParseAndValidateTemplate(InsensitiveDictionary<JToken> parameters, InsensitiveDictionary<JToken> metadata)
        {
            Dictionary<string, (string, int)> copyNameMap = [];
            IsPartiallyProcessed = false;

            Template template = TemplateEngine.ParseTemplate(armTemplate);

            if (template.LanguageVersion?.Value == "2.0")
            {
                LanguageVersion = 2;
            }

            TemplateEngine.ValidateTemplate(template, apiVersion, TemplateDeploymentScope.NotSpecified);

            SetOriginalResourceNames(template);

            // If there are resources using copies, the original resource will
            // be removed from template.Resources and the copies will be added instead,
            // to the end of the array. This means that OriginalName will be lost
            // in the resource and will be out of order.
            // To work around this, build a map of copy name to OriginalName and index
            // so OriginalName can be updated and the order fixed after copies are finished
            for (int i = 0; i < template.Resources.Length; i++)
            {
                var resource = template.Resources[i];
                if (resource.Copy != null) copyNameMap[resource.Copy.Name.Value] = (resource.OriginalName, i);
            }

            var managementGroupName = metadata["managementGroup"]["name"].ToString();
            var subscriptionId = metadata["subscription"]["subscriptionId"].ToString();
            var resourceGroupName = metadata["resourceGroup"]["name"].ToString();

            try
            {
                TemplateEngine.ProcessTemplateLanguageExpressions(managementGroupName, subscriptionId, resourceGroupName, template, apiVersion, parameters, metadata, null, null);
            }
            catch (Exception ex)
            {
                if (ex.Message.Contains("incorrect segment lengths")) {
                    // Processing stops when the error is found: some resources could be missing
                    // information that is needed for the remaining template processing,
                    // like updated values in their DependsOn and Name properties
                    throw;
                }

                // Do not throw if there was another issue with evaluating language expressions
                IsPartiallyProcessed = true;

                logger?.LogWarning(ex, "An exception occurred when processing the template language expressions");
            }

            MapTopLevelResources(template, copyNameMap);

            TemplateEngine.ValidateProcessedTemplate(template, apiVersion, TemplateDeploymentScope.NotSpecified);

            template = ProcessResourcesAndOutputs(template);

            return template;
        }

        /// <summary>
        /// Processes each resource for language expressions and parent resources as well
        /// as processes language expressions for outputs.
        /// </summary>
        /// <param name="template">Template being processed.</param>
        /// <returns>Template after processing resources and outputs.</returns>
        internal Template ProcessResourcesAndOutputs(Template template)
        {
            var evaluationHelper = GetTemplateFunctionEvaluationHelper(template);
            SaveFlattenedResources(template.Resources, evaluationHelper);

            foreach (var resourceInfo in flattenedResources)
            {
                ProcessTemplateResourceLanguageExpressions(resourceInfo.Resource, evaluationHelper);

                CopyResourceDependants(resourceInfo.Resource, evaluationHelper);

                if (!ResourceMappings.ContainsKey(resourceInfo.ExpandedPath))
                {
                    AddResourceMapping(resourceInfo.ExpandedPath, resourceInfo.Resource.Path);
                }

                resourceInfo.Resource.Type.Value = resourceInfo.Type;
            }

            if ((template.Outputs?.Count ?? 0) > 0)
            {
                // Recreate evaluation helper with newly parsed properties
                evaluationHelper = GetTemplateFunctionEvaluationHelper(template);

                foreach (var outputKey in template.Outputs.Keys.ToList())
                {
                    try
                    {
                        template.Outputs[outputKey].Value.Value = ExpressionsEngine.EvaluateLanguageExpressionsRecursive(
                            root: template.Outputs[outputKey].Value.Value,
                            evaluationContext: evaluationHelper.EvaluationContext);
                    }
                    catch (Exception)
                    {
                        logger?.LogWarning("The parsing of the template output named {outputName} failed", outputKey);
                        logger?.LogDebug("Output value: {outputValue}", template.Outputs[outputKey]?.Value?.Value?.ToString());

                        template.Outputs[outputKey].Value.Value = new JValue(NotParsedOutputValue);
                    }
                }
            }

            return template;
        }

        /// <summary>
        /// Copies child resources into sub resources for parent resources.
        /// </summary>
        /// <param name="templateResource">The child resource.</param>
        /// <param name="evaluationHelper">Evaluation helper to resolve dependency identifiers.</param>
        internal void CopyResourceDependants(TemplateResource templateResource, TemplateExpressionEvaluationHelper evaluationHelper)
        {
            if (templateResource.DependsOn == null)
            {
                return;
            }

            evaluationHelper.OnGetCopyContext = () => templateResource.CopyContext;
            foreach (var parentResourceIds in templateResource.DependsOn)
            {
                if (!ResolveIdentifier(parentResourceIds, evaluationHelper))
                {
                    logger?.LogWarning("The dependency {dependency} of the resource at {resourcePath} could not be resolved. This dependency will not be inferred.", parentResourceIds.Value, templateResource.Path);
                    continue;
                }

                string parentResourceName;
                FlattenedResource parentResourceInfo = null;
                // If the dependsOn references the resourceId
                if (parentResourceIds.Value.StartsWith("/subscriptions"))
                {
                    string parentResourceType;
                    string parentResourceId = IResourceIdentifiableExtensions.GetUnqualifiedResourceId(parentResourceIds.Value);
                    if (parentResourceId != "")
                    {
                        parentResourceName = IResourceIdentifiableExtensions.GetResourceName(parentResourceId);
                        parentResourceType = IResourceIdentifiableExtensions.GetFullyQualifiedResourceType(parentResourceId);
                    }
                    else
                    {
                        // When there's no provider segment, GetUnqualifiedResourceId returns an empty string
                        // and GetFullyQualifiedResourceId returns invalid values.
                        // If the parent resource is defined as "/subscriptions/<anID>/resourceGroups/<aName>",
                        // or the TemplateEngine reduces it to that shape (for example if the parent resource is specified as subscriptionResourceId('Microsoft.Resources/resourceGroups', <aName>)),
                        // then there won't be any provider segment:
                        parentResourceType = "Microsoft.Resources/resourceGroups";
                        parentResourceName = IResourceIdentifiableExtensions.GetResourceGroup(parentResourceIds.Value);

                        if (parentResourceName == null)
                        {
                            throw new Exception("Resource group name was not found on parent resource id: " + parentResourceIds.Value);
                        }
                    }

                    this.resolvedResources.TryGetValue($"{parentResourceName} {parentResourceType}", out parentResourceInfo);
                }
                // If the dependsOn references the resource name
                else
                {
                    parentResourceName = parentResourceIds.Value;
                    var matchingResources = this.flattenedResources.Where(k =>
                        (k.HasResolvedName && string.Equals(k.Name, parentResourceName, StringComparison.OrdinalIgnoreCase)) ||
                        string.Equals(k.Resource.SymbolicName, parentResourceName, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (matchingResources.Count == 1)
                    {
                        parentResourceInfo = matchingResources.First();
                    }
                }

                // Parent resouce is not in the template
                if (parentResourceInfo == null)
                {
                    continue;
                }

                // Add this resource as a child of its parent resource
                var parentResource = parentResourceInfo.Resource;
                var parentResourceExpandedPath = parentResourceInfo.ExpandedPath;
                if (parentResource.Resources == null)
                {
                    parentResource.Resources = new TemplateResource[] { templateResource };

                    AddResourceMapping($"{parentResourceExpandedPath}.resources[0]", templateResource.Path);
                }
                // check if resource is already a child of parent resource
                else if (!parentResource.Resources.Contains(templateResource))
                {
                    var childResources = parentResource.Resources;
                    parentResource.Resources = childResources.ConcatArray(new TemplateResource[] { templateResource });
                    int resourceIndex = parentResource.Resources.Length - 1;

                    AddResourceMapping($"{parentResourceExpandedPath}.resources[{resourceIndex}]", templateResource.Path);
                }
            }

            return;
        }

        private void AddResourceMapping(string expandedTemplatePath, string originalTemplatePath)
        {
            // Save all permutations of the resource path based off values already present 
            // in the dictionary with mapping. This is necessary to report an issue in
            // a copied nth grandchild resource.
            var tokens = expandedTemplatePath.Split('.');
            for (int i = 0; i < tokens.Length - 1; i++)
            {
                string segmentOfExpandedPath = string.Join('.', tokens[..(i + 1)]);

                // Each segment of a path in the expanded template corresponds to one resource in the original template,
                // not necessarily the same index of resource, since copy loops reorder resources after processing.
                // And each resource in the original template could be copied to multiple locations in the expanded template:
                string originalPathOfSegmentOfExpandedPath;
                if (expandedToOriginalMapping.TryGetValue(segmentOfExpandedPath, out originalPathOfSegmentOfExpandedPath))
                {
                    if (originalToExpandedMapping.TryGetValue(originalPathOfSegmentOfExpandedPath, out List<string> copiedLocationsOfPathSegment))
                    {
                        foreach (string copiedLocationOfPathSegment in copiedLocationsOfPathSegment)
                        {
                            // This check is done to avoid assuming that the resource was copied to other top-level resources that don't necessarily depend on it:
                            if (copiedLocationOfPathSegment.Split('.').Length > 1)
                            {
                                var fullExpandedPath = $"{copiedLocationOfPathSegment}.{string.Join('.', tokens[(i + 1)..])}";
                                ResourceMappings.TryAdd(fullExpandedPath, originalTemplatePath);
                            }
                        }
                    }
                }
            }

            if (!ResourceMappings.TryAdd(expandedTemplatePath, originalTemplatePath) && ResourceMappings[expandedTemplatePath] != originalTemplatePath)
            {
                throw new Exception("Error processing resource dependencies: " +
                    $"{expandedTemplatePath} currently maps to {ResourceMappings[expandedTemplatePath]}, instead of {originalTemplatePath}.");
            }

            expandedToOriginalMapping[expandedTemplatePath] = originalTemplatePath;
            if (!originalToExpandedMapping.TryAdd(originalTemplatePath, new List<string> { expandedTemplatePath }))
            {
                originalToExpandedMapping[originalTemplatePath].Add(expandedTemplatePath);
            }
        }

        /// <summary>
        /// Flattens resources that are defined inside other resources.
        /// </summary>
        /// <param name="resources">Resources in the template.</param>
        /// <param name="evaluationHelper">Evaluation helper to resolve resource names.</param>
        /// <param name="parent">Identity and source paths of the containing resource.</param>
        private void SaveFlattenedResources(TemplateResource[] resources, TemplateExpressionEvaluationHelper evaluationHelper, FlattenedResource parent = null)
        {
            var siblingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parameterDerivedNames = new HashSet<(string Type, string Name)>();
            for (int i = 0; i < resources.Length; i++)
            {
                var resource = resources[i];
                if (parent != null)
                {
                    resource.Path = $"{parent.Resource.Path}.resources[{i}]";
                }
                else if (resource.Path == "")
                {
                    resource.Path = $"resources[{i}]";
                }

                evaluationHelper.OnGetCopyContext = () => resource.CopyContext;
                bool hasResolvedLocalName = ResolveIdentifier(resource.Name, evaluationHelper);
                var resourceInfo = new FlattenedResource(
                    resource,
                    $"{(parent == null ? "" : parent.ExpandedPath + ".")}resources[{i}]",
                    parent == null ? resource.Name.Value : $"{parent.Name}/{resource.Name.Value}",
                    parent == null ? resource.Type.Value : $"{parent.Type}/{resource.Type.Value}",
                    (parent?.HasResolvedName ?? true) && hasResolvedLocalName,
                    (parent?.IsUnconditional ?? true) && (resource.Condition == null ||
                        (resource.Condition.Value?.Type == JTokenType.Boolean && resource.Condition.Value.Value<bool>())));

                // A known local name still identifies duplicate siblings beneath an unresolved parent.
                bool duplicateName = hasResolvedLocalName && !siblingNames.Add($"{resource.Name.Value} {resource.Type.Value}");
                if (!hasResolvedLocalName && resourceInfo.IsUnconditional && resource.Scope == null &&
                    !ExpressionsEngine.IsLanguageExpression(resource.Type.Value))
                {
                    var expression = ExpressionsEngine.ParseLanguageExpression(resource.Name.Value);
                    // This key proves equality only; it must never be used to bind dependencies.
                    duplicateName = IsParameterDerived(expression) &&
                        !parameterDerivedNames.Add((resource.Type.Value.ToUpperInvariant(), ExpressionsEngine.SerializeExpression(expression)));
                }

                if (duplicateName)
                {
                    throw new ArgumentException($"Duplicate resource declaration: {resourceInfo.Name} {resourceInfo.Type}.");
                }

                // Unresolved expressions are not deployment identities. Keep every expanded
                // instance, but only bind dependencies and detect duplicates using resolved names.
                if (resourceInfo.HasResolvedName)
                {
                    resolvedResources.Add($"{resourceInfo.Name} {resourceInfo.Type}", resourceInfo);
                }
                else
                {
                    logger?.LogWarning("The name of the resource at {resourcePath} could not be resolved. Name-based dependencies on this resource will not be inferred.", resourceInfo.ExpandedPath);
                }
                flattenedResources.Add(resourceInfo);

                if (resource.Resources != null)
                {
                    SaveFlattenedResources(resource.Resources, evaluationHelper, resourceInfo);
                }
            }
        }

        private bool ResolveIdentifier(TemplateGenericProperty<string> identifier, TemplateExpressionEvaluationHelper evaluationHelper)
        {
            if (!ExpressionsEngine.IsLanguageExpression(identifier.Value))
            {
                return true;
            }

            try
            {
                var value = ExpressionsEngine.EvaluateLanguageExpressionAsString(identifier.Value, evaluationHelper.EvaluationContext);
                if (ExpressionsEngine.IsLanguageExpression(value))
                {
                    return false;
                }

                identifier.Value = value;
                return true;
            }
            catch (Exception ex) when (ex is ExpressionException or TemplateValidationException)
            {
                logger?.LogDebug(ex, "The identifier expression {expression} could not be evaluated.", identifier.Value);
                return false;
            }
        }

        private static bool IsParameterDerived(LanguageExpression expression) =>
            expression is JTokenExpression ||
            (expression is FunctionExpression function &&
                (function.Function.Equals("parameters", StringComparison.OrdinalIgnoreCase) ||
                 function.Function.Equals("concat", StringComparison.OrdinalIgnoreCase) ||
                 function.Function.Equals("format", StringComparison.OrdinalIgnoreCase)) &&
                function.Parameters.All(IsParameterDerived) &&
                function.Properties.All(IsParameterDerived));

        /// <summary>
        /// Processes language expressions in the properties property of the resources.
        /// </summary>
        /// <param name="templateResource">The template resource to process language expressions for.</param>
        /// <param name="evaluationHelper">Evaluation helper to evaluate expressions</param>
        private void ProcessTemplateResourceLanguageExpressions(TemplateResource templateResource, TemplateExpressionEvaluationHelper evaluationHelper)
        {
            try
            {
                if (templateResource.Properties != null)
                {
                    evaluationHelper.OnGetCopyContext = () => templateResource.CopyContext;
                    InsensitiveHashSet evaluationsToSkip = new InsensitiveHashSet();
                    if (templateResource.Type.Value.Equals("Microsoft.Resources/deployments", StringComparison.OrdinalIgnoreCase))
                    {
                        evaluationsToSkip.Add("template");  // The tool should skip properties in nested templates to avoid false positive warnings
                    }

                    templateResource.Properties.Value = ExpressionsEngine.EvaluateLanguageExpressionsRecursive(
                        root: templateResource.Properties.Value,
                        evaluationContext: evaluationHelper.EvaluationContext, 
                        skipEvaluationPaths: evaluationsToSkip);
                }
            }
            catch (Exception ex)
            {
                // Do not throw if there was an issue with evaluating language expressions

                // We are using the resource name instead of the resource path because nested templates have a relative path that could be ambiguous:
                logger?.LogWarning(ex, "An exception occurred while evaluating the properties of the resource named {resourceName}", templateResource.OriginalName);
                logger?.LogDebug("Properties: {properties}", templateResource.Properties.Value);

                return;
            }

            return;
        }

        /// <summary>
        /// Gets the template expression evaluation helper.
        /// </summary>
        /// <param name="template">The template.</param>
        /// <returns>The template expression evaluation helper</returns>
        private TemplateExpressionEvaluationHelper GetTemplateFunctionEvaluationHelper(Template template)
        {
            var helper = new TemplateExpressionEvaluationHelper();

            var functionsLookup = template.GetFunctionDefinitions().ToInsensitiveDictionary(keySelector: function => function.Key, elementSelector: function => function.Function);

            var parametersLookup = template.Parameters.CoalesceEnumerable().ToInsensitiveDictionary(
                keySelector: parameter => parameter.Key,
                elementSelector: parameter => parameter.Value.Value);

            var variablesLookup = template.Variables.CoalesceEnumerable().ToInsensitiveDictionary(
                keySelector: variable => variable.Key,
                elementSelector: variable => variable.Value);

            helper.Initialize(
                metadata: template.Metadata,
                functionsLookup: functionsLookup,
                parametersLookup: parametersLookup,
                variablesLookup: variablesLookup,
                templateExtensionAliases: template.Extensions?.Keys,
                extensionConfigLookup: null,
                validationContext: null,
                metricsRecorder: null);

            // Set reference lookup
            helper.OnGetTemplateReference = (TemplateReference templateReference) =>
            {
                foreach (var resource in template.Resources)
                {
                    if (new[] { resource.Name.Value, resource.OriginalName }.Contains(templateReference.ResourceId))
                    {
                        return resource.Properties?.Value;
                    }
                }
                return ExpressionsEngine.EvaluateLanguageExpressionsRecursive(
                    root: templateReference.ResourceId,
                    evaluationContext: helper.EvaluationContext);
            };

            return helper;
        }

        /// <summary>
        /// Maps the resources to their original location.
        /// </summary>
        /// <param name="template">The template</param>
        /// <param name="copyNameMap">Mapping of the copy name, the original name of the resource, and index of resource in resource list.</param>
        private void MapTopLevelResources(Template template, Dictionary<string, (string, int)> copyNameMap)
        {
            // Set OriginalName back on resources that were copied
            // and map them to their original resource
            for (int i = 0; i < template.Resources.Length; i++)
            {
                var resource = template.Resources[i];
                if (resource.Copy != null && copyNameMap.TryGetValue(resource.Copy.Name.Value, out (string, int) originalValues))
                {
                    // Copied resource.  Update OriginalName and
                    // add mapping to original resource
                    resource.OriginalName = originalValues.Item1;                    
                    resource.Path = $"resources[{originalValues.Item2}]";

                    AddResourceMapping($"resources[{i}]", resource.Path);

                    continue;
                }
                    
                AddResourceMapping($"resources[{i}]", resource.Path);
            }
        }

        /// <summary>
        /// Set the original name property for each resource before processing language expressions in the template.
        /// This is used to help map to the original resource after processing.
        /// </summary>
        /// <param name="template">The template</param>
        private void SetOriginalResourceNames(Template template)
        {
            foreach (var resource in template.Resources)
            {
                resource.OriginalName = resource.Name.Value;
            }
        }

        /// <summary>
        /// Populates the deployment metadata data object.
        /// </summary>
        /// <param name="metadata">The deployment metadata <c>JSON</c>.</param>
        /// <returns>A dictionary with the metadata.</returns>
        internal InsensitiveDictionary<JToken> PopulateDeploymentMetadata(string metadata)
        {
            try
            {
                var metadataAsJObject = JObject.Parse(metadata);
                InsensitiveDictionary<JToken> metadataDictionary = new InsensitiveDictionary<JToken>();

                foreach (var property in metadataAsJObject.Properties())
                {
                    metadataDictionary.Add(property.Name, property.Value.ToObject<JToken>());
                }

                return metadataDictionary;
            }
            catch (JsonReaderException ex)
            {
                throw new Exception($"Error parsing metadata: {ex}");
            }
            catch (Exception ex)
            {
                throw new Exception($"Error populating metadata: {ex}");
            }
        }

        /// <summary>
        /// Populates the parameters data object.
        /// </summary>
        /// <param name="parameters">The required input parameters and their values <c>JSON</c>.</param>
        /// <returns>A dictionary with required parameters.</returns>
        internal InsensitiveDictionary<JToken> PopulateParameters(string parameters)
        {
            // Create the minimum parameters needed
            JObject parametersObject = JObject.Parse(parameters);
            InsensitiveDictionary<JToken> parametersDictionary = new InsensitiveDictionary<JToken>();

            if (parametersObject["parameters"] == null)
            {
                throw new Exception("Parameters property is not specified in the ARM Template parameters provided. Please ensure ARM Template parameters follows the following JSON schema https://schema.management.azure.com/schemas/2015-01-01/deploymentParameters.json#");
            }

            foreach (var parameter in parametersObject.InsensitiveToken("parameters").Value<JObject>()?.Properties() ?? Enumerable.Empty<JProperty>())
            {
                JToken parameterValueAsJToken = parameter.Value.ToObject<JObject>().Property("value")?.Value;

                // See if "reference" was specified instead of "value"
                bool isReference = false;
                if (parameterValueAsJToken == null)
                {
                    parameterValueAsJToken = parameter.Value.ToObject<JObject>().Property("reference")?.Value;
                    if (parameterValueAsJToken != null) isReference = true;
                }

                parametersDictionary.Add(parameter.Name, isReference ? $"REF_NOT_AVAIL_{parameter.Name}" : parameterValueAsJToken ?? string.Empty);
            }

            return parametersDictionary;
        }
    }
}
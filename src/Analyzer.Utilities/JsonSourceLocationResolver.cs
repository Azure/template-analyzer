// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Text.RegularExpressions;
using Microsoft.Azure.Templates.Analyzer.Types;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Microsoft.Azure.Templates.Analyzer.Utilities
{
    /// <summary>
    /// An <see cref="ISourceLocationResolver"/> used for resolving line numbers from an expanded JSON template to the original JSON template.
    /// </summary>
    public class JsonSourceLocationResolver : ISourceLocationResolver
    {
        private static readonly Regex resourceIndexInPath = new Regex(@"resources\[(?<index>\d+)\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private readonly TemplateContext templateContext;

        /// <summary>
        /// Create a new instance with the given <see cref="TemplateContext"/>.
        /// </summary>
        /// <param name="templateContext">The template context to map JSON paths against.</param>
        public JsonSourceLocationResolver(TemplateContext templateContext)
        {
            this.templateContext = templateContext ?? throw new ArgumentNullException(nameof(templateContext));
        }

        /// <summary>
        /// Given a JSON path in an expanded JSON template, find the equivalent line number
        /// in the original JSON template.
        /// </summary>
        /// <param name="pathInExpandedTemplate">The path in the expanded template
        /// to find the line number of in the original template.</param>
        /// <returns>The line number of the equivalent location in the original template,
        /// or 1 if it can't be determined.</returns>
        public SourceLocation ResolveSourceLocation(string pathInExpandedTemplate)
        {
            if (!TryGetPathInOriginalTemplate(
                pathInExpandedTemplate,
                allowPathOfResource: false,
                out JToken originalTemplateRoot,
                out string pathInOriginalTemplate,
                out string templateIdentifier))
            {
                return new SourceLocation(templateIdentifier, 1);
            }

            JToken tokenFromOriginalTemplate = originalTemplateRoot.InsensitiveToken(pathInOriginalTemplate, InsensitivePathNotFoundBehavior.LastValid);

            return new SourceLocation(
                this.templateContext.TemplateIdentifier,
                (tokenFromOriginalTemplate as IJsonLineInfo)?.LineNumber ?? 1);
        }

        /// <summary>
        /// Given a JSON path in an expanded JSON template, find the equivalent token
        /// in the original JSON template, before its expressions were processed.
        /// </summary>
        /// <param name="pathInExpandedTemplate">The path in the expanded template
        /// to find the token of in the original template.</param>
        /// <param name="behaviorWhenNotFound">What to return if the path does not exist in the original template.
        /// For example, a property of an object that was supplied by an expression does not exist in the original template.
        /// By default, null is returned; <see cref="InsensitivePathNotFoundBehavior.LastValid"/> returns the closest token that exists.</param>
        /// <returns>The token of the original template, or null if it can't be determined.</returns>
        public JToken ResolveOriginalToken(
            string pathInExpandedTemplate,
            InsensitivePathNotFoundBehavior behaviorWhenNotFound = InsensitivePathNotFoundBehavior.Null)
        {
            if (!TryGetPathInOriginalTemplate(
                pathInExpandedTemplate,
                allowPathOfResource: true,
                out JToken originalTemplateRoot,
                out string pathInOriginalTemplate,
                out _))
            {
                return null;
            }

            // The mapped path ends with a separator, which is not part of the path to find
            pathInOriginalTemplate = pathInOriginalTemplate.TrimEnd('.');

            return pathInOriginalTemplate.Length == 0
                ? originalTemplateRoot
                : originalTemplateRoot.InsensitiveToken(pathInOriginalTemplate, behaviorWhenNotFound);
        }

        /// <summary>
        /// Maps a path in the expanded template to a path in the original template.
        /// </summary>
        /// <param name="pathInExpandedTemplate">The path in the expanded template.</param>
        /// <param name="allowPathOfResource">
        /// Whether the path can be the one of a resource, without a property of it. If not, the mapping fails for it with an exception,
        /// as it always did for <see cref="ResolveSourceLocation(string)"/>, whose callers handle it (for example, the results of PowerShell rules are reported in line 1).
        /// </param>
        /// <param name="originalTemplateRoot">The root of the original template the returned path is relative to.</param>
        /// <param name="pathInOriginalTemplate">The equivalent path in the original template. It may not exist in it.</param>
        /// <param name="templateIdentifier">The identifier of the template where the path could not be mapped. Only set when returning false.</param>
        /// <returns>true if the path could be mapped; false if the resource it goes through has no equivalent in the original template.</returns>
        private bool TryGetPathInOriginalTemplate(
            string pathInExpandedTemplate,
            bool allowPathOfResource,
            out JToken originalTemplateRoot,
            out string pathInOriginalTemplate,
            out string templateIdentifier)
        {
            if (pathInExpandedTemplate == null)
            {
                throw new ArgumentNullException(nameof(pathInExpandedTemplate));
            }

            var rootTemplateContext = this.templateContext;
            while (rootTemplateContext != null && !rootTemplateContext.IsMainTemplate)
            {
                rootTemplateContext = rootTemplateContext.ParentContext;
            }

            if (rootTemplateContext == null)
            {
                throw new Exception("Could not find the context of the root template");
            }

            JToken expandedTemplateRoot = rootTemplateContext.ExpandedTemplate;
            originalTemplateRoot = rootTemplateContext.OriginalTemplate;

            if (originalTemplateRoot == null)
            {
                throw new ArgumentNullException(nameof(originalTemplateRoot));
            }

            pathInOriginalTemplate = null;
            templateIdentifier = null;

            // Handle path and prefixes backwards one level at a time to construct an accurate resources' path
            var currentContext = this.templateContext;
            var currentPathToEvaluate = pathInExpandedTemplate;
            string fullPathFromExpandedParentTemplate = string.Empty;

            while (currentContext != null && currentPathToEvaluate.Length > 0)
            {
                // If the path is in the resources array of the template
                var matches = resourceIndexInPath.Matches(currentPathToEvaluate);
                if (matches.Count > 0)
                {
                    // Get the path of the child resource in the expanded template
                    string resourceWithIndex = string.Join('.', matches);

                    // Verify the expanded template is available.
                    // (Avoid throwing earlier since this is not always needed.)
                    if (expandedTemplateRoot == null)
                    {
                        throw new ArgumentNullException(nameof(expandedTemplateRoot));
                    }

                    // The path can be the one of the resource itself, without a property of it
                    bool isPathOfResource = allowPathOfResource && currentPathToEvaluate.Length == resourceWithIndex.Length;
                    string remainingPathAtResourceScope = isPathOfResource
                        ? string.Empty
                        : currentPathToEvaluate[(resourceWithIndex.Length + 1)..];

                    if (!currentContext.ResourceMappings.TryGetValue(resourceWithIndex, out string originalResourcePath))
                    {
                        templateIdentifier = currentContext.TemplateIdentifier;
                        return false;
                    }

                    fullPathFromExpandedParentTemplate = isPathOfResource
                        ? $"{originalResourcePath}.{fullPathFromExpandedParentTemplate}"
                        : $"{originalResourcePath}.{remainingPathAtResourceScope}.{fullPathFromExpandedParentTemplate}";
                }
                else
                {
                    fullPathFromExpandedParentTemplate = $"{currentPathToEvaluate}.{fullPathFromExpandedParentTemplate}";
                }
                currentPathToEvaluate = currentContext.PathPrefix;
                currentContext = currentContext.ParentContext;
            }

            pathInOriginalTemplate = fullPathFromExpandedParentTemplate;
            return true;
        }
    }
}
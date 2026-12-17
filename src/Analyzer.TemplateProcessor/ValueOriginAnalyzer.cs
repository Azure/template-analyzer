// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Azure.Deployments.Core.Exceptions;
using Azure.Deployments.Expression.Engines;
using Azure.Deployments.Expression.Expressions;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.Azure.Templates.Analyzer.Utilities;
using Newtonsoft.Json.Linq;

namespace Microsoft.Azure.Templates.Analyzer.TemplateProcessor
{
    /// <summary>
    /// Determines where the values in an ARM template come from, and whether they can be known from the template source.
    /// </summary>
    /// <remarks>
    /// Templates are processed with placeholder values for the inputs that are not available when analyzing them
    /// (like the parameters that have no default or supplied value), so a value evaluated from such an input
    /// does not reflect a real deployment.
    /// This class does not evaluate expressions. It follows the parameters and variables an expression depends on,
    /// and checks that each of them has a value in the source and that only functions with deterministic results are used.
    /// The functions known to be deterministic are the ones in the registry of the ARM expression library (and the functions to define lambdas), which excludes
    /// functions that depend on the deployment (like <c>resourceGroup()</c> or <c>reference()</c>)
    /// and nondeterministic functions (like <c>utcNow()</c> or <c>newGuid()</c>).
    /// </remarks>
    public static class ValueOriginAnalyzer
    {
        private const int MaximumDepth = 256;

        private const string DefinitionsReferencePrefix = "#/definitions/";

        // The parts of a JSON path: names, indexes of arrays, and names between quotes, like in resources['looped[0]'].properties.rules[0].enabled
        private static readonly Regex PathPart = new(@"\['(?:[^'\\]|\\.)*'\]|\[\d+\]|[^.\[\]]+", RegexOptions.Compiled);

        /// <summary>
        /// Determines where a value of the original template comes from.
        /// </summary>
        /// <param name="value">
        /// The value to analyze, as a token of the original (not processed) template.
        /// It can be a property value or a whole object or array, in which case the result takes into account all of the values inside it.
        /// </param>
        /// <param name="suppliedParameters">
        /// The values supplied for the template parameters (the <c>parameters</c> object of a parameters file), if any.
        /// A parameter that has a supplied value is known, unless it is secure or the value is a reference to a secret or an external input.
        /// </param>
        /// <returns>
        /// <see cref="ValueOrigin.Literal"/> if the value has no expressions;
        /// <see cref="ValueOrigin.ResolvedExpression"/> if it has expressions and all of their inputs are known;
        /// <see cref="ValueOrigin.UnresolvedExpression"/> if any of the expressions depends on an input that is not known,
        /// or is in a nested template.
        /// </returns>
        /// <remarks>
        /// The expressions in a nested template (an object with a <c>$schema</c> property, like the template of a deployment or a module)
        /// are evaluated with the parameters and variables of that template, which receive their values from the properties of the deployment.
        /// Those are not followed, so these expressions are always <see cref="ValueOrigin.UnresolvedExpression"/>.
        /// </remarks>
        public static ValueOrigin GetValueOrigin(JToken value, JObject suppliedParameters = null)
        {
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }

            var template = value.Root as JObject;

            // Nested deployments have their own scope for parameters and variables.
            // Do not borrow the definitions of the parent template for them.
            bool isInNestedTemplate = value.AncestorsAndSelf().OfType<JObject>().Any(ancestor => !ReferenceEquals(ancestor, template) && IsTemplate(ancestor));

            return GetOrigin(value, new Scope(template, suppliedParameters), isInNestedTemplate, depth: 0);
        }

        /// <summary>
        /// Determines where the value at a location of the processed template comes from in the original template.
        /// </summary>
        /// <param name="templateContext">The context of the template, with its original and processed forms.</param>
        /// <param name="pathInExpandedTemplate">The JSON path of the value in the processed template.</param>
        /// <param name="suppliedParameters">
        /// The values supplied for the template parameters (the <c>parameters</c> object of a parameters file), if any.
        /// See <see cref="GetValueOrigin(JToken, JObject)"/>.
        /// </param>
        /// <returns>
        /// For a value that is in the original template, or that comes from an expression of it (for example, a property of an object that is the value of a variable,
        /// or an item of an array that is the value of a parameter), the origin determined by <see cref="GetValueOrigin(JToken, JObject)"/>.
        /// <see cref="ValueOrigin.Literal"/> for a property that is not defined in the original template, since the template says nothing about it,
        /// unless the processing of the template stopped because of an error (see <see cref="TemplateContext.IsPartiallyProcessed"/>).
        /// <see cref="ValueOrigin.UnresolvedExpression"/> for a value that can't be traced to the original template, or that comes
        /// from an expression that could not be evaluated when processing the template.
        /// </returns>
        /// <exception cref="ArgumentException">The context has no processed template.</exception>
        public static ValueOrigin GetValueOrigin(TemplateContext templateContext, string pathInExpandedTemplate, JObject suppliedParameters = null)
        {
            if (templateContext == null)
            {
                throw new ArgumentNullException(nameof(templateContext));
            }

            if (pathInExpandedTemplate == null)
            {
                throw new ArgumentNullException(nameof(pathInExpandedTemplate));
            }

            if (templateContext.ExpandedTemplate == null)
            {
                throw new ArgumentException("The processed template is required to determine where its values come from.", nameof(templateContext));
            }

            var resolver = new JsonSourceLocationResolver(templateContext);

            // Find the longest part of the path that exists in the original template.
            // The values that are in the rest of the path are not in it: they were supplied by an expression, a loop, or they are not defined.
            // The root of the template, which is the path with no parts, is always found.
            var parts = PathPart.Matches(pathInExpandedTemplate);
            int resolvedParts = parts.Count;
            var closestToken = resolver.ResolveOriginalToken(pathInExpandedTemplate);
            while (closestToken == null && resolvedParts > 0)
            {
                resolvedParts--;
                closestToken = resolver.ResolveOriginalToken(
                    resolvedParts == 0 ? string.Empty : pathInExpandedTemplate[..(parts[resolvedParts - 1].Index + parts[resolvedParts - 1].Length)]);
            }

            if (resolvedParts < parts.Count && !IsExpression(closestToken))
            {
                return GetOriginOfMissingValue(templateContext, pathInExpandedTemplate, closestToken, parts[resolvedParts], suppliedParameters);
            }

            var origin = GetValueOrigin(closestToken, suppliedParameters);

            // An expression that is still in the processed template could not be evaluated, for example because of an error processing the template.
            // The value of the processed template is not the one of a deployment in that case, even if the inputs of the expression are known.
            // This also covers the paths that are below an expression that could not be evaluated, since the path does not exist in the processed template.
            return origin == ValueOrigin.ResolvedExpression &&
                IsUnevaluated(templateContext.ExpandedTemplate.InsensitiveToken(pathInExpandedTemplate, InsensitivePathNotFoundBehavior.LastValid))
                    ? ValueOrigin.UnresolvedExpression
                    : origin;
        }

        /// <summary>
        /// Determines where the value of a failed result comes from in the original template,
        /// taking into account the values that decided that the result is a failure.
        /// </summary>
        /// <param name="templateContext">The context of the template that was evaluated, with its original and processed forms.</param>
        /// <param name="result">The result to analyze. Its <see cref="Result.JsonPath"/> is the location of the value in the processed template.</param>
        /// <param name="suppliedParameters">
        /// The values supplied for the template parameters (the <c>parameters</c> object of a parameters file), if any.
        /// See <see cref="GetValueOrigin(JToken, JObject)"/>.
        /// </param>
        /// <param name="originsByPath">
        /// The origins that were already determined for the paths of the processed template, which are not determined again.
        /// The origins determined by this call are added to it. It can be shared by the calls for the same <paramref name="templateContext"/>
        /// and <paramref name="suppliedParameters"/>, which saves time when many results depend on the same values.
        /// </param>
        /// <returns>
        /// The least trustworthy origin between the one of the value at <see cref="Result.JsonPath"/>, the ones of
        /// the values at <see cref="Result.ConditionJsonPaths"/>, and, for each collection of <see cref="Result.AlternativeJsonPaths"/>,
        /// the most trustworthy one of its values, as determined by <see cref="GetValueOrigin(TemplateContext, string, JObject)"/>;
        /// or <see cref="ValueOrigin.NotDetermined"/> if the result has no <see cref="Result.JsonPath"/>.
        /// </returns>
        /// <remarks>
        /// A rule that is evaluated only for some resources (by their type or a condition on their properties)
        /// does not apply to a resource when the values it checks come from placeholders, even if the value that fails is a literal.
        /// In the same way, a rule that fails only if all of its alternatives fail does not fail if an alternative
        /// has no value that is a failure in a real deployment, because all of them are different from the placeholders they were evaluated with.
        /// </remarks>
        public static ValueOrigin GetValueOrigin(
            TemplateContext templateContext,
            Result result,
            JObject suppliedParameters = null,
            IDictionary<string, ValueOrigin> originsByPath = null)
        {
            if (templateContext == null)
            {
                throw new ArgumentNullException(nameof(templateContext));
            }

            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            if (string.IsNullOrEmpty(result.JsonPath))
            {
                return ValueOrigin.NotDetermined;
            }

            originsByPath ??= new Dictionary<string, ValueOrigin>(StringComparer.Ordinal);

            var origin = GetOriginOfPath(templateContext, result.JsonPath, suppliedParameters, originsByPath);

            // All of the values that decided that the rule applies have to be known
            foreach (var conditionPath in result.ConditionJsonPaths ?? [])
            {
                if (origin == ValueOrigin.UnresolvedExpression)
                {
                    return origin;
                }

                if (conditionPath != null)
                {
                    origin = Combine(origin, GetOriginOfPath(templateContext, conditionPath, suppliedParameters, originsByPath));
                }
            }

            // Each alternative that failed is a failure if any of its values is, so the most trustworthy one counts
            foreach (var alternative in result.AlternativeJsonPaths ?? [])
            {
                if (origin == ValueOrigin.UnresolvedExpression)
                {
                    return origin;
                }

                var originOfAlternative = ValueOrigin.UnresolvedExpression;
                bool hasValues = false;
                foreach (var alternativePath in alternative ?? [])
                {
                    if (alternativePath == null)
                    {
                        continue;
                    }

                    hasValues = true;
                    var originOfValue = GetOriginOfPath(templateContext, alternativePath, suppliedParameters, originsByPath);
                    if ((int)originOfValue < (int)originOfAlternative)
                    {
                        originOfAlternative = originOfValue;
                    }

                    if (originOfAlternative == ValueOrigin.Literal)
                    {
                        break;
                    }
                }

                if (hasValues)
                {
                    origin = Combine(origin, originOfAlternative);
                }
            }

            return origin;
        }

        private static ValueOrigin GetOriginOfPath(
            TemplateContext templateContext,
            string path,
            JObject suppliedParameters,
            IDictionary<string, ValueOrigin> originsByPath)
        {
            if (!originsByPath.TryGetValue(path, out var origin))
            {
                origin = GetValueOrigin(templateContext, path, suppliedParameters);
                originsByPath[path] = origin;
            }

            return origin;
        }

        /// <summary>
        /// Determines where a value comes from when part of its path is not in the original template, but the parent of that part is.
        /// </summary>
        /// <param name="templateContext">The context of the template.</param>
        /// <param name="pathInExpandedTemplate">The path of the value in the processed template.</param>
        /// <param name="parent">The closest token of the original template that is in the path.</param>
        /// <param name="missingPart">The first part of the path that is not in the original template, which is below <paramref name="parent"/>.</param>
        /// <param name="suppliedParameters">The values supplied for the template parameters.</param>
        private static ValueOrigin GetOriginOfMissingValue(
            TemplateContext templateContext,
            string pathInExpandedTemplate,
            JToken parent,
            Match missingPart,
            JObject suppliedParameters)
        {
            // Only a property that is not in an object can be known to be not defined. Everything else is a value that can't be traced to the original template,
            // like the items of an array that has fewer in the original, or the resources created by a loop in a template that uses symbolic names.
            string name = missingPart.Value.StartsWith('[') ? null : missingPart.Value;
            if (parent is not JObject container ||
                name == null ||
                container.Property(name, StringComparison.OrdinalIgnoreCase) != null)
            {
                return ValueOrigin.UnresolvedExpression;
            }

            // Something that is not in the original template created the property if the processed template has it
            bool isInProcessedTemplate = templateContext.ExpandedTemplate
                .InsensitiveToken(pathInExpandedTemplate[..(missingPart.Index + missingPart.Length)]) != null;

            // A copy of properties creates the properties that are not in the object, with the values of the definition of the copy that has its name.
            if (container.GetValue("copy", StringComparison.OrdinalIgnoreCase) is JArray copies)
            {
                foreach (var copy in copies)
                {
                    var copyName = (copy as JObject)?.GetValue("name", StringComparison.OrdinalIgnoreCase);
                    if (copyName is not JValue { Type: JTokenType.String } || IsExpression(copyName.ToString()))
                    {
                        return ValueOrigin.UnresolvedExpression;
                    }

                    if (string.Equals(copyName.ToString(), name, StringComparison.OrdinalIgnoreCase))
                    {
                        // The copy was not expanded if the processed template does not have the property
                        return isInProcessedTemplate ? GetValueOrigin(copy, suppliedParameters) : ValueOrigin.UnresolvedExpression;
                    }
                }
            }

            // The template does not define the property, and nothing else could have: unless the processing of the template stopped
            // because of an error, which leaves the copies and child resources that could define it as they were in the original.
            return isInProcessedTemplate || IsPartiallyProcessed(templateContext)
                ? ValueOrigin.UnresolvedExpression
                : ValueOrigin.Literal;
        }

        /// <summary>
        /// Checks if the processing of the expressions of a template, or of the templates that have it nested, stopped because of an error.
        /// </summary>
        private static bool IsPartiallyProcessed(TemplateContext templateContext)
        {
            for (var context = templateContext; context != null; context = context.ParentContext)
            {
                if (context.IsPartiallyProcessed)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Checks if a value of the processed template has an expression that could not be evaluated,
        /// or the value that replaces the outputs that fail to be evaluated.
        /// </summary>
        private static bool IsUnevaluated(JToken processedValue) =>
            processedValue is JContainer container
                ? container.Descendants().OfType<JValue>().Any(IsUnevaluatedValue)
                : processedValue is JValue value && IsUnevaluatedValue(value);

        private static bool IsUnevaluatedValue(JValue value) =>
            value.Type == JTokenType.String &&
            (IsExpression(value.ToString()) || value.ToString() == ArmTemplateProcessor.NotParsedOutputValue);

        /// <summary>
        /// Checks if an object is a template, which has a <c>$schema</c> property.
        /// </summary>
        private static bool IsTemplate(JObject value) =>
            value.Property("$schema", StringComparison.OrdinalIgnoreCase) != null;

        /// <summary>
        /// Checks if a token is a string that is a language expression.
        /// </summary>
        private static bool IsExpression(JToken token) =>
            token is JValue { Type: JTokenType.String } value && IsExpression(value.ToString());

        private static ValueOrigin GetOrigin(JToken token, Scope scope, bool isInNestedTemplate, int depth)
        {
            if (depth >= MaximumDepth)
            {
                return ValueOrigin.UnresolvedExpression;
            }

            var origin = ValueOrigin.Literal;

            switch (token)
            {
                case JObject obj:
                    isInNestedTemplate |= !ReferenceEquals(obj, scope.Template) && IsTemplate(obj);

                    foreach (var property in obj.Properties())
                    {
                        origin = Combine(origin, GetOrigin(property, scope, isInNestedTemplate, depth));
                        if (origin == ValueOrigin.UnresolvedExpression)
                        {
                            break;
                        }
                    }

                    return origin;

                case JProperty property:
                    // The name of a property can only be known by evaluating its expression.
                    return IsExpression(property.Name)
                        ? ValueOrigin.UnresolvedExpression
                        : GetOrigin(property.Value, scope, isInNestedTemplate, depth + 1);

                case JArray array:
                    foreach (var item in array)
                    {
                        origin = Combine(origin, GetOrigin(item, scope, isInNestedTemplate, depth + 1));
                        if (origin == ValueOrigin.UnresolvedExpression)
                        {
                            break;
                        }
                    }

                    return origin;

                case JValue { Type: JTokenType.String } stringValue when IsExpression(stringValue.ToString()):
                    return !isInNestedTemplate && HasKnownInputs(stringValue.ToString(), scope, depth + 1)
                        ? ValueOrigin.ResolvedExpression
                        : ValueOrigin.UnresolvedExpression;

                case JValue { Type: JTokenType.Raw }:
                    // The content is not known, and could be anything
                    return ValueOrigin.UnresolvedExpression;

                case JValue:
                    return ValueOrigin.Literal;

                default:
                    // Other types of tokens are not part of the JSON of a template
                    return ValueOrigin.UnresolvedExpression;
            }
        }

        /// <summary>
        /// Combines the origins of two values, keeping the one that deserves less trust.
        /// </summary>
        private static ValueOrigin Combine(ValueOrigin first, ValueOrigin second) =>
            (ValueOrigin)Math.Max((int)first, (int)second);

        /// <summary>
        /// Checks if a string is a language expression. Strings that start with <c>[[</c> are literals: that is how a string that starts with <c>[</c> is escaped.
        /// </summary>
        private static bool IsExpression(string value) =>
            ExpressionsEngine.IsLanguageExpression(value) && !value.StartsWith("[[", StringComparison.Ordinal);

        private static bool HasKnownInputs(string expression, Scope scope, int depth)
        {
            try
            {
                return HasKnownInputs(ExpressionsEngine.ParseLanguageExpression(expression), scope, depth);
            }
            catch (ExpressionException)
            {
                return false;
            }
        }

        private static bool HasKnownInputs(LanguageExpression expression, Scope scope, int depth)
        {
            if (depth >= MaximumDepth)
            {
                return false;
            }

            if (expression is JTokenExpression)
            {
                return true;
            }

            if (expression is not FunctionExpression function)
            {
                return false;
            }

            if (!(function.Properties ?? []).All(property => HasKnownInputs(property, scope, depth + 1)))
            {
                return false;
            }

            if (function.Function.Equals("parameters", StringComparison.OrdinalIgnoreCase))
            {
                return IsKnownReference("parameters", function, scope, depth, IsKnownParameter);
            }

            if (function.Function.Equals("variables", StringComparison.OrdinalIgnoreCase))
            {
                return IsKnownReference("variables", function, scope, depth, IsKnownVariable);
            }

            return IsDeterministic(function.Function) &&
                (function.Parameters ?? []).All(parameter => HasKnownInputs(parameter, scope, depth + 1));
        }

        /// <summary>
        /// Checks if a function always gives the same result for the same arguments.
        /// </summary>
        private static bool IsDeterministic(string function) =>
            ExpressionBuiltInFunctions.Functions.IsBuiltInFunction(function) ||

            // The functions to define lambdas are not in the registry. The values of the variables of a lambda
            // come from the other arguments of the function that takes the lambda, which are also checked.
            function.Equals("lambda", StringComparison.OrdinalIgnoreCase) ||
            function.Equals("lambdaVariables", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Checks if the parameter or variable referenced by a call to <c>parameters()</c> or <c>variables()</c> is known.
        /// The result is remembered, and a reference that depends on itself is not known.
        /// </summary>
        private static bool IsKnownReference(
            string section,
            FunctionExpression function,
            Scope scope,
            int depth,
            Func<string, Scope, int, bool> isKnown)
        {
            if (scope.Template == null ||
                function.Parameters?.Length != 1 ||
                function.Parameters[0] is not JTokenExpression { Value.Type: JTokenType.String } name)
            {
                return false;
            }

            string key = section + ":" + name.Value;
            if (scope.KnownReferences.TryGetValue(key, out bool known))
            {
                return known;
            }

            if (!scope.ReferencesBeingChecked.Add(key))
            {
                return false;
            }

            try
            {
                known = isKnown(name.Value.ToString(), scope, depth + 1);
            }
            finally
            {
                scope.ReferencesBeingChecked.Remove(key);
            }

            scope.KnownReferences[key] = known;
            return known;
        }

        private static bool IsKnownParameter(string name, Scope scope, int depth)
        {
            var definitions = scope.Template.GetValue("parameters", StringComparison.OrdinalIgnoreCase) as JObject;
            if (definitions?.GetValue(name, StringComparison.OrdinalIgnoreCase) is not JObject definition ||
                IsSecure(definition, scope.Template, depth))
            {
                return false;
            }

            var supplied = scope.SuppliedParameters?.GetValue(name, StringComparison.OrdinalIgnoreCase);
            if (supplied != null)
            {
                // The value is a literal even if it resembles an expression. References to secrets and external inputs have no value.
                return supplied is JObject assignment &&
                    assignment.Property("value") != null &&
                    assignment.Property("reference") == null &&
                    assignment.Property("expression") == null;
            }

            // A parameter without a default or supplied value is given a placeholder when processing the template.
            var defaultValue = definition.GetValue("defaultValue", StringComparison.OrdinalIgnoreCase);
            return defaultValue != null && GetOrigin(defaultValue, scope, isInNestedTemplate: false, depth + 1) != ValueOrigin.UnresolvedExpression;
        }

        private static bool IsKnownVariable(string name, Scope scope, int depth)
        {
            var definitions = scope.Template.GetValue("variables", StringComparison.OrdinalIgnoreCase) as JObject;
            var value = definitions?.GetValue(name, StringComparison.OrdinalIgnoreCase);
            return value != null && GetOrigin(value, scope, isInNestedTemplate: false, depth + 1) != ValueOrigin.UnresolvedExpression;
        }

        /// <summary>
        /// Checks if the definition of a parameter is of a secure type, following the references to user-defined types.
        /// A type that can't be resolved is considered secure, to avoid using values that could be secrets.
        /// </summary>
        private static bool IsSecure(JObject definition, JObject template, int depth)
        {
            if (depth >= MaximumDepth)
            {
                return true;
            }

            var type = definition.GetValue("type", StringComparison.OrdinalIgnoreCase)?.ToString();
            if (type != null)
            {
                return type.StartsWith("secure", StringComparison.OrdinalIgnoreCase);
            }

            var reference = definition.GetValue("$ref", StringComparison.OrdinalIgnoreCase)?.ToString();
            if (reference == null)
            {
                return false;
            }

            var definitions = template.GetValue("definitions", StringComparison.OrdinalIgnoreCase) as JObject;
            return !reference.StartsWith(DefinitionsReferencePrefix, StringComparison.Ordinal) ||
                definitions?.GetValue(reference[DefinitionsReferencePrefix.Length..], StringComparison.OrdinalIgnoreCase) is not JObject referencedType ||
                IsSecure(referencedType, template, depth + 1);
        }

        /// <summary>
        /// The state used while analyzing a value.
        /// </summary>
        private sealed class Scope
        {
            public Scope(JObject template, JObject suppliedParameters)
            {
                this.Template = template;
                this.SuppliedParameters = suppliedParameters;
            }

            /// <summary>
            /// Gets the template that has the definitions of the parameters and variables, or null if it's not available.
            /// </summary>
            public JObject Template { get; }

            /// <summary>
            /// Gets the values supplied for the parameters of the template.
            /// </summary>
            public JObject SuppliedParameters { get; }

            /// <summary>
            /// Gets the parameters and variables already analyzed, and whether they are known.
            /// This avoids analyzing the same definition many times when it is used by many others.
            /// </summary>
            public Dictionary<string, bool> KnownReferences { get; } = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>
            /// Gets the parameters and variables being analyzed, used to detect definitions that depend on themselves.
            /// </summary>
            public HashSet<string> ReferencesBeingChecked { get; } = new(StringComparer.OrdinalIgnoreCase);
        }
    }
}

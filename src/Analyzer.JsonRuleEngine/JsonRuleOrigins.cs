// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.RuleEngines.JsonEngine.Expressions;
using Microsoft.Azure.Templates.Analyzer.RuleEngines.JsonEngine.Operators;
using Microsoft.Azure.Templates.Analyzer.Types;
using Newtonsoft.Json.Linq;

namespace Microsoft.Azure.Templates.Analyzer.RuleEngines.JsonEngine
{
    /// <summary>What a rule needs to know about a path to establish the operator's result.</summary>
    internal enum RuleInput
    {
        Value,
        Presence,
        ContainerShape
    }

    /// <summary>
    /// Determines the inputs needed to establish each outcome, then applies the enclosing decisions to failed leaves.
    /// </summary>
    internal sealed class JsonRuleOrigins
    {
        private readonly record struct Evidence(ValueOrigin Origin, IEnumerable<string> Conditions, string ValuePath = null)
        {
            public IEnumerable<string> Paths => ValuePath == null ? Conditions : Conditions.Append(ValuePath);
        }

        private Evidence outcome;
        private IEnumerable<string> scopePaths;
        private IReadOnlyCollection<string> alternativePaths;

        /// <summary>
        /// Resolves the inputs for a failed rule once, then propagates the enclosing conditions to each failure.
        /// </summary>
        /// <param name="evaluation">The failed rule evaluation, including any skipped scopes.</param>
        /// <param name="getOrigin">Core's path lookup for this scenario, or null for path diagnostics alone.</param>
        internal static void SetValueOrigins(JsonRuleEvaluation evaluation, Func<string, RuleInput, ValueOrigin> getOrigin)
        {
            Resolve(evaluation, getOrigin);
            Apply(evaluation, ValueOrigin.Literal, [], []);
        }

        private static Evidence Resolve(JsonRuleEvaluation evaluation, Func<string, RuleInput, ValueOrigin> getOrigin)
        {
            Evidence ForPath(string path, RuleInput input = RuleInput.Value) => new(
                string.IsNullOrEmpty(path) || getOrigin == null ? ValueOrigin.NotDetermined : getOrigin(path, input), [], path);

            if (evaluation.UnmatchedCollectionPath != null)
            {
                return ForPath(evaluation.UnmatchedCollectionPath);
            }

            if (evaluation.SkippedWhere != null)
            {
                // Every match must still be false for the scope to remain excluded.
                return RequireAll(evaluation.SkippedWhere.Select(w => Resolve(w, getOrigin)).ToArray());
            }

            var guards = new List<Evidence>();
            foreach (var (typePath, where) in evaluation.Conditions ?? [])
            {
                if (typePath != null)
                {
                    guards.Add(ForPath(typePath));
                }

                if (where != null)
                {
                    // Where matches if any scope passes. A single known match is sufficient.
                    guards.Add(where.Where(w => w.Passed && w.HasResults)
                        .Select(w => Resolve(w, getOrigin))
                        .MinBy(match => Rank(match.Origin)));
                }
            }

            // A failed anyOf (or a passing allOf inside a where) needs every outcome, including the
            // reasons scopes were skipped. An entirely skipped subtree can also hide an alternative.
            bool requireAll = evaluation.Expression is AnyOfExpression ? !evaluation.Passed : evaluation.Passed;
            bool hasResults = evaluation.HasResults;
            if (evaluation.Skipped != null && (requireAll || !hasResults))
            {
                guards.AddRange(evaluation.Skipped.Select(child => Resolve(child, getOrigin)));
            }

            var scope = RequireAll(guards);
            if (!hasResults)
            {
                return scope;
            }

            var origins = evaluation.Origins = new JsonRuleOrigins { scopePaths = scope.Paths };
            Evidence body;
            if (evaluation.Result != null)
            {
                var input = (evaluation.Expression as LeafExpression)?.Operator switch
                {
                    ExistsOperator => RuleInput.Presence,
                    EqualsOperator { SpecifiedValue: JArray { Count: 0 } } or HasValueOperator => RuleInput.ContainerShape,
                    _ => RuleInput.Value
                };
                body = ForPath(evaluation.Result.JsonPath, input);
            }
            else
            {
                var children = evaluation.Children.Where(child => child.Passed == evaluation.Passed)
                    .Select(child => Resolve(child, getOrigin)).ToArray();
                body = requireAll ? RequireAll(children) : children.MinBy(child => Rank(child.Origin));

                // Keep independent allOf failures together for diagnostics. Guarded or nested alternatives
                // need the paths of the selected failure, not a mix of different branches' conditions.
                if (!requireAll && !evaluation.Passed && children.Length > 1 &&
                    children.All(child => child.ValuePath != null && !child.Conditions.Any()))
                {
                    origins.alternativePaths = children.Select(child => child.ValuePath).Distinct().ToArray();
                }
            }

            origins.outcome = new Evidence(Weaker(scope.Origin, body.Origin), scope.Paths.Concat(body.Conditions), body.ValuePath);
            if (body.ValuePath != null)
            {
                origins.alternativePaths ??= [body.ValuePath];
            }

            return origins.outcome;
        }

        private static Evidence RequireAll(IReadOnlyCollection<Evidence> inputs)
        {
            if (inputs.Count == 0)
            {
                return new Evidence(ValueOrigin.Literal, []);
            }

            var origin = inputs.Aggregate(ValueOrigin.Literal, (current, input) => Weaker(current, input.Origin));
            return new Evidence(origin, inputs.SelectMany(input => input.Paths));
        }

        private static int Rank(ValueOrigin origin) => origin == ValueOrigin.NotDetermined ? int.MaxValue : (int)origin;

        private static ValueOrigin Weaker(ValueOrigin first, ValueOrigin second) => Rank(first) >= Rank(second) ? first : second;

        private static void Apply(
            JsonRuleEvaluation evaluation,
            ValueOrigin enclosingOrigin,
            IEnumerable<string> conditions,
            IEnumerable<IReadOnlyCollection<string>> alternatives)
        {
            var origins = evaluation.Origins;
            var origin = Weaker(enclosingOrigin, origins.outcome.Origin);
            var scope = origins.scopePaths.Concat(conditions);
            if (evaluation.Result is Result result)
            {
                result.ValueOrigin = origin;
                result.ConditionJsonPaths = new PathView<string>(scope.Distinct());
                result.AlternativeJsonPaths = new PathView<IReadOnlyCollection<string>>(alternatives);
                return;
            }

            foreach (var child in evaluation.Children.Where(child => !child.Passed))
            {
                if (evaluation.Expression is not AnyOfExpression)
                {
                    Apply(child, origin, scope, alternatives);
                    continue;
                }

                // Expose the diagnostic paths on demand. Never copy or visit all siblings for each wildcard match.
                var others = evaluation.Children.Where(other => other != child).Select(other => other.Origins);
                Apply(child, origin,
                    scope.Concat(others.SelectMany(other => other.outcome.Conditions)),
                    others.Where(other => other.alternativePaths != null).Select(other => other.alternativePaths).Concat(alternatives));
            }
        }

        private sealed class PathView<T>(IEnumerable<T> paths) : IReadOnlyCollection<T>
        {
            public int Count => paths.Count();
            public IEnumerator<T> GetEnumerator() => paths.GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}

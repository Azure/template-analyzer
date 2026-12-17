// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;

namespace Microsoft.Azure.Templates.Analyzer.Types
{
    /// <summary>
    /// Describes the result of a TemplateAnalyzer rule against an ARM or Bicep template.
    /// </summary>
    public class Result : IEquatable<Result>
    {
        /// <summary>
        /// Gets a value indicating whether or not the rule for this result passed.
        /// </summary>
        public bool Passed { get; }

        /// <summary>
        /// Gets the source location where the rule was evaluated.
        /// </summary>
        public SourceLocation SourceLocation { get; }

        /// <summary>
        /// Gets or sets the JSON path to the location in the JSON where the rule was evaluated.
        /// </summary>
        public string JsonPath { get; set; }

        /// <summary>
        /// Gets the expression object associated with this result.
        /// </summary>
        public object Expression { get; set; }

        /// <summary>
        /// Gets or sets the origin of the value and the inputs needed to establish this failure.
        /// Only failed results of failed JSON evaluations have an origin; otherwise it is <see cref="Types.ValueOrigin.NotDetermined"/>.
        /// </summary>
        /// <remarks>
        /// Templates are evaluated with placeholder values for the inputs that are not available
        /// (for example, parameters without a default or supplied value).
        /// A failed result whose value is <see cref="Types.ValueOrigin.UnresolvedExpression"/> may be caused by such a placeholder,
        /// so it does not necessarily reflect a real deployment.
        /// The origin also takes into account the values that decided that the result is a failure
        /// (see <see cref="ConditionJsonPaths"/> and <see cref="AlternativeJsonPaths"/>).
        /// Two results at the same source location are equal even if their origins are different.
        /// </remarks>
        public ValueOrigin ValueOrigin { get; set; }

        /// <summary>
        /// Gets or sets a view of the processed JSON paths required in addition to <see cref="JsonPath"/>.
        /// These can include resource types, matching or skipped <c>where</c> conditions, and inputs
        /// required together to establish the failure of a nested <c>anyOf</c>.
        /// </summary>
        public IReadOnlyCollection<string> ConditionJsonPaths { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Gets or sets a view of the paths that establish the failure of other <c>anyOf</c> alternatives.
        /// One known failure per group is sufficient. Use <see cref="ValueOrigin"/> to filter results;
        /// enumerating these groups is only needed for diagnostics.
        /// </summary>
        public IReadOnlyCollection<IReadOnlyCollection<string>> AlternativeJsonPaths { get; set; } = Array.Empty<IReadOnlyCollection<string>>();

        /// <summary>
        /// Creates a <see cref="Result"/> that represents a result obtained from a rule.
        /// </summary>
        /// <param name="passed">Whether or not the rule for this result passed.</param>
        /// <param name="sourceLocation">The source location where the rule was evaluated.</param>
        /// <param name="jsonPath">The JSON path to the location in the JSON where the rule was evaluated.</param>
        /// <param name="expression">The expression associated with this result.</param>
        public Result(bool passed = false, SourceLocation sourceLocation = null, string jsonPath = null, object expression = null)
        {
            Passed = passed;
            SourceLocation = sourceLocation;
            JsonPath = jsonPath;
            Expression = expression;
        }

        /// <inheritdoc/>
        public bool Equals(Result other)
        {
            if (!Passed.Equals(other?.Passed)) return false;

            if (SourceLocation != null)
            {
                if (!SourceLocation.Equals(other.SourceLocation)) return false;
            }
            else if (other.SourceLocation != null) return false;

            return true;
        }

        /// <inheritdoc/>
        public override bool Equals(object other)
        {
            var result = other as Result;
            return (other != null) && Equals(result);
        }

        /// <inheritdoc/>
        public override int GetHashCode() => HashCode.Combine(this.Passed, this.SourceLocation);
    }
}
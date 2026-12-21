// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.Types;

namespace Microsoft.Azure.Templates.Analyzer.Reports
{
    /// <summary>
    /// Helper class for ReportsWriter
    /// </summary>
    public class ReportsHelper
    {
        private readonly HashSet<Finding> reportedFindings = new();

        private sealed record Finding(string RuleId, SourceLocation[] Locations)
        {
            public bool Equals(Finding other) =>
                other is not null && RuleId == other.RuleId && Locations.SequenceEqual(other.Locations);

            public override int GetHashCode()
            {
                var hash = new HashCode();
                hash.Add(RuleId);
                foreach (var location in Locations)
                {
                    hash.Add(location);
                }
                return hash.ToHashCode();
            }
        }

        /// <summary>
        /// Get all distinct results in an evaluation bucketed by source location file
        /// </summary>
        /// <param name="evaluations">Evaluations to get results for</param>
        /// <param name="filesToSkip">Files to not include results from</param>
        /// <returns>Dictionary of results indexed by source file</returns>
        public static Dictionary<string, List<(IEvaluation, IList<Result>)>> GetResultsByFile(
            IEnumerable<Types.IEvaluation> evaluations,
            IEnumerable<string> filesToSkip)
        {
            return GetResultsByFile(evaluations, filesToSkip, out int _);
        }

        /// <summary>
        /// Get all distinct results in an evaluation bucketed by source location file
        /// </summary>
        /// <param name="evaluations">Evaluations to get results for</param>
        /// <param name="filesToSkip">Files to not include results from</param>
        /// <param name="passedEvaluations">Out parameter that gives number of passed evaluations</param>
        /// <returns>Dictionary of results indexed by source file</returns>
        public static Dictionary<string, List<(IEvaluation, IList<Result>)>> GetResultsByFile(
            IEnumerable<Types.IEvaluation> evaluations,
            IEnumerable<string> filesToSkip,
            out int passedEvaluations)
        {
            return new ReportsHelper().GetNewResultsByFile(evaluations, filesToSkip, out passedEvaluations);
        }

        /// <summary>
        /// Remembers each rule and its failed source locations across writes by the same report writer.
        /// </summary>
        /// <param name="evaluations">Evaluations for the current template and parameter file.</param>
        /// <param name="passedEvaluations">Number of passed evaluations in this call only.</param>
        /// <returns>Previously unreported findings grouped by source file.</returns>
        internal Dictionary<string, List<(IEvaluation, IList<Result>)>> GetNewResultsByFile(
            IEnumerable<IEvaluation> evaluations, out int passedEvaluations) =>
            GetNewResultsByFile(evaluations, Array.Empty<string>(), out passedEvaluations);

        private Dictionary<string, List<(IEvaluation, IList<Result>)>> GetNewResultsByFile(
            IEnumerable<IEvaluation> evaluations,
            IEnumerable<string> filesToSkip,
            out int passedEvaluations)
        {
            var resultsByFile = new Dictionary<string, List<(IEvaluation, IList<Result>)>>();
            passedEvaluations = 0;

            foreach (var evaluation in evaluations)
            {
                if (!evaluation.Passed)
                {
                    (var actualFile, var failedResults) = GetResultsByFileInternal(evaluation);

                    if (filesToSkip.Contains(actualFile))
                    {
                        continue;
                    }

                    // Different parameter files can produce new findings in a previously reported template or module.
                    var finding = new Finding(evaluation.RuleId, failedResults.Select(result => result.SourceLocation).ToArray());
                    if (!reportedFindings.Add(finding))
                    {
                        continue;
                    }

                    if (!resultsByFile.ContainsKey(actualFile))
                    {
                        resultsByFile[actualFile] = new List<(IEvaluation, IList<Result>)>();
                    }
                    resultsByFile[actualFile].Add((evaluation, failedResults));
                }
                else
                {
                    passedEvaluations++;
                }
            }

            return resultsByFile;
        }

        /// <summary>
        /// Gets all failed results in an evaluation, sorts, and returns rule ID
        /// </summary>
        /// <param name="evaluation">The evaluation to get results for</param>
        /// <returns>A list of distinct failed results</returns>
        public static (string, IList<Result>) GetResultsByFileInternal(Types.IEvaluation evaluation)
        {
            // Get all distinct failed results in evaluation
            var failedResults = evaluation.GetFailedResults().Distinct().ToList();
            failedResults.Sort((x, y) => x.SourceLocation.LineNumber.CompareTo(y.SourceLocation.LineNumber));

            var actualFile = failedResults.First().SourceLocation.FilePath;

            return (actualFile, failedResults);
        }
    }
}

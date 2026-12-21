// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO;
using System.IO.Abstractions;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.CodeAnalysis.Sarif;

namespace Microsoft.Azure.Templates.Analyzer.Reports.UnitTests
{
    /// <summary>
    /// Simple wrapper class to enable mocking for System.IO.Abstractions.FileSystemStream for unit testing.
    /// </summary>
    internal class MockFileStream : FileSystemStream
    {
        public MockFileStream(Stream stream) : this(stream, "unusedTestPath", false)
        {
        }

        public MockFileStream(Stream stream, string path, bool isAsync) : base(stream, path, isAsync)
        {
        }
    }

    internal class Utilities
    {
        public static void WriteParameterScenarios(IReportWriter writer, bool prodFirst)
        {
            var template = (FileInfoBase)new FileInfo(TestCases.TestTemplateFilePath);
            var module = Path.Combine(TestCases.TestTemplateDirectory, "module.json");
            var scenarios = new[]
            {
                ("dev", new[]
                {
                    Failure("CHECK-MONITOR", template.FullName, 13),
                    Failure("CHECK-MODULE", module, 7)
                }),
                ("prod", new[]
                {
                    Failure("CHECK-BACKUP", template.FullName, 14),
                    Failure("CHECK-MODULE", module, 7),
                    Failure("CHECK-MODULE", module, 8)
                })
            };

            foreach (var (environment, evaluations) in prodFirst ? scenarios.Reverse() : scenarios)
            {
                var parameters = new FileInfo(Path.ChangeExtension(template.FullName, $"parameters-{environment}.json"));
                writer.WriteResults(evaluations, template, (FileInfoBase)parameters);
            }

            static MockEvaluation Failure(string ruleId, string path, int line) => new()
            {
                RuleId = ruleId,
                RuleName = ruleId,
                RuleShortDescription = ruleId,
                RuleFullDescription = ruleId,
                Recommendation = "Enable the setting",
                Severity = Severity.Medium,
                Evaluations = Enumerable.Empty<MockEvaluation>(),
                Result = new MockResult(false, new SourceLocation(path, line))
            };
        }

        public static FailureLevel GetLevelFromSeverity(Severity severity) =>
            severity switch
            {
                Severity.Low => FailureLevel.Note,
                Severity.Medium => FailureLevel.Warning,
                Severity.High => FailureLevel.Error,
                _ => FailureLevel.Error,
            };
    }
}

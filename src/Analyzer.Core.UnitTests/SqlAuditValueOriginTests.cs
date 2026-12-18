// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.IO;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.Types;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Microsoft.Azure.Templates.Analyzer.Core.UnitTests
{
    /// <summary>
    /// Exercises the built-in SQL audit rule against a Bicep child resource.
    /// </summary>
    [TestClass]
    public class SqlAuditValueOriginTests
    {
        [TestMethod]
        public void AnalyzeTemplate_BuiltInSqlAuditRule_UnknownEndpointDoesNotHideKnownRetentionFailures()
        {
            string templatePath = Path.Combine(Directory.GetCurrentDirectory(), "templates", "ResolvedSqlAuditing.bicep");
            var analyzer = TemplateAnalyzer.Create(includeNonSecurityRules: false, includePowerShellRules: false);

            Result[] Scan(string parameters = null) =>
                analyzer.AnalyzeTemplate(string.Empty, templatePath, parameters)
                    .Where(e => !e.Passed && e.RuleId == "TA-000028")
                    .SelectMany(e => e.GetFailedResults())
                    .ToArray();

            var results = Scan("""{ "parameters": { "days": { "value": 30 } } }""");
            Assert.AreEqual(4, results.Length);
            Assert.IsTrue(results.All(result => result.SourceLocation.FilePath == templatePath));
            var monitor = results.Single(r => r.SourceLocation.LineNumber == 13);
            var endpoint = results.Single(r => r.SourceLocation.LineNumber == 14);
            Assert.AreEqual(ValueOrigin.UnresolvedExpression, endpoint.ValueOrigin);

            // Both retention alternatives fail on the same line. The monitor setting independently fails the third.
            CollectionAssert.AreEquivalent(new[] { 13, 15, 15 }, results
                .Where(r => r.ValueOrigin is ValueOrigin.Literal or ValueOrigin.ResolvedExpression)
                .Select(r => r.SourceLocation.LineNumber).ToArray());
            var retention = results.First(r => r.SourceLocation.LineNumber == 15);
            Assert.AreEqual(2, retention.AlternativeJsonPaths.Count);
            CollectionAssert.AreEquivalent(
                new[] { monitor.JsonPath, endpoint.JsonPath },
                retention.AlternativeJsonPaths.Single(group => group.Contains(monitor.JsonPath)).ToArray());
            Assert.IsTrue(retention.AlternativeJsonPaths.Any(group => group.SequenceEqual(new[] { retention.JsonPath })));

            Assert.AreEqual(0, Scan().Length);
            Assert.AreEqual(0, Scan("""{ "parameters": { "days": { "value": 90 } } }""").Length);
            Assert.AreEqual(0, Scan("""{ "parameters": { "days": { "value": 30 }, "kind": { "value": "analytics" } } }""").Length);
        }
    }
}

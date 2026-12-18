// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

#nullable enable

using System.Collections.Generic;

namespace Microsoft.Azure.Templates.Analyzer.BicepProcessor
{
    /// <summary>
    /// The result of compiling a parameters file associated with a local Bicep template.
    /// </summary>
    /// <param name="TemplatePath">The full path selected by <c>using</c>, even when the assignments are invalid.</param>
    /// <param name="ParametersJson">The JSON parameters file, or null on failure. Do not analyze with defaults on failure.</param>
    /// <param name="DiagnosticCodes">Error codes without messages or parameter values. Empty on success.</param>
    public sealed record BicepParameterCompilation(string TemplatePath, string? ParametersJson, IReadOnlyList<string> DiagnosticCodes)
    {
        /// <inheritdoc/>
        public override string ToString() => $"{TemplatePath} [{string.Join(", ", DiagnosticCodes)}]";
    }
}

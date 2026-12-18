// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Microsoft.Azure.Templates.Analyzer.Core")]
[assembly: InternalsVisibleTo("Microsoft.Azure.Templates.Analyzer.RuleEngines.JsonEngine.UnitTests")]
[assembly: InternalsVisibleTo("Microsoft.Azure.Templates.Analyzer.RuleEngines.JsonEngine.FunctionalTests")]

// For Moq testing library
[assembly: InternalsVisibleTo("DynamicProxyGenAssembly2")]
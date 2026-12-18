# Analyze Bicep parameter files with .NET

Use `BicepTemplateProcessor.ConvertBicepParamToJson` in the `Azure.Templates.Analyzer.Core` library to compile a
[Bicep parameter file](https://learn.microsoft.com/azure/azure-resource-manager/bicep/parameter-files?tabs=Bicep).
The method resolves `using` relative to the parameter file, not the working directory. It returns a `BicepParameterCompilation`
with the full `TemplatePath`, the ARM `ParametersJson`, and `DiagnosticCodes`. The CLI doesn't accept `.bicepparam` files.

## Analyze each file independently

For example, `main.bicep` requires HTTPS by default:

```bicep
param requireHttps bool = true

resource app 'Microsoft.Web/sites@2022-03-01' = {
  name: 'sample-api'
  kind: 'api'
  location: 'eastus'
  properties: {
    httpsOnly: requireHttps
  }
}
```

`settings/dev.bicepparam` overrides that default:

```bicep
using '../main.bicep'
param requireHttps = false
```

The following .NET console app runs the built-in JSON rules. Run it from the directory containing `main.bicep`.
It reports [TA-000004](./built-in-rules.md#ta-000004-api-app-should-only-be-accessible-over-https) at line 8 of `main.bicep` for `dev.bicepparam`.
A second file containing just `using '../main.bicep'` keeps the default and passes that rule.

```csharp
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Azure.Templates.Analyzer.BicepProcessor;
using Microsoft.Azure.Templates.Analyzer.Core;
using Microsoft.Azure.Templates.Analyzer.Types;

var analyzer = TemplateAnalyzer.Create(includeNonSecurityRules: false, includePowerShellRules: false);
var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
var associatedTemplates = new HashSet<string>(comparer);

foreach (string file in Directory.EnumerateFiles("settings", "*.bicepparam"))
{
    var scenario = BicepTemplateProcessor.ConvertBicepParamToJson(file);
    associatedTemplates.Add(scenario.TemplatePath);
    if (scenario.ParametersJson is null)
    {
        Console.Error.WriteLine($"{file}: {string.Join(", ", scenario.DiagnosticCodes)}");
        continue;
    }

    // AnalyzeTemplate reads Bicep templates from disk.
    ReportFailures(file, analyzer.AnalyzeTemplate(string.Empty, scenario.TemplatePath, scenario.ParametersJson));
}

// Only scan a template on its own if no parameter file selected it.
var bicepFiles = Directory.EnumerateFiles(".", "*.bicep").Select(Path.GetFullPath);
foreach (string path in bicepFiles.Except(associatedTemplates, comparer))
{
    ReportFailures(path, analyzer.AnalyzeTemplate(string.Empty, path));
}

static void ReportFailures(string input, IEnumerable<IEvaluation> evaluations)
{
    foreach (var evaluation in evaluations.Where(e => !e.Passed))
    {
        foreach (var result in evaluation.GetFailedResults())
        {
            var location = result.SourceLocation;
            Console.WriteLine($"{input}: {evaluation.RuleId} at {location.FilePath}:{location.LineNumber}");
        }
    }
}
```

## Handle compilation failures and deployment inputs

**Record the template path before checking for failure.** If the assignments are invalid, `TemplatePath` is still available
but `ParametersJson` is `null`. Passing `null` to `AnalyzeTemplate` would analyze defaults and placeholders instead of the
requested deployment. Skip that file and exclude its template from any scan without parameters.

* A missing parameter file throws `FileNotFoundException`. If `using` doesn't identify an existing local `.bicep` file, the method throws `InvalidOperationException`.
* `DiagnosticCodes` is empty on success. Failures return codes rather than compiler messages, which can include parameter values. Don't log `ParametersJson`.
* `readEnvironmentVariable` fails with `EnvironmentVariableUnavailable`, even with a fallback. The compiler doesn't substitute values from the scanner's environment.
* `az.getSecret` emits a Key Vault `reference` and `externalInput` emits an `expression` linked to `externalInputDefinitions`. Neither supplies a `value` for the analyzer to use.
* Module restore is enabled by default. `restoreModules: false` skips registry module restore during parameter compilation; required modules must already be cached.
* Files loaded by the parameter file (for example, with `loadJsonContent`) are read on each compilation. Only compile trusted files when the compiler can access sensitive local data.

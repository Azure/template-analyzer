# Value origins in ARM and Bicep findings

Template Analyzer compiles Bicep to ARM JSON, processes parameters, variables and functions, then evaluates rules against the processed template.
Without a parameters file, it generates placeholders for parameters that have no default value (for example, `true` for a boolean).
Deployment functions also use placeholder data (for example, `resourceGroup().location` is `westus2`).
These values let the analyzer run, but a failure that depends on them might not occur in a real deployment.

## Reporting failures supported by the source

For failed JSON rules, `Result.ValueOrigin` describes both the value at the reported location and the other inputs needed to establish the failure.
Applications using `Azure.Templates.Analyzer.Core` can choose to report `Literal` and `ResolvedExpression` and skip the rest.
The metadata does not change whether a rule passes or what the CLI reports.

| `ValueOrigin` | Meaning | Example (`properties.enabled`) |
| --- | --- | --- |
| `Literal` | The failure follows from literals or a property the template doesn't define. | `"enabled": true`, or no `enabled` property in a fully processed template |
| `ResolvedExpression` | The failure requires an expression, and its inputs are known. | `"enabled": "[parameters('enabledByDefault')]"` with a default or supplied value |
| `UnresolvedExpression` | A required input is unknown or can't be traced to the template. | `"enabled": "[parameters('noDefaultValue')]"` without a supplied value |
| `NotDetermined` | The origin wasn't calculated or couldn't be determined. | A PowerShell rule result |

Check `evaluation.Passed` first. `GetFailedResults()` can return failed alternatives of a passing `anyOf`.
Those results have `ValueOrigin.NotDetermined` and should not be reported.

This console example takes the path to an ARM JSON or Bicep template and, optionally, the path to an ARM parameters JSON file.
`AnalyzeTemplate` reads Bicep from disk; for ARM JSON, pass the template contents as the first argument.

```csharp
using System;
using System.IO;
using Microsoft.Azure.Templates.Analyzer.Core;
using Microsoft.Azure.Templates.Analyzer.Types;

var analyzer = TemplateAnalyzer.Create(includeNonSecurityRules: false, includePowerShellRules: false);
string path = Path.GetFullPath(args[0]);
string template = path.EndsWith(".bicep", StringComparison.OrdinalIgnoreCase) ? string.Empty : File.ReadAllText(path);
var parameters = args.Length > 1 ? File.ReadAllText(args[1]) : null;

foreach (var evaluation in analyzer.AnalyzeTemplate(template, path, parameters))
{
    if (evaluation.Passed)
    {
        continue;
    }

    foreach (var result in evaluation.GetFailedResults())
    {
        if (result.ValueOrigin is ValueOrigin.Literal or ValueOrigin.ResolvedExpression)
        {
            Console.WriteLine($"{evaluation.RuleId}: {result.SourceLocation.FilePath}:{result.SourceLocation.LineNumber}");
        }
    }
}
```

`SourceLocation` still points to the original ARM or Bicep source. For lower-level analysis, `ValueOriginAnalyzer.GetValueOrigin`
accepts a token in the original template, a path in the processed template, or a `Result` with its associated paths.
These lookups consider whole values. Use `Result.ValueOrigin` for filtering because the rule engine also knows which operators ran.

### Rules that depend on other values

Template Analyzer uses the rule's evaluation tree to determine which inputs matter:

* `exists` checks whether a path is present, not what it contains. For example, a backend's declared `url` can contain an unknown name without hiding missing authentication.
  Likewise, comparing an explicit array to `[]` doesn't require knowing its elements. In `["http", "[parameters('protocol')]"]`, the literal `http` still violates an HTTPS-only rule.
* A resource type or `where` condition can determine whether a rule applies. A placeholder can also **exclude** an alternative that would pass with real inputs.
  A skipped branch contributes its condition when relevant, but never creates a finding.
* If a wildcard such as `items[*].enabled` finds no matches, the collection can still determine whether an alternative applies, including inside `where`.
  An empty array supplied by the caller rules out a match; an array of placeholders does not.
* An `allOf` fails if **one** applicable child fails. A known failure is enough, even if another child depends on a placeholder.
  The result for that other child is still unresolved.
* An `anyOf` fails only if **every** alternative fails or is known not to apply. The same logic applies recursively to nested groups.

For example, [TA-000028](./built-in-rules.md#ta-000028-sql-servers-with-auditing-to-storage-account-destination-should-be-configured-with-90-days-retention-or-higher)
checks SQL audit retention. The [Bicep example](../src/Analyzer.Core.UnitTests/templates/ResolvedSqlAuditing.bicep) passes this rule with its default retention of 90 days.
Run the console example again with an ARM parameters file containing `{ "parameters": { "days": { "value": 30 } } }`.
The literal `false` for `isAzureMonitorTargetEnabled` rules out the monitoring alternative.
The analyzer can therefore report the retention failures even though `storageEndpoint` depends on the deployment.

Use `ValueOrigin` for filtering. `ConditionJsonPaths` and `AlternativeJsonPaths` are diagnostic views of the processed JSON paths.
The first lists required inputs; the second groups other failures where one known failure per group is sufficient.
The analyzer enumerates sibling paths on demand rather than copying them for every wildcard match.

### What is known

Template Analyzer doesn't evaluate expressions again to find the origin. It follows the parameters and variables that an expression uses.

* Every parameter must have a known default or a supplied value. `allowedValues` alone doesn't make a parameter known, even when the analyzer uses the first allowed value as a placeholder.
* Secure parameters (`securestring`, `secureObject`) and secure members of typed objects or arrays are never known, even with a default or supplied value.
  The analyzer follows type aliases when selecting a member. An ordinary sibling can still be known. Reading a whole object that contains a secure member, or selecting a member whose security can't be determined, is unresolved.
* A reference to a secret (for example, from Azure Key Vault) or an external input doesn't supply a known value and takes precedence over a default.
* Variables are known if the expressions in them are known. A variable that depends on itself is not known.
  A variable is checked as a whole: an expression that uses a property of a variable depends on all of the values in the variable.
* Only deterministic functions of the [ARM expression library](https://learn.microsoft.com/azure/azure-resource-manager/templates/template-functions) are known (`concat`, `if`, `objectKeys`, `union`, `map`, ...), including lambdas over known values.
  Functions that depend on the deployment (`resourceGroup`, `subscription`, `reference`, `resourceId`, `list*`, ...), nondeterministic functions (`utcNow`, `newGuid`),
  `copyIndex` and user-defined functions are not known.
* An expression that Template Analyzer could not evaluate when processing the template is not resolved.
* Items and properties below a value that comes from an expression (for example, `allowedOrigins[0]` when `allowedOrigins` is `"[parameters('origins')]"`) have the origin of the expression.
* A property that the template doesn't define is a `Literal` after [full processing](#when-the-template-cant-be-fully-processed).
  If a computed key on the containing object is unresolved, it could have supplied the missing property, so the absence is `UnresolvedExpression`.
  A value in the processed template that can't be traced to the original (for example, a resource created by a loop in a template with symbolic names) is `UnresolvedExpression`.
* Properties created by `copy` have the origin of the copy definition (its name, count and input). Loops that use `copyIndex` are `UnresolvedExpression`.
* Values that Bicep loads from files at compile time (for example, with `loadJsonContent`) are literals of the compiled template.

### When the template can't be fully processed

Expression processing can stop early if a parameters file omits a required input, or if an expression reads a property that a placeholder doesn't have.
Template Analyzer logs a warning, sets `TemplateContext.IsPartiallyProcessed` and analyzes the template as it was left.
Copies and child resources may not have been expanded.

In that case, an apparently missing property is `UnresolvedExpression`: the unprocessed part of the template might define it.
Literals written in the template are still `Literal`, but another resource or alternative could satisfy the rule.
For example, a website configuration defined as a separate resource might not have been attached to its parent.

### What isn't covered

* Nested templates (including Bicep modules) have their own scope. Expressions in them are always `UnresolvedExpression`; literals are `Literal`.
  To resolve expressions in a module, analyze it as a template with its own parameters file.
* Whether a resource is deployed (its `condition`) and how many copies of it are deployed (`copy.count`) are not part of the origin.
  For example, a resource with `"condition": "[parameters('deploy')]"` can have a known failing property even if `deploy` has no default value.
* A resource that the processor couldn't link to its parent (for example, because of placeholders in names or dependencies)
  has no matching scope in the rule tree. The analyzer can't tell whether that resource would satisfy an alternative.
* In language version 2 templates with symbolic names, Template Analyzer can't map child resources or resources created by loops to the original template.
  Their results are `UnresolvedExpression`, and their source location may not be precise. Parameters of a user-defined type without a default value
  don't get a placeholder, so processing may stop unless a parameters file supplies them.
* Two results that differ only in `ValueOrigin`, `ConditionJsonPaths` or `AlternativeJsonPaths` are equal. This metadata doesn't affect result equality.

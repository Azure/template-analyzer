# Test Project for Built-in Rules
This project is designed for quickly adding tests to verify the correctness of built-in rules.  When new rules are added, tests should be added here to make sure the rule is written correctly and help protect against incorrect changes to the rule.

## Test Setup
A test (or tests) for a given rule consists of 3 parts (each part is described in more detail below):
1. A new directory, named after the ID of the rule it will test.
2. Inside the new directory, a new JSON configuration describing the test(s), which also must be named after the ID of the rule it will test.
3. Inside the new directory, one or more test templates to analyze. These templates will be analyzed as part of the test, and the results are compared with the test configuration to assert correctness of the rule.

### 1 & 2: Test Directory & JSON Configuration
To create a set of tests for a rule, a new directory and JSON configuration file are created.  **The name of the directory and file must be the same as the `id` property of the JSON rule**, with ".json" as the file extension of the JSON configuration.

For example, to write tests for rule ID *TA-000001*, a test configuration file must be located at *TA-000001/TA-000001.json* within the *Tests* directory.

The JSON test configuration has the following schema:
``` js
[
    {
        "Template": "Name of template file analyzed.", // Template must be within the same directory as the test configuration file.
        "ReportedFailures": [ // One entry per failed result, or [] if no failures are expected.
            {
                "LineNumber": 3, // Line number of expected reported failure
                "ValueOrigin": "ResolvedExpression", // Optional; defaults to Literal.
                "Description": "(Optional) Description of what's being tested for this expected failure."
            }
        // Any other "made up" properties can be added as well, as the test author deems appropriate; for example, providing context on why some resources are expected to pass analysis.
        ]
    },
    ... // More tests can be defined if multiple templates should be analyzed - one test block for each template
]
```

Although `Template`, `ReportedFailures`, and `LineNumber` are required properties, the test config is not limited to having only these properties.  If test authors choose, other properties can be created simply by adding them in the JSON file.  This can be helpful for giving additional context, for example to explain why certain resources in a test template do not fail (for testing that the rule does not generate false-positives).

The runner analyzes each template without supplied parameters and compares `(LineNumber, ValueOrigin)` pairs in any order. Repeat a pair when multiple checks fail on the same line. Include unresolved results, too: the runner checks the original findings before any filtering.

Use `Literal` for failures established by the template alone, `ResolvedExpression` for ones that require known expressions, and `UnresolvedExpression` when a required input is unknown. For example, [TA-000028](./Tests/TA-000028/TA-000028.json) distinguishes deployment-dependent storage endpoints from independently known retention failures. See [value origins](../../docs/resolved-values.md) for how conditions and alternatives affect a result.

### 3: Test Templates
Register every `.json` and `.bicep` template in the rule directory. The runner reports a missing file or an unregistered template as a failing test. The rule's own configuration file is excluded.

For example, if a configuration file *TA-000001/TA-000001.json* sets the value of `Template` to "InsecureTemplate.json", there is expected to be a template file at path *TA-000001/InsecureTemplate.json*.

The template can define anything needed to test the rule, but it must be a valid ARM or Bicep template.

## Test Execution
If running tests in Visual Studio Code, these tests will execute as part of running the 'test' task. They also run as part of `dotnet test`. To run just this project from `src`, use `dotnet test Analyzer.Core.BuiltInRuleTests\Analyzer.Core.BuiltInRuleTests.csproj`.
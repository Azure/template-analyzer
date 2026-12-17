// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

namespace Microsoft.Azure.Templates.Analyzer.Types
{
    /// <summary>
    /// Describes where the value evaluated by a rule comes from in the original template, and if it can be trusted
    /// to reflect a real deployment.
    /// </summary>
    /// <remarks>
    /// A failed result can be trusted when its origin is <see cref="Literal"/> or <see cref="ResolvedExpression"/>.
    /// The members are ordered by how little trust they deserve, which is used to combine the origins of the values a result depends on.
    /// </remarks>
    public enum ValueOrigin
    {
        /// <summary>
        /// The origin of the value was not determined. For example, the result is not tied to a value
        /// in the template (like the results of the PowerShell rules), it is not a failure (its evaluation passed), or the origin could not be computed.
        /// Do not trust it more than a value that depends on an input that is not known.
        /// </summary>
        NotDetermined = 0,

        /// <summary>
        /// The value is written directly in the template, or it is not set by the template at all
        /// (for example, a required property that is missing), and no expression could set it.
        /// If the processing of the template stopped because of an error (see <see cref="TemplateContext.IsPartiallyProcessed"/>),
        /// the properties that the template does not define are <see cref="UnresolvedExpression"/>, as the copies and child resources that could define them may not have been expanded.
        /// </summary>
        Literal = 1,

        /// <summary>
        /// The value is produced by template expressions whose inputs are all known from the template source:
        /// literals, parameter default values, values supplied for parameters, variables and deterministic functions.
        /// </summary>
        ResolvedExpression = 2,

        /// <summary>
        /// The value is produced by a template expression that depends on at least one input
        /// that is not known when analyzing the template, so the value evaluated by the rule may not reflect a real deployment.
        /// For example: a parameter without a default or supplied value (a placeholder is generated for it),
        /// a secure parameter, a function that depends on the deployment (like <c>resourceGroup()</c> or <c>reference()</c>),
        /// an expression inside a nested template, which has a scope of its own, or an expression that could not be evaluated.
        /// This is also the origin of the values that can't be traced to the original template,
        /// like the ones created by the loops of a template that uses symbolic names, or by loops that use <c>copyIndex()</c>.
        /// </summary>
        UnresolvedExpression = 3,
    }
}

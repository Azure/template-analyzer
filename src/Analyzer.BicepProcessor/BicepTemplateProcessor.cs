// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using Bicep.Core;
using Bicep.Core.Analyzers.Interfaces;
using Bicep.Core.Analyzers.Linter;
using Bicep.Core.Configuration;
using Bicep.Core.Diagnostics;
using Bicep.Core.Emit;
using Bicep.Core.Extensions;
using Bicep.Core.Features;
using Bicep.Core.FileSystem;
using Bicep.Core.Navigation;
using Bicep.Core.Registry;
using Bicep.Core.Registry.Auth;
using Bicep.Core.Registry.Catalog;
using Bicep.Core.Registry.Catalog.Implementation.PublicRegistries;
using Bicep.Core.Semantics;
using Bicep.Core.Semantics.Namespaces;
using Bicep.Core.SourceGraph;
using Bicep.Core.Syntax;
using Bicep.Core.Text;
using Bicep.Core.TypeSystem.Providers;
using Bicep.Core.Utils;
using Bicep.IO.Abstraction;
using Bicep.IO.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using BicepEnvironment = Bicep.Core.Utils.Environment;
using IOFileSystem = System.IO.Abstractions.FileSystem;
using SysEnvironment = System.Environment;

namespace Microsoft.Azure.Templates.Analyzer.BicepProcessor
{
    /// <summary>
    /// Contains functionality to process Bicep templates.
    /// </summary>
    public static class BicepTemplateProcessor
    {
        /// <summary>
        /// DI Helper from Bicep.Cli.Helpers.ServiceCollectionExtensions
        /// </summary>
        /// <param name="services"></param>
        /// <returns></returns>
        public static IServiceCollection AddBicepCore(this IServiceCollection services) => services
            .AddSingleton<HttpClient>()
            .AddSingleton<INamespaceProvider, NamespaceProvider>()
            .AddSingleton<IResourceTypeProviderFactory, ResourceTypeProviderFactory>()
            .AddSingleton<IContainerRegistryClientFactory, ContainerRegistryClientFactory>()
            .AddSingleton<IPublicModuleMetadataProvider, PublicModuleMetadataProvider>()
            .AddSingleton<IPublicModuleIndexHttpClient, PublicModuleMetadataHttpClient>()
            .AddSingleton<ITemplateSpecRepositoryFactory, TemplateSpecRepositoryFactory>()
            .AddSingleton<IModuleDispatcher, ModuleDispatcher>()
            .AddSingleton<IArtifactRegistryProvider, DefaultArtifactRegistryProvider>()
            .AddSingleton<ITokenCredentialFactory, TokenCredentialFactory>()
            .AddSingleton<IFileResolver, FileResolver>()
            .AddSingleton<IFileExplorer, FileSystemFileExplorer>()
            .AddSingleton<IAuxiliaryFileCache, AuxiliaryFileCache>()
            .AddSingleton<IEnvironment, BicepEnvironment>()
            .AddSingleton<IFileSystem, IOFileSystem>()
            .AddSingleton<ISourceFileFactory, SourceFileFactory>()
            .AddSingleton<IConfigurationManager, ConfigurationManager>()
            .AddSingleton<IBicepAnalyzer, LinterAnalyzer>()
            .AddSingleton<IFeatureProviderFactory, FeatureProviderFactory>()
            .AddSingleton<FeatureProviderFactory>() // needed for below
            .AddSingleton<IFeatureProviderFactory, SourceMapFeatureProviderFactory>() // enable source mapping
            .AddSingleton<ILinterRulesProvider, LinterRulesProvider>()
            .AddSingleton<BicepCompiler>();

        private static readonly Regex IsModuleRegistryPathRegex = new("^br(:[\\w.]+\\/|\\/public:)", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // The compiler holds the source file factory, which holds the auxiliary file cache.
        // Scope all three to one compilation without rebuilding the registry and resource type providers.
        private static readonly ServiceProvider TemplateServices = new ServiceCollection()
            .AddBicepCore()
            .AddScoped<IAuxiliaryFileCache, AuxiliaryFileCache>()
            .AddScoped<ISourceFileFactory, SourceFileFactory>()
            .AddScoped<BicepCompiler>()
            .BuildServiceProvider();

        /// <summary>
        /// Converts Bicep template into JSON template and returns it as a string and its source map
        /// </summary>
        /// <param name="bicepPath">The Bicep template file path.</param>
        /// <returns>The compiled template as a <c>JSON</c> string and its source map.</returns>
        /// <remarks>Files loaded by the template (for example, with <c>loadJsonContent</c>) are read on each compilation.</remarks>
#pragma warning disable VSTHRD002 // Avoid problematic synchronous waits
        public static (string, BicepMetadata) ConvertBicepToJson(string bicepPath)
        {
            using var scope = TemplateServices.CreateScope();
            var compiler = scope.ServiceProvider.GetRequiredService<BicepCompiler>();
            using var stringWriter = new StringWriter();
            var compilation = compiler.CreateCompilation(new Uri(bicepPath)).Result;
            var emitter = new TemplateEmitter(compilation.GetEntrypointSemanticModel());
            var emitResult = emitter.Emit(stringWriter);

            if (emitResult.Status == EmitStatus.Failed)
            {
                var bicepIssues = emitResult.Diagnostics
                    .Where(diag => diag.Level == DiagnosticLevel.Error)
                    .Select(diag => diag.Message);
                throw new Exception($"Bicep issues found:{SysEnvironment.NewLine}{string.Join(SysEnvironment.NewLine, bicepIssues)}");
            }

            string entryPointDirectory = Path.GetDirectoryName(compilation.SourceFileGrouping.EntryPoint.Uri.AbsolutePath);

            bool IsResolvedLocalModuleReference(KeyValuePair<IArtifactReferenceSyntax, ArtifactResolutionInfo> artifact) =>
                // Only include local module references (not modules imported from public/private registries, i.e. those that match IsModuleRegistryPathRegex),
                // as it is more useful for user to see line number of the module declaration itself,
                // rather than the line number in the module (as the user does not control the template in the registry directly).
                artifact.Key is ModuleDeclarationSyntax moduleDeclaration &&
                moduleDeclaration.Path is StringSyntax moduleDeclarationPath &&
                !moduleDeclarationPath.SegmentValues.Any(IsModuleRegistryPathRegex.IsMatch) &&
                artifact.Value.Result.IsSuccess();

            // Create SourceFileModuleInfo collection by gathering all needed module info from SourceFileGrouping metadata.
            // Group by the source file path to allow for easy construction of SourceFileModuleInfo.
            var moduleInfo = compilation.SourceFileGrouping.ArtifactLookup
                .Where(IsResolvedLocalModuleReference)
                .GroupBy(artifact => artifact.Value.ReferencingFile)
                .Select(grouping =>
                {
                    var bicepSourceFile = grouping.Key;
                    var pathRelativeToEntryPoint = Path.GetRelativePath(
                        Path.GetDirectoryName(compilation.SourceFileGrouping.EntryPoint.Uri.AbsolutePath), bicepSourceFile.Uri.AbsolutePath);

                    // Use the grouping value (KeyValuePair<IArtifactReferenceSyntax,ArtifactResolutionInfo>) to create
                    // a dictionary of module line numbers to file paths.
                    // This represents the modules in the source file, and where (what lines) they are referenced.
                    var modules = grouping.Select(artifactRefAndUriResult =>
                    {
                        var module = artifactRefAndUriResult.Key as ModuleDeclarationSyntax;
                        var moduleLine = TextCoordinateConverter.GetPosition(bicepSourceFile.LineStarts, module.Span.Position).line;
                        var modulePath = new FileInfo(artifactRefAndUriResult.Value.Result.Unwrap().Uri).FullName; // converts path to current platform

                        // Use relative paths for bicep to match file paths used in bicep modules and source map
                        if (modulePath.EndsWith(".bicep"))
                        {
                            modulePath = Path.GetRelativePath(entryPointDirectory, modulePath);
                        }

                        return new { moduleLine, modulePath };
                    })
                    .ToDictionary(c => c.moduleLine, c => c.modulePath);

                    return new SourceFileModuleInfo(pathRelativeToEntryPoint, modules);
                })
                .ToArray();

            var bicepMetadata = new BicepMetadata()
            {
                ModuleInfo = moduleInfo,
                SourceMap = emitResult.SourceMap
            };

            return (stringWriter.ToString(), bicepMetadata);
        }
#pragma warning restore VSTHRD002 // Avoid problematic synchronous waits

        /// <summary>
        /// Converts a Bicep parameters file into a <c>JSON</c> parameters file, and finds the Bicep template it is for.
        /// </summary>
        /// <param name="bicepParamPath">The Bicep parameters (<c>.bicepparam</c>) file path.</param>
        /// <param name="restoreModules">
        /// <c>true</c> to restore the modules of the template from registries, like <see cref="ConvertBicepToJson(string)"/> does;
        /// <c>false</c> to skip module restore, in which case registry modules must already be cached.
        /// </param>
        /// <returns>
        /// The local template selected by <c>using</c> and either the JSON parameters or diagnostic codes.
        /// A failed compilation still identifies the template, so callers can skip that scenario instead of scanning defaults.
        /// </returns>
        /// <remarks>
        /// The values are those assigned in the file, so they do not include the default values of the template.
        /// Environment variables are not available, so a parameters file that uses <c>readEnvironmentVariable</c> can't be converted.
        /// Files that are loaded by the parameters file (for example, with <c>loadJsonContent</c>) are read each time it is converted.
        /// A parameter assigned a reference to a secret (like <c>getSecret</c>) has a reference instead of a value in the result.
        /// </remarks>
        /// <exception cref="ArgumentException"><paramref name="bicepParamPath"/> is null or empty.</exception>
        /// <exception cref="FileNotFoundException">The parameters file does not exist.</exception>
        /// <exception cref="InvalidOperationException">
        /// The file doesn't declare an existing local Bicep template with <c>using</c>.
        /// </exception>
        public static BicepParameterCompilation ConvertBicepParamToJson(string bicepParamPath, bool restoreModules = true)
        {
            if (string.IsNullOrWhiteSpace(bicepParamPath))
            {
                throw new ArgumentException("The path of the parameters file is required.", nameof(bicepParamPath));
            }

            string fullPath = Path.GetFullPath(bicepParamPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("The Bicep parameters file does not exist.", fullPath);
            }

            // Each compilation needs a fresh auxiliary file cache and must not use the scanner's environment.
            var environment = new SourceAnalysisEnvironment();
            using var services = new ServiceCollection()
                .AddBicepCore()
                .AddSingleton<IEnvironment>(environment)
                .BuildServiceProvider();
            var compiler = services.GetRequiredService<BicepCompiler>();
            var parametersFileUri = new Uri(fullPath);

#pragma warning disable VSTHRD002 // Avoid problematic synchronous waits
            var compilation = restoreModules
                ? compiler.CreateCompilation(parametersFileUri).Result
                : compiler.CreateCompilationWithoutRestore(parametersFileUri);
#pragma warning restore VSTHRD002 // Avoid problematic synchronous waits

            var model = compilation.GetEntrypointSemanticModel();

            if (!model.Root.TryGetBicepFileSemanticModelViaUsing().IsSuccess(out var referencedModel) ||
                referencedModel is not SemanticModel templateModel ||
                !templateModel.SourceFile.Uri.IsFile ||
                !templateModel.SourceFile.Uri.LocalPath.EndsWith(".bicep", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The parameters file must use a local Bicep template that exists, with the 'using' declaration.");
            }

            string templatePath = Path.GetFullPath(templateModel.SourceFile.Uri.LocalPath);
            using var stringWriter = new StringWriter();
            var emitResult = new ParametersEmitter(model).Emit(stringWriter);

            // Even a fallback in readEnvironmentVariable would depend on the machine doing the scan.
            if (environment.VariableRequested)
            {
                return new BicepParameterCompilation(templatePath, null, ["EnvironmentVariableUnavailable"]);
            }

            if (emitResult.Status != EmitStatus.Succeeded)
            {
                // Diagnostic messages can include parameter values.
                var errors = emitResult.Diagnostics
                    .Where(diagnostic => diagnostic.Level == DiagnosticLevel.Error)
                    .Select(diagnostic => diagnostic.Code)
                    .Distinct()
                    .ToArray();
                return new BicepParameterCompilation(templatePath, null, errors);
            }

            return new BicepParameterCompilation(templatePath, stringWriter.ToString(), []);
        }

        /// <summary>
        /// An environment without environment variables.
        /// </summary>
        private sealed class SourceAnalysisEnvironment : IEnvironment
        {
            public string CurrentDirectory => SysEnvironment.CurrentDirectory;

            public bool VariableRequested { get; private set; }

            public string GetVariable(string variable)
            {
                VariableRequested = true;
                return null;
            }

            public IEnumerable<string> GetVariableNames() => [];
        }
    }
}

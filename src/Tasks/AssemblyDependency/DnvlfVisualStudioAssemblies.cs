// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using Microsoft.Build.Shared;

#nullable enable

namespace Microsoft.Build.Tasks
{
    /// <summary>
    /// dnvlf: the assemblies Visual Studio 2022 supplies to builds on Windows through the folders its
    /// AssemblyFolders.config lists: Common7\IDE\PublicAssemblies and Common7\IDE\ReferenceAssemblies\v2.0, v4.0
    /// and v4.5. A Windows build with Visual Studio resolves a dependency with one of these identities from those
    /// folders and copies it to the output. Off Windows the folders do not exist, so ResolveAssemblyReference warns
    /// instead of leaving the dependency out silently.
    /// </summary>
    internal static class DnvlfVisualStudioAssemblies
    {
        /// <summary>Code of the warning for a dependency that Visual Studio supplies on Windows and that was not found.</summary>
        internal const string NotFoundWarningCode = "DNVLF0002";

        /// <summary>Start of the search path that reads an AssemblyFolders.config file: {AssemblyFoldersFromConfig:FILE,VERSION}.</summary>
        private const string AssemblyFoldersFromConfigPrefix = "{AssemblyFoldersFromConfig:";

        /// <summary>
        /// Name and version of each assembly, as "Name, Version=a.b.c.d", read from the folders of Visual Studio 2022
        /// Community 17.14.
        /// </summary>
        private static readonly HashSet<string> Identities = new(StringComparer.OrdinalIgnoreCase)
        {
            "ADODB, Version=7.0.3300.0",
            "Axe.Windows.Actions, Version=2.4.2.0",
            "Axe.Windows.Automation, Version=2.4.2.0",
            "Axe.Windows.Core, Version=2.4.2.0",
            "Axe.Windows.Desktop, Version=2.4.2.0",
            "Axe.Windows.RuleSelection, Version=2.4.2.0",
            "Axe.Windows.Rules, Version=2.4.2.0",
            "Axe.Windows.SystemAbstractions, Version=2.4.2.0",
            "Axe.Windows.Telemetry, Version=2.4.2.0",
            "Axe.Windows.Win32, Version=2.4.2.0",
            "CppCodeProvider, Version=10.0.0.0",
            "envdte100, Version=17.0.0.0",
            "envdte80, Version=17.0.0.0",
            "envdte90a, Version=17.0.0.0",
            "envdte90, Version=17.0.0.0",
            "envdte, Version=17.0.0.0",
            "Extensibility, Version=7.0.3300.0",
            "Microsoft.AspNet.Scaffolding.12.0, Version=17.0.0.0",
            "Microsoft.AspNet.Scaffolding.EntityFramework.12.0, Version=17.0.0.0",
            "Microsoft.Bcl.AsyncInterfaces, Version=10.0.0.8",
            "Microsoft.Bcl.HashCode, Version=1.0.0.0",
            "Microsoft.Data.Entity.Design.Extensibility, Version=16.0.0.0",
            "Microsoft.ExtendedReflection.Reasoning, Version=17.0.0.0",
            "Microsoft.ExtendedReflection, Version=17.0.0.0",
            "Microsoft.Extensions.Configuration.Abstractions, Version=10.0.0.8",
            "Microsoft.Extensions.Configuration.Binder, Version=10.0.0.8",
            "Microsoft.Extensions.Configuration, Version=10.0.0.8",
            "Microsoft.Extensions.DependencyInjection.Abstractions, Version=10.0.0.8",
            "Microsoft.Extensions.DependencyInjection, Version=10.0.0.8",
            "Microsoft.Extensions.DependencyModel, Version=10.0.0.8",
            "Microsoft.Extensions.Diagnostics.Abstractions, Version=10.0.0.8",
            "Microsoft.Extensions.FileProviders.Abstractions, Version=10.0.0.8",
            "Microsoft.Extensions.FileSystemGlobbing, Version=10.0.0.8",
            "Microsoft.Extensions.Logging.Abstractions, Version=10.0.0.8",
            "Microsoft.Extensions.Logging.Configuration, Version=10.0.0.8",
            "Microsoft.Extensions.Logging, Version=10.0.0.8",
            "Microsoft.Extensions.ObjectPool, Version=10.0.8.0",
            "Microsoft.Extensions.Options.ConfigurationExtensions, Version=10.0.0.8",
            "Microsoft.Extensions.Options, Version=10.0.0.8",
            "Microsoft.Extensions.Primitives, Version=10.0.0.8",
            "Microsoft.IO.Redist, Version=6.1.0.0",
            "Microsoft.mshtml, Version=7.0.3300.0",
            "Microsoft.MSXML, Version=17.0.0.0",
            "Microsoft.Pex.Framework, Version=17.0.0.0",
            "Microsoft.StdFormat, Version=7.0.3300.0",
            "Microsoft.TeamFoundation.TestManagement.Client, Version=16.0.0.0",
            "Microsoft.TeamFoundation.TestManagement.Common, Version=16.0.0.0",
            "Microsoft.VisualC.VSCodeParser, Version=17.0.0.0",
            "Microsoft.VisualC.VSCodeProvider, Version=17.0.0.0",
            "Microsoft.VisualStudio.ApplicationInsights.Interfaces, Version=17.0.0.0",
            "Microsoft.VisualStudio.CommandBars, Version=17.0.0.0",
            "Microsoft.VisualStudio.Data.Core, Version=9.0.0.0",
            "Microsoft.VisualStudio.DataDesign.DataSetDesigner, Version=17.0.0.0",
            "Microsoft.VisualStudio.Data.Framework, Version=17.0.0.0",
            "Microsoft.VisualStudio.Data.Services, Version=9.0.0.0",
            "Microsoft.VisualStudio.Debugger.Interop.10.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.Interop.11.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.Interop.12.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.Interop.14.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.Interop.15.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.Interop.16.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.Interop.17.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.InteropA, Version=17.0.0.0",
            "Microsoft.VisualStudio.Debugger.Parallel.MultiValueVisualizers, Version=17.0.0.0",
            "Microsoft.VisualStudio.DebuggerVisualizers, Version=17.0.0.0",
            "Microsoft.VisualStudio.DesignTools.Extensibility, Version=17.0.0.0",
            "Microsoft.VisualStudio.DesignTools.Interaction, Version=17.0.0.0",
            "Microsoft.VisualStudio.GraphModel, Version=17.0.0.0",
            "Microsoft.VisualStudio.Imaging.Interop.14.0.DesignTime, Version=14.0.0.0",
            "Microsoft.VisualStudio.Interop, Version=17.0.0.0",
            "Microsoft.VisualStudio.ManagedInterfaces.9.0, Version=9.0.0.0",
            "Microsoft.VisualStudio.ManagedInterfaces, Version=8.0.0.0",
            "Microsoft.VisualStudio.ManagedInterfaces.WCF, Version=9.0.0.0",
            "Microsoft.VisualStudio.Modeling.Sdk.Integration.Shell, Version=17.0.0.0",
            "Microsoft.VisualStudio.Modeling.Sdk.Integration, Version=17.0.0.0",
            "Microsoft.VisualStudio.OLE.Interop, Version=17.0.0.0",
            "Microsoft.VisualStudio.PerformanceTools.Automation, Version=17.0.0.0",
            "Microsoft.VisualStudio.ProjectAggregator, Version=8.0.0.0",
            "Microsoft.VisualStudio.QualityTools.Common, Version=17.0.0.0",
            "Microsoft.VisualStudio.QualityTools.ExecutionCommon, Version=17.0.0.0",
            "Microsoft.VisualStudio.QualityTools.UnitTestFramework, Version=10.0.0.0",
            "Microsoft.VisualStudio.QualityTools.UnitTestFramework, Version=10.1.0.0",
            "Microsoft.VisualStudio.QualityTools.Vsip, Version=17.0.0.0",
            "Microsoft.VisualStudio.RpcContracts, Version=17.14.20.0",
            "Microsoft.VisualStudio.Shell.15.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Design, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Framework, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Immutable.10.0, Version=15.0.0.0",
            "Microsoft.VisualStudio.Shell.Immutable.11.0, Version=15.0.0.0",
            "Microsoft.VisualStudio.Shell.Immutable.12.0, Version=15.0.0.0",
            "Microsoft.VisualStudio.Shell.Immutable.14.0, Version=15.0.0.0",
            "Microsoft.VisualStudio.Shell.Interop.10.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Interop.11.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Interop.12.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Interop.8.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Interop.9.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.Shell.Interop, Version=17.0.0.0",
            "Microsoft.VisualStudio.TaskRunnerExplorer.14.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.TemplateWizardInterface, Version=17.0.0.0",
            "Microsoft.VisualStudio.TestTools.UITest.Extension, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextManager.Interop.10.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextManager.Interop.11.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextManager.Interop.12.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextManager.Interop.8.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextManager.Interop.9.0, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextManager.Interop, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextTemplating.Core, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextTemplating.Interfaces.10.0, Version=10.0.0.0",
            "Microsoft.VisualStudio.TextTemplating.Interfaces.11.0, Version=11.0.0.0",
            "Microsoft.VisualStudio.TextTemplating.Interfaces.Core, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextTemplating.Modeling, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextTemplating, Version=17.0.0.0",
            "Microsoft.VisualStudio.TextTemplating.VSHost, Version=17.0.0.0",
            "Microsoft.VisualStudio.VCCodeModel, Version=17.0.0.0",
            "Microsoft.VisualStudio.VC.Interfaces, Version=17.0.0.0",
            "Microsoft.VisualStudio.VCProjectEngine, Version=17.0.0.0",
            "Microsoft.VisualStudio.VCProject, Version=17.0.0.0",
            "Microsoft.VisualStudio.VSHelp80, Version=17.0.0.0",
            "Microsoft.VisualStudio.VSHelp, Version=17.0.0.0",
            "Microsoft.VisualStudio.WCFReference.Interop, Version=17.0.0.0",
            "Microsoft.VisualStudio.Web.BrowserLink.12.0, Version=17.0.0.0",
            "Microsoft.Win32.Registry, Version=5.0.0.0",
            "Microsoft.Windows.Design.Extensibility, Version=4.3.1.0",
            "Microsoft.Windows.Design.Interaction, Version=4.3.1.0",
            "MSDATASRC, Version=7.0.3300.0",
            "OpenMcdf, Version=2.2.1.12",
            "Polly.Extensions.Http, Version=3.0.0.0",
            "Polly, Version=7.0.0.0",
            "stdole, Version=17.0.0.0",
            "System.Buffers, Version=4.0.5.0",
            "System.Collections.Immutable, Version=10.0.0.8",
            "System.Composition.AttributedModel, Version=10.0.0.8",
            "System.Composition.Convention, Version=10.0.0.8",
            "System.Composition.Hosting, Version=10.0.0.8",
            "System.Composition.Runtime, Version=10.0.0.8",
            "System.Composition.TypedParts, Version=10.0.0.8",
            "System.Diagnostics.DiagnosticSource, Version=10.0.0.8",
            "System.Drawing.Common, Version=10.0.0.0",
            "System.IO.Pipelines, Version=10.0.0.8",
            "System.Memory, Version=4.0.5.0",
            "System.Net.Http.Formatting, Version=5.2.7.0",
            "System.Numerics.Vectors, Version=4.1.6.0",
            "System.Reflection.MetadataLoadContext, Version=10.0.0.8",
            "System.Reflection.Metadata, Version=10.0.0.8",
            "System.Reflection.TypeExtensions, Version=4.1.5.0",
            "System.Runtime.CompilerServices.Unsafe, Version=6.0.3.0",
            "System.Security.AccessControl, Version=6.0.0.1",
            "System.Security.Principal.Windows, Version=5.0.0.0",
            "System.Spatial, Version=5.8.4.0",
            "System.Text.Encoding.CodePages, Version=10.0.0.8",
            "System.Text.Encodings.Web, Version=10.0.0.8",
            "System.Text.Json, Version=10.0.0.8",
            "System.Threading.AccessControl, Version=10.0.0.8",
            "System.Threading.Channels, Version=10.0.0.8",
            "System.Threading.Tasks.Extensions, Version=4.2.4.0",
            "VSLangProj100, Version=17.0.0.0",
            "VSLangProj110, Version=17.0.0.0",
            "VSLangProj140, Version=17.0.0.0",
            "VSLangProj150, Version=17.0.0.0",
            "VSLangProj157, Version=17.0.0.0",
            "VSLangProj158, Version=17.0.0.0",
            "VSLangProj165, Version=17.0.0.0",
            "VSLangProj2, Version=17.0.0.0",
            "VSLangProj80, Version=17.0.0.0",
            "VSLangProj90, Version=17.0.0.0",
            "VSLangProj, Version=17.0.0.0",
            "VsWebSite.Interop100, Version=17.0.0.0",
            "VsWebSite.Interop90, Version=17.0.0.0",
            "VsWebSite.Interop, Version=17.0.0.0",
        };

        /// <summary>
        /// Whether Visual Studio supplies the assembly <paramref name="name"/> on Windows, with the same name and version.
        /// </summary>
        /// <param name="name">The name of the dependency.</param>
        /// <returns>True if Visual Studio's assembly folders hold the assembly.</returns>
        internal static bool IsSuppliedByVisualStudio(AssemblyNameExtension name) =>
            name.Version is not null && Identities.Contains($"{name.Name}, Version={name.Version}");

        /// <summary>
        /// The AssemblyFolders.config file that a search path of <paramref name="searchPaths"/> reads.
        /// </summary>
        /// <param name="searchPaths">The search paths of ResolveAssemblyReference.</param>
        /// <returns>The path of the file, or null when no search path reads one.</returns>
        internal static string? AssemblyFoldersConfigFile(string[] searchPaths)
        {
            foreach (string searchPath in searchPaths)
            {
                if (searchPath.StartsWith(AssemblyFoldersFromConfigPrefix, StringComparison.OrdinalIgnoreCase) && searchPath.EndsWith("}", StringComparison.Ordinal))
                {
                    string inner = searchPath.Substring(AssemblyFoldersFromConfigPrefix.Length, searchPath.Length - AssemblyFoldersFromConfigPrefix.Length - 1);
                    int comma = inner.LastIndexOf(',');
                    return comma > 0 ? inner.Substring(0, comma) : inner;
                }
            }

            return null;
        }
    }
}

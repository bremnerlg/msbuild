// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Build.Shared;
using Microsoft.Build.Tasks;
using Shouldly;
using Xunit;

#nullable enable

namespace Microsoft.Build.UnitTests
{
    /// <summary>
    /// dnvlf: tests of <see cref="DnvlfVisualStudioAssemblies"/>, which decides when ResolveAssemblyReference warns
    /// about a dependency that Visual Studio supplies on Windows.
    /// </summary>
    public sealed class DnvlfVisualStudioAssemblies_Tests
    {
        [Theory]
        [InlineData("Microsoft.mshtml, Version=7.0.3300.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
        [InlineData("microsoft.MSHTML, Version=7.0.3300.0")]
        [InlineData("stdole, Version=17.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a")]
        public void RecognisesAssembliesVisualStudioSupplies(string name)
        {
            DnvlfVisualStudioAssemblies.IsSuppliedByVisualStudio(new AssemblyNameExtension(name)).ShouldBeTrue();
        }

        [Theory]
        [InlineData("System.Memory, Version=4.0.1.1, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51")]
        [InlineData("Microsoft.mshtml, Version=7.0.3300.1")]
        [InlineData("Microsoft.mshtml")]
        [InlineData("DevExpress.Data.v22.1, Version=22.1.8.0")]
        public void IgnoresOtherNamesAndVersions(string name)
        {
            DnvlfVisualStudioAssemblies.IsSuppliedByVisualStudio(new AssemblyNameExtension(name)).ShouldBeFalse();
        }

        [Fact]
        public void FindsTheConfigFileOfTheSearchPaths()
        {
            string[] searchPaths =
            [
                "{CandidateAssemblyFiles}",
                "{HintPathFromItem}",
                "{AssemblyFoldersFromConfig:/opt/sdk/AssemblyFolders.config,v4.7.2}",
                "{RawFileName}",
            ];

            DnvlfVisualStudioAssemblies.AssemblyFoldersConfigFile(searchPaths).ShouldBe("/opt/sdk/AssemblyFolders.config");
        }

        [Fact]
        public void HasNoConfigFileWithoutItsSearchPath()
        {
            DnvlfVisualStudioAssemblies.AssemblyFoldersConfigFile(["{CandidateAssemblyFiles}", "{GAC}", "{RawFileName}"]).ShouldBeNull();
        }
    }
}

// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Build.Tasks;
using Shouldly;
using Xunit;

#nullable enable

namespace Microsoft.Build.UnitTests
{
    /// <summary>
    /// dnvlf: tests of <see cref="DnvlfCmdScript"/>, the /bin/sh translation of Exec commands written for cmd.exe.
    /// The translation tests run the translated script with /bin/sh in a temporary folder and check the files
    /// it leaves, so they test what the script does, not how it is spelled.
    /// </summary>
    public sealed class DnvlfCmdScript_Tests : IDisposable
    {
        /// <summary>Exit code of a script that stops at a cmd construct with no translation.</summary>
        private const int UnsupportedExitCode = 1;

        /// <summary>Exit code of xcopy when a source does not exist.</summary>
        private const int XcopyNotFoundExitCode = 4;

        /// <summary>Longest time a translated script may run, in milliseconds.</summary>
        private const int ScriptTimeoutMilliseconds = 30_000;

        /// <summary>Temporary folder each test runs its script in; deleted after the test.</summary>
        private readonly string _folder;

        private readonly ITestOutputHelper _output;

        public DnvlfCmdScript_Tests(ITestOutputHelper output)
        {
            _output = output;
            _folder = Path.Combine(Path.GetTempPath(), "dnvlf-cmd-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        public void Dispose() => Directory.Delete(_folder, recursive: true);

        [Theory]
        [InlineData("copy /Y \"a.txt\" \"out\\\"")]
        [InlineData("if not exist \"obj\" mkdir \"obj\"")]
        [InlineData("@echo off")]
        [InlineData("echo off")]
        [InlineData("echo.")]
        [InlineData("xcopy /E /I /Y src dst")]
        [InlineData("del /Q *.tmp")]
        [InlineData("set CONFIG=Debug")]
        [InlineData("for %%f in (*.dll) do echo %%f")]
        [InlineData("rem a comment")]
        [InlineData(":: a comment")]
        [InlineData("exit /b 0")]
        [InlineData("cd /d out")]
        [InlineData("if \"%CONFIG%\"==\"Debug\" echo yes")]
        [InlineData("mkdir out\\sub")]
        [InlineData("chmod +x tool\r\ncopy a b")]
        public void RecognisesCmdSyntax(string command)
        {
            DnvlfCmdScript.IsCmdScript(command).ShouldBeTrue();
        }

        [Theory]
        [InlineData("chmod +x tool")]
        [InlineData("if [ -f x ]; then echo y; fi")]
        [InlineData("if [ \"$a\" == \"b\" ]; then echo y; fi")]
        [InlineData("set -e")]
        [InlineData("echo hello")]
        [InlineData("mkdir -p obj")]
        [InlineData("cd obj")]
        [InlineData("rm -rf bin obj")]
        [InlineData("date +%Y%m%d")]
        [InlineData("\"/usr/share/dotnet/dotnet\" build x.csproj")]
        [InlineData("for f in *.dll; do echo $f; done")]
        [InlineData("")]
        public void LeavesShellSyntaxAlone(string command)
        {
            DnvlfCmdScript.IsCmdScript(command).ShouldBeFalse();
        }

        [Fact]
        public void ExpandsVariables()
        {
            DnvlfCmdScript.ExpandVariables("%%f %ERRORLEVEL% %CD% 100%% %1 %~dp0").ShouldBe("${f} $? ${PWD} 100% %1 %~dp0");
        }

        [Fact]
        public void ExpandsLoopVariableModifiers()
        {
            DnvlfCmdScript.ExpandVariables("%%~nxf %%~f %%~ff %%~dpf").ShouldBe("$(dnvlf_pathpart nx f) ${f} $(dnvlf_pathpart f f) $(dnvlf_pathpart dp f)");
        }

        [UnixOnlyFact]
        public void LoopVariableModifiersGivePathParts()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "bin"));
            File.WriteAllText(Path.Combine(_folder, "bin", "App.exe"), string.Empty);

            (int exitCode, _) = Run("for %%f in (\"bin\\*.exe\") do echo %%~nxf %%~nf %%~xf>parts.txt");

            exitCode.ShouldBe(0);
            File.ReadAllText(Path.Combine(_folder, "parts.txt")).Trim().ShouldBe("App.exe App .exe");
        }

        [Fact]
        public void QuotesWordsWithGlobsOutside()
        {
            DnvlfCmdScript.ShellWord("dir/*.dll", allowGlob: true).ShouldBe("\"dir/\"*\".dll\"");
            DnvlfCmdScript.ShellWord("a $b ${C}", allowGlob: false).ShouldBe("\"a \\$b ${C}\"");
        }

        [UnixOnlyFact]
        public void CopiesIntoFolderCreatedIfMissing()
        {
            File.WriteAllText(Path.Combine(_folder, "a.txt"), "a");

            (int exitCode, _) = Run("if not exist \"out\" mkdir \"out\"\r\ncopy /Y \"a.txt\" \"out\\\"");

            exitCode.ShouldBe(0);
            File.ReadAllText(Path.Combine(_folder, "out", "a.txt")).ShouldBe("a");
        }

        [UnixOnlyFact]
        public void XcopyCopiesFolderTree()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "src", "sub"));
            File.WriteAllText(Path.Combine(_folder, "src", "top.txt"), "top");
            File.WriteAllText(Path.Combine(_folder, "src", "sub", "deep.txt"), "deep");

            (int exitCode, _) = Run("xcopy \"src\\*.*\" \"dst\\\" /E /Y /I");

            exitCode.ShouldBe(0);
            File.ReadAllText(Path.Combine(_folder, "dst", "top.txt")).ShouldBe("top");
            File.ReadAllText(Path.Combine(_folder, "dst", "sub", "deep.txt")).ShouldBe("deep");
        }

        [UnixOnlyFact]
        public void XcopyReportsMissingSource()
        {
            (int exitCode, _) = Run("xcopy /Y missing.txt dst\\");

            exitCode.ShouldBe(XcopyNotFoundExitCode);
        }

        [UnixOnlyFact]
        public void DeletesMatchingFilesOnly()
        {
            File.WriteAllText(Path.Combine(_folder, "a.tmp"), string.Empty);
            File.WriteAllText(Path.Combine(_folder, "b.txt"), string.Empty);

            (int exitCode, _) = Run("del /Q \"*.tmp\"");

            exitCode.ShouldBe(0);
            File.Exists(Path.Combine(_folder, "a.tmp")).ShouldBeFalse();
            File.Exists(Path.Combine(_folder, "b.txt")).ShouldBeTrue();
        }

        [UnixOnlyFact]
        public void ForLoopsOverMatchingFiles()
        {
            File.WriteAllText(Path.Combine(_folder, "one.dll"), string.Empty);
            File.WriteAllText(Path.Combine(_folder, "two.dll"), string.Empty);

            (int exitCode, _) = Run("for %%f in (*.dll) do echo %%f>>list.txt\r\nfor %%f in (*.none) do echo %%f>>none.txt");

            exitCode.ShouldBe(0);
            File.ReadAllLines(Path.Combine(_folder, "list.txt")).ShouldBe(["one.dll", "two.dll"], ignoreOrder: true);
            File.Exists(Path.Combine(_folder, "none.txt")).ShouldBeFalse();
        }

        [UnixOnlyFact]
        public void RunsMultiLineIfElseBlocks()
        {
            File.WriteAllText(Path.Combine(_folder, "a.txt"), "a");
            string command = string.Join(
                "\r\n",
                "if exist \"a.txt\" (",
                "  copy a.txt b.txt",
                "  echo found>found.txt",
                ") else (",
                "  echo missing>missing.txt",
                ")",
                "if exist \"z.txt\" (echo z>z.txt) else (echo no z>noz.txt)");

            (int exitCode, _) = Run(command);

            exitCode.ShouldBe(0);
            File.Exists(Path.Combine(_folder, "b.txt")).ShouldBeTrue();
            File.ReadAllText(Path.Combine(_folder, "found.txt")).Trim().ShouldBe("found");
            File.Exists(Path.Combine(_folder, "missing.txt")).ShouldBeFalse();
            File.ReadAllText(Path.Combine(_folder, "noz.txt")).Trim().ShouldBe("no z");
        }

        [UnixOnlyFact]
        public void ComparesVariablesIgnoringCase()
        {
            (int exitCode, _) = Run("set CONFIG=Debug\r\nif /i \"%config%\"==\"DEBUG\" (echo yes>flag.txt) else (echo no>flag.txt)");

            exitCode.ShouldBe(0);
            File.ReadAllText(Path.Combine(_folder, "flag.txt")).Trim().ShouldBe("yes");
        }

        [UnixOnlyFact]
        public void RedirectsToNul()
        {
            (int exitCode, string output) = Run("echo hidden > nul\r\necho shown");

            exitCode.ShouldBe(0);
            output.ShouldNotContain("hidden");
            output.ShouldContain("shown");
        }

        [UnixOnlyFact]
        public void ExitsWithTheLastCommandsCode()
        {
            (int exitCode, _) = Run("echo first\r\ncopy missing.txt copy.txt");

            exitCode.ShouldNotBe(0);
        }

        [UnixOnlyFact]
        public void StopsAtUnsupportedConstructWithError()
        {
            (int exitCode, string output) = Run("goto later\r\necho after>after.txt");

            exitCode.ShouldBe(UnsupportedExitCode);
            output.ShouldContain(DnvlfCmdScript.UnsupportedErrorPrefix);
            File.Exists(Path.Combine(_folder, "after.txt")).ShouldBeFalse();
        }

        [UnixOnlyFact]
        public void ExecRunsWindowsBuildEvent()
        {
            File.WriteAllText(Path.Combine(_folder, "App.exe"), "app");
            Exec exec = new()
            {
                BuildEngine = new MockEngine(_output),
                Command = "if not exist \"out\" md \"out\"\r\ncopy /Y \"App.exe\" \"out\\Copy.exe\"",
                WorkingDirectory = _folder,
            };

            exec.Execute().ShouldBeTrue();
            exec.ExitCode.ShouldBe(0);
            File.ReadAllText(Path.Combine(_folder, "out", "Copy.exe")).ShouldBe("app");
        }

        [UnixOnlyFact]
        public void ExecLeavesCommandAloneWhenTranslationIsOff()
        {
            using TestEnvironment environment = TestEnvironment.Create(_output);
            environment.SetEnvironmentVariable(DnvlfCmdScript.TranslationEnvironmentVariable, "0");
            Exec exec = new()
            {
                BuildEngine = new MockEngine(_output),
                Command = "if not exist \"out\" md \"out\"",
                WorkingDirectory = _folder,
            };

            exec.Execute().ShouldBeFalse();
            Directory.Exists(Path.Combine(_folder, "out")).ShouldBeFalse();
        }

        /// <summary>
        /// Translates <paramref name="command"/> and runs it with /bin/sh in the test's folder.
        /// </summary>
        /// <returns>The exit code, and standard output followed by standard error.</returns>
        private (int ExitCode, string Output) Run(string command)
        {
            string script = DnvlfCmdScript.ToShell(command);
            string scriptPath = Path.Combine(_folder, "script.sh");
            File.WriteAllText(scriptPath, script);
            _output.WriteLine(script);

            ProcessStartInfo startInfo = new("/bin/sh", scriptPath)
            {
                WorkingDirectory = _folder,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using Process process = Process.Start(startInfo)!;
            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit(ScriptTimeoutMilliseconds).ShouldBeTrue();
            File.Delete(scriptPath);
            return (process.ExitCode, output + error);
        }
    }
}

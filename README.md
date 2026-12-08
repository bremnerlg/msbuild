# MSBuild Vendor Lock-In Free! (VLF)

## Intro
In the words of Microsoft (and me):
"The Microsoft Build Engine is [supposed to be] a platform for building applications. This engine, also known as MSBuild, provides an XML schema for a project file that controls how the build platform processes and builds software. Visual Studio uses MSBuild, but MSBuild can run without Visual Studio [to be fair, they didn't say how well it actually runs]. By invoking [the wrath of] msbuild.exe on your project or solution file, you can orchestrate [defocate] and build [break] products in environments where [the sin that is] Visual Studio isn't installed."

All jokes aside, it is actually quite difficult to account for the discrepencies between OS's when making a cross-platform build engine like this, so it's clear why these issues haven't really been addressed in depth. In this age though, I see no reason why we must use a compatibility layer such as mono to run WPF applications if the .xaml compilers are already right there! There are some many exciting developments in translation and porting thanks to LLMs, so this project is taking advantage of that.

However, you shall find that in attempting to build a project, say a WPF application written for windows on a Linux machine, you're typically bum out of luck! There are typically all sorts of errors regarding the property files and formatting of the project (such as how Windows tends to ignore caps in file names). This project seeks to alleviate that by providing a smooth experience, such that you can compile WPF applications without furiously beating your head against a wall if you desire to use a Linux distribution for your WPF work.

I personally find Windows 11 completely unfit for professional app development, as upon first boot, it already has dozens of programs that any reasonable man would have called malware 10 years ago! So I would at the very least allow developers a choice for their environment rather than being forced to work with such a system.

For more information on the original MSBuild, see the [MSBuild documentation](https://learn.microsoft.com/visualstudio/msbuild/msbuild) on learn.microsoft.com. The commands of this program are similar, but invoked as
```
msbvlf *.sln
```

The [changelog](documentation/Changelog.md) has detailed information about changes made in different releases.

## Installation

MSBuild VLF is installed together with the rest of the .NET Vendor Lock-In Free toolchain, from the [dnvlf](https://github.com/bremnerlg/dnvlf) repository:

```sh
git clone https://github.com/bremnerlg/dnvlf.git
cd dnvlf
./install.sh
```

The script builds MSBuild VLF and the WPF VLF XAML compiler, assembles them into a copy of a stock .NET SDK in `~/.dotnet-dnvlf`, and installs the `msbvlf` command in `~/.local/bin`. The stock SDK stays untouched, so `dotnet` keeps working as before. The [dnvlf README](https://github.com/bremnerlg/dnvlf#installation) lists the requirements and the steps the script takes.

`~/.local/bin` has to be on `PATH`. Check the installation with:

```sh
msbvlf -version
```

## Usage

`msbvlf` takes the same arguments as `msbuild.exe` on Windows. Only the syntax changes: write them the Unix way, with a `-` in front of each switch instead of `/`, or the GNU way with `--`. Switch names are case-insensitive, and the short and long forms are interchangeable, exactly as on Windows. Paths use `/`.

| Windows (PowerShell) | Unix | GNU |
|---|---|---|
| `/restore` | `-restore` | `--restore` |
| `/t:Rebuild` | `-t:Rebuild` | `--target:Rebuild` |
| `/p:Configuration=Release` | `-p:Configuration=Release` | `--property:Configuration=Release` |
| `/m` | `-m` | `--maxcpucount` |
| `/v:minimal` | `-v:minimal` | `--verbosity:minimal` |
| `/bl` | `-bl` | `--binaryLogger` |

The same build, written all three ways:

```powershell
msbuild MyApp\MyApp.csproj /restore /t:Rebuild /p:Configuration=Debug /m /v:minimal
```

```sh
msbvlf MyApp/MyApp.csproj -restore -t:Rebuild -p:Configuration=Debug -m -v:minimal
msbvlf MyApp/MyApp.csproj --restore --target:Rebuild --property:Configuration=Debug --maxcpucount --verbosity:minimal
```

With no project argument, `msbvlf` builds the single project or solution file in the current folder, as `msbuild.exe` does.

The shell sees the arguments before MSBuild does, so quote anything it would otherwise interpret:

- A `;` ends a command in `sh` and `bash`: write `-p:DefineConstants="DEBUG;TRACE"`.
- `$(...)` is command substitution in `sh` and `bash`: put MSBuild property references in single quotes, for example `-p:OutDir='$(SolutionDir)out/'`.

### What MSBuild VLF does differently

These are the places where stock MSBuild on Linux behaves differently from Windows, and MSBuild VLF makes it behave like Windows. Nothing in the project being built has to change.

- **File name case.** Windows ignores the case of file names; Linux does not. When a path in a project (file items such as `Compile`, `Page`, `EmbeddedResource` and `ProjectReference`, `HintPath`s, `Exists()` conditions, `<Import>`s and files linked from `.resx`) does not exist as written, MSBuild VLF looks for it case-insensitively, one folder at a time. A path that exists as written is used unchanged. When two entries differ only in case, the path is left as written. `DNVLF_CASE_SENSITIVE_PATHS=1` turns this off.
- **WPF in classic projects.** Classic (non-SDK) `.csproj` files with XAML import `Microsoft.WinFx.targets`, which ships only with Visual Studio. MSBuild VLF points it at the XAML build targets in the .NET SDK.
- **.NET Framework reference assemblies.** Projects targeting .NET Framework 4.7.2 find their reference assemblies in the VLF SDK, so no Developer Pack and no extra properties are needed.
- **Facades.** When no .NET Framework facades folder is found, the project folder's DLLs are not swept into the references.
- **`.resx` with non-string resources.** Images, icons and other non-string resources are embedded in the preserialized format, and `System.Resources.Extensions` is referenced and copied to the output automatically.
- **Native DLLs next to the project.** The XAML compiler skips references that are not .NET assemblies instead of failing on them.
- **`licenses.licx`.** The license compiler (`LC` task) runs in process: each component's license provider is asked for its design-time key, and the `.licenses` resource is written in the format `lc.exe` writes. When a provider fails, MSBuild VLF logs a warning and the project still builds without that key.

### Limitations

- .NET Framework reference assemblies are bundled for v4.7.2 only.

### License

MSBuild VLF is licensed under the [GPL V3](LICENSE).

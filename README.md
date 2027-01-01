# OpenDevelop add-ins

Add-ins that ship outside the OpenDevelop core package, built against an **installed OpenDevelop** (the v1 host API)
and released together as `.odaddin` packages.

This repository does not take issues. Report problems with these add-ins, ask questions and propose new add-ins in
[lextudio/OpenDevelop](https://github.com/lextudio/OpenDevelop/issues/new/choose).

## Add-ins

| Add-in | What it does | Platform | Status |
|---|---|---|---|
| HexEditor | Hex view and editor for binary files | All | ✅ Released |
| ResourceEditor | Editor for `.resx` / `.resources` files | All | ✅ Released |
| AddinScout | Browses the loaded add-in tree | All | ✅ Released |
| CppBinding | C++ project support | Windows | ✅ Released |
| FiletypeRegisterer | Registers OpenDevelop file type associations and icons | Windows | ✅ Released |
| Reporting | Report designer | All | ✅ Released |
| Workflow Designer | Visual designer for Windows Workflow Foundation (CoreWF) activities | All | ✅ Released |
| MewUI Designer | Visual C# designer for Aprillz.MewUI applications | All | ✅ Released |
| Stride Game Studio | Hosts the Stride asset and scene editors | Windows, macOS | ✅ Released |
| MAUI Designer | Visual designer for .NET MAUI XAML; draws with AppKit on macOS, WinUI on Windows, GTK 4 on Linux | All | ✅ Released ([details](#maui-designer-what-the-package-contains)) |
| CodeCoverage | Code coverage results and highlighting | All | ✅ Released |
| GtkDesigner | GTK 4 UI designer (needs GTK 4 and libadwaita) | All | ✅ Released |
| WinUIXamlDesigner | Uno Platform and WinUI XAML designer | Uno: all; WinUI: Windows | ✅ Released |
| ClassDiagram | Class diagrams from the Roslyn model | All | ✅ Released |
| ContainerManager | Manages containers | All | ✅ Released |
| IconEditor | Editor for `.ico` / `.cur` files | All | ✅ Released |
| Profiler | EventPipe CPU and heap profiling with report views | All | ✅ Released |
| CodeQuality | Assembly dependency matrix | All | ✅ Released |
| CopilotAgent | Adds GitHub Copilot CLI to the IDE's Chat window; an example of [an agent from another add-in](https://github.com/lextudio/OpenDevelop/blob/master/src/AddIns/Misc/Chat/README.md#agents-of-other-add-ins) | All | ✅ Released |
| RegExpTk | Regular expression toolkit | All | ✅ Released |
| Data | Database explorer (SQL Server, SQLite) | All | ✅ Released |
| HttpClient | Sends the HTTP requests of `.http` / `.rest` files ([README](HttpClient/README.md)) | All | ✅ Released |
| GoogleCloud | Shows gcloud state, lists Cloud Run services and logs, and deploys the active project to Cloud Run ([manual](https://opendevelop.net/manual/google-cloud), [design](GoogleCloud/docs/design.md)) | All | ✅ Released |
| AwsLambda | Shows aws state, lists Lambda functions and logs, and deploys the active project to Lambda ([manual](https://opendevelop.net/manual/aws-lambda), [design](AwsLambda/docs/design.md)) | All | ✅ Released |
| AzureFunctions | Creates Azure Functions projects and functions with Core Tools, runs them locally in the terminal, and starts Azurite ([manual](https://opendevelop.net/manual/azure-functions), [design](AzureFunctions/docs/design.md)) | All | ✅ Released |
| Aspire | Creates Aspire apps, adds Aspire to an open solution, runs the AppHost, and shows its resources with logs, links and debugging ([design](Aspire/docs/design.md)) | All | ✅ Released |
| PythonBinding | Python completion, type checks, navigation and formatting from Astral's [ty](https://docs.astral.sh/ty/) language server (install ty with `uv tool install ty`), lint fixes and formatting from [Ruff](https://docs.astral.sh/ruff/) when installed, Run Python File, and Debug Python File / Attach to debugpy through [debugpy](https://github.com/microsoft/debugpy), with the interpreter and arguments in Tools > Options > Python; Python projects (`.pyproj`, `Sdk="OpenDevelop.Python.Sdk"`, File > New > Project > Python Application) that F5 debugs and Ctrl+F5 runs, with Project > Select Python Interpreter (virtual environments, conda, pyenv, uv, system) and Create Python Environment (`.venv` with uv or venv, plus `requirements.txt`), and package restore when a project or folder opens (`uv sync`, `pyproject.toml` or `requirements.txt` into its virtual environment; off by default, asked once, in Tools > Options > Python) | All | ✅ Released |
| PowerShellBinding | PowerShell completion, PSScriptAnalyzer checks, navigation, formatting, help and alias expansion from the bundled [PowerShell Editor Services](https://github.com/PowerShell/PowerShellEditorServices); run and debug of scripts, also with F5 and Ctrl+F5 in a folder and with arguments and variables from `<name>.run.json`, run-selection (F8), a New File template, run and debug of Pester tests, with options in Tools > Options (needs PowerShell 7.4.6 or later) | All | ✅ Released |
| FirefoxDebugger | Debugs pages in Firefox, Firefox Developer Edition, Nightly, Zen or LibreWolf from `"type": "firefox"` launch.json configurations (F5 in a folder), with the vendored MIT [firefox-debugadapter](https://github.com/firefox-devtools/vscode-firefox-debug) run by Node ([design](FirefoxDebugger/docs/design.md)) | All | ✅ Released |

- ✅ **Released**: attached to the GitHub releases.
- ⚠️ **Partial**: builds and packs locally, not attached to releases; a known part is missing.
- 🧪 **Not released yet**: builds and packs locally only (runner `none` in `addins.txt`).

Every add-in is built on `OpenDevelop.Extensibility`, so all of them need OpenDevelop 6.0.0 or later.

### Where the sources are

Every add-in has a folder of its own in the repository root, with its sources in `src/` and its own test projects in
`tests/`. A single project sits directly in `src/` or `tests/`; several projects have a folder each.

Four folders in the root are shared: `CloudShared/` holds sources that the cloud add-ins and Aspire compile in, `tests/` the
integration tests that drive the IDE and their fixtures, `translations/` the translations, and `externals/` the submodules. These add-ins need a submodule:

| Add-in | Source | Submodule |
|---|---|---|
| Workflow Designer | `WorkflowDesigner/` | `externals/CoreWF`, and `externals/Rehosted-Workflow-Designer` (MIT, by Andrei Oros) for its engine |
| MAUI Designer | `MauiDesigner/` | `externals/MAUI-Designer`, for its design hosts |
| CodeCoverage | `CodeCoverage/` | `externals/vsmac-codecoverage` |
| WinUIXamlDesigner | `WinUIXamlDesigner/` | `externals/winappvsce`, for its language servers |
| Stride Game Studio | `StrideGameStudio/` | `externals/stride`; about 64 MB packed, the build takes 10 minutes |

`addins.txt` is the source of truth for what is packed and which release runner packs it (`none`: local only); keep this table in step with it. `VERSION` is the one version of every add-in; `pack.sh` stamps it into each manifest, and a release tag `vX.Y.Z` overrides it.

## Build and pack

```bash
git submodule update --init externals/CoreWF externals/Rehosted-Workflow-Designer  # only for the Workflow Designer
git submodule update --init externals/MAUI-Designer  # only for the MAUI Designer
./pack.sh                  # every add-in -> artifacts/odaddin/<package>.odaddin
./pack.sh HexEditor        # one add-in
./build.sh HexEditor/src/HexEditor.csproj   # a plain build
```

On Windows, the PowerShell scripts take the same arguments (`pack.ps1` spells the options `-Version`, `-Runner` and
`-List`):

```powershell
pwsh ./pack.ps1 HexEditor
pwsh ./build.ps1 HexEditor/src/HexEditor.csproj -c Release
```

The host comes from `OPENDEVELOP_APP_PATH` (the application executable), else the default install location of the OS
(macOS: `/Applications/OpenDevelop.app`; Windows: `%ProgramFiles%\OpenDevelop`, then the setup's default
`%LOCALAPPDATA%\Programs\OpenDevelop`, and `build.ps1` also finds a folder the setup recorded in the registry; Linux:
`/opt/OpenDevelop`, then `~/.local/share/OpenDevelop`). The host must be built on the same WPF generation as the
add-ins (OpenAvalon since `bc0c45e4`): against an older LibreWPF host the build still succeeds, but the packages carry
their own copy of the OpenAvalon assemblies. Nothing is written into the OpenDevelop installation or a source checkout.

## Translations

`translations/Addins.transproj` has the texts of the add-ins in 21 languages. Open it in OpenDevelop and choose **Translate** in its
menu in the Projects pad ([manual](https://opendevelop.net/manual/translation-projects)). It takes over the terms of OpenDevelop
from the small package `OpenDevelop.Translations`, so an add-in uses the same words as the IDE, and has a list of its own,
`translations/Addins.tbx`, for words that OpenDevelop does not have. A word must not be in both. The translations are in
`translations/xliff/<language>.xlf`; the build of an add-in writes its culture files from them. PowerShellBinding, Reporting,
GtkDesigner and WinUIXamlDesigner are in it so far; the messages about faults of the two designers are still English. To add another
add-in, put its texts into `.vsextension/string-resources.json` beside its `.csproj`, choose
**Update Translation Files** in the menu of `Addins.transproj` and commit the `.xlf` files too. `Directory.Build.props` connects every
add-in with such a file to that project.

## Integration tests

`tests/IntegrationTests` starts the installed OpenDevelop once per test with one packed add-in loaded through
`-addindir:` and drives it over DevFlow. Pack first, then run one class (or one method) at a time:

```bash
cd tests/IntegrationTests
dotnet run -c Release -- -class OpenDevelopAddIns.IntegrationTests.HexEditorTests
```

`ODADDIN_DIR` points at another folder of packages. Every test class has `AddIn_IsLoaded`; add-ins with a file type add a
journey that opens a file (for example `.resx` for the ResourceEditor).

## Release

Push a tag `vX.Y.Z`: `.github/workflows/release-odaddins.yml` builds every add-in against an OpenDevelop release
(`OPENDEVELOP_TAG`, default `v6.0.0`) and attaches all `.odaddin` files to one GitHub release, published at once with the text of
`releases/<tag>.md` when that file exists. A manual run is a rehearsal that only uploads the packages as a run artifact.

## MAUI Designer: what the package contains

`./pack.sh MauiDesigner` also builds the design hosts from `externals/MAUI-Designer/maui-designer-native`, a separate GPL
repository, against the installed OpenDevelop. A system draws the page with its own host; without one, the page is edited without
a picture. `-p:MauiBuildDesignHosts=false` leaves the hosts out.

| Host | Draws with | The pack builds it on | Needs |
|---|---|---|---|
| macOS | AppKit (MAUI Labs, experimental) | macOS | Xcode and the .NET macOS workload to build |
| Windows x64 and ARM64 | WinUI, as a MAUI program on Windows | Windows | the [Windows App Runtime](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads) 1.8 to run; it is not in the package |
| Linux | GTK 4 (MAUI Labs, experimental) | every OS | GTK 4.12 or later to run |
| Android emulator | Material | any OS, with `-p:MauiBuildAndroidHost=true` | .NET Android workload, JDK 17 and Android SDK to build |
| iOS simulator | UIKit | built by hand | a Mac |
| Model only | no picture | every OS | |

- A host that was built before is bundled too. No system builds all of them, so one package for every system takes the Windows
  hosts from a Windows machine: `-p:MauiNativeWindowsX64HostOutput=<folder>/` and `-p:MauiNativeWindowsArm64HostOutput=<folder>/`.
- A host built by hand needs `-p:OpenDevelopHostBin=<folder of the OpenDevelop executable>/`.
- The XAML language server is missing: it needs OpenDevelop's XAML engine, which is not available as a package.
- The released package has the hosts for macOS, Windows and Linux and the model-only host, not those for the Android emulator and the
  iOS simulator. The Windows job of the release workflow builds the Windows hosts; the macOS job builds the others and packs.
- The hosts are GPL-3.0 programs. The package carries their license and names their exact source (`Host/LICENSE.md`, `Host/SOURCE.txt`).

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Only MIT-licensed add-ins are accepted, and a new add-in needs an approved
proposal, filed as an issue in [lextudio/OpenDevelop](https://github.com/lextudio/OpenDevelop/issues/new/choose), before
a pull request; approval is not guaranteed.

## License

The add-ins are licensed under the [MIT License](LICENSE). Third-party components and the submodules in `externals/` keep
their own licenses. The MAUI design hosts in `externals/MAUI-Designer` are GPL-3.0 programs of their own: the MIT-licensed
add-in runs them as separate processes and links to none of their code.

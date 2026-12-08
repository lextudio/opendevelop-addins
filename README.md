# OpenDevelop add-ins

Add-ins that ship outside the OpenDevelop core package, built against an **installed OpenDevelop** (the v1 host API)
and released together as `.odaddin` packages.

| Add-in | Source |
|---|---|
| HexEditor, ResourceEditor, SourceAnalysis, AddinScout, CppBinding, FiletypeRegisterer, Reporting, CodeCoverage, GtkDesigner, WinUIXamlDesigner, ClassDiagram, ContainerManager, IconEditor, Profiler, CodeQuality, Chat, RegExpTk | `src/AddIns/` |
| Legacy SharpDevelop add-ins, kept with their history but not built or packed: CodeAnalysis, MachineSpecifications, AspNet.Mvc, Scripting, WixBinding, HelpViewer, UsageDataCollector, and Reporting's old `ICSharpCode.Reporting/Test` and `Packages` | `src/AddIns/` (not in `addins.txt`) |
| Workflow Designer | `workflow-designer/` (needs the `externals/CoreWF` submodule) |
| MewUI Designer | `mewui-designer/` |
| MAUI Designer | `maui-designer/` (packed without its design hosts and language server, see below) |
| Stride Game Studio | `stride-game-studio/` (needs the `externals/stride` submodule; about 77 MB packed, the build takes 10 minutes) |

`addins.txt` lists what is packed and released (name, project, manifest). `VERSION` is the one version of every add-in; `pack.sh` stamps it into each manifest, and a release tag `vX.Y.Z` overrides it.

## Build and pack

```bash
git submodule update --init externals/CoreWF     # only for the Workflow Designer
./pack.sh                  # every add-in -> artifacts/odaddin/<package>.odaddin
./pack.sh HexEditor        # one add-in
./build.sh src/AddIns/DisplayBindings/HexEditor/Project/HexEditor.csproj   # a plain build
```

The host comes from `OPENDEVELOP_APP_PATH` (the application executable), else the default install location of the OS
(macOS: `/Applications/OpenDevelop.app`). Nothing is written into the OpenDevelop installation or a source checkout.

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
(`OPENDEVELOP_TAG`, default `v5.9.8`) and attaches all `.odaddin` files to one GitHub release. A manual run is a rehearsal
that only uploads the packages as a run artifact.

## MAUI Designer: what the package lacks

The package contains the add-in only. The design hosts (macOS, iOS simulator, Android, model-only) are built from
`externals/MAUI-Designer/maui-designer-native`, a separate GPL repository whose projects still reference an OpenDevelop
source tree, and the XAML language server needs OpenDevelop's XAML engine sources. Until those two are built against an
installed OpenDevelop (and the engine is available as a package), the add-in loads but cannot open a MAUI design surface.

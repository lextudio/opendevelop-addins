# MewUI Designer for OpenDevelop

Visual designer for [Aprillz.MewUI](https://github.com/Aprillz/MewUI) (`.mxaml`) applications,
shipped as an add-in for [OpenDevelop](https://github.com/lextudio/OpenDevelop).

## Layout

```
src/
  MewUIDesigner/                 # In-process add-in (ICSharpCode.MewUIDesigner)
  MewUIDesigner.Host/            # Out-of-process design host
  MewUI.Xaml/                    # MXAML document model + strict-C# generator (dependency-free)
  MewUIGen/                      # MXAML -> C# code generator (CLI)
tests/
  MewUIDesigner.IntegrationTests/
  MewUI.Xaml.Tests/
  fixtures/MewUIFixture/         # Sample MewUI project used by the integration tests
```

## Build

From the repository root, against an installed OpenDevelop ([how the host is found](../README.md#build-and-pack)):

```bash
./build.sh MewUIDesigner/src/MewUIDesigner/MewUIDesigner.csproj
./pack.sh MewUIDesigner
```

## Run integration tests

The tests link OpenDevelop's own test fixture, so they need an OpenDevelop source checkout: `../OpenDevelop` beside this
repository, or the folder that `OPENDEVELOP_ROOT` names. Set `OPENDEVELOP_APP_PATH` to an OpenDevelop binary (source build
or installed app) and run:

```bash
cd MewUIDesigner/tests/MewUIDesigner.IntegrationTests
OPENDEVELOP_APP_PATH=/path/to/OpenDevelop dotnet run -c Debug -- \
  -class OpenDevelop.IntegrationTests.MewUIDesignerTests -parallel none
```

## License

MIT — see [LICENSE](LICENSE).

## Platform notes

- The add-in and its host are AnyCPU. The host references every MewUI platform backend, and
  `MewUIRenderer` selects one at run time; Linux therefore stays model-only (the render-bound
  journeys skip there).
- A transient cold-host failure in a DevFlow action is returned as a failure instead of reaching
  the UI dispatcher (which would close the IDE); the list-edit journey retries the host call.

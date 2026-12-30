# .NET MAUI designer addin for OpenDevelop (MIT)

This folder is **MIT-licensed** (see `LICENSE`). The design hosts in the submodule
`../externals/MAUI-Designer/maui-designer-native` are **GPL-3.0**.

| Part | Licence | What it is |
|---|---|---|
| `src/ICSharpCode.MauiDesigner.AddIn` | MIT | The in-process OpenDevelop addin: display binding, view content, the design canvas (built on OpenDevelop's shared designer presentation), Properties/Outline/Toolbox integration, DevFlow actions |
| `src/MAUIDesigner.Ddp.Client` | MIT | The DDP client that starts and talks to the design host |
| `src/MAUIDesigner.Dialect` | MIT | "Is this .xaml file MAUI?" (markup/project evidence) |
| `../tests/IntegrationTests/MauiDesigner` | MIT | The packed addin + real host, driven inside OpenDevelop |
| `../externals/MAUI-Designer/maui-designer-native/MAUIDesigner.Host*`, `MAUIDesigner.Ddp.Host`, `MAUIDesigner.Ddp`, `MAUIDesigner.Fresh.Core` | GPL-3.0 | The DDP design host apps and the document model behind them |

**The boundary.** Nothing here references, links or source-includes anything from
`../externals/MAUI-Designer/maui-designer-native`. The addin talks to the design host only over the Designer Protocol
(DDP, JSON-RPC over a loopback socket, DTOs from OpenDevelop's MIT `Designer.Remote`); everything
MAUI-specific - rendering, element layout, the property catalog, the toolbox - comes from the host
over DDP. `LicenseBoundaryTests` enforces this: it fails on any MIT project item pointing into the
GPL tree and on any GPL assembly referenced by the built addin.

**Bundling.** The GPL host apps are built on their own and copied, as separate programs, into the
addin's `Host/` folder (`BundleDesignHosts` target; override `MauiDesignHostRoot`,
`MauiModelHostOutput` or one of the `MauiNative...` properties). They run as child processes; nothing is linked.

## Build and test

The hosts and the addin build against an installed OpenDevelop (`OPENDEVELOP_APP_PATH`, default
`/Applications/OpenDevelop.app`); no OpenDevelop checkout is needed.

```bash
cd ..                                # the opendevelop-addins root
./pack.sh MauiDesigner               # builds the GPL hosts, then packs the addin with them
dotnet test MauiDesigner/tests/ICSharpCode.MauiDesigner.AddIn.Tests/ICSharpCode.MauiDesigner.AddIn.Tests.csproj
dotnet test MauiDesigner/tests/MAUIDesigner.Dialect.Tests/MAUIDesigner.Dialect.Tests.csproj
cd tests/IntegrationTests
dotnet run -c Release -- -class OpenDevelopAddIns.IntegrationTests.MauiDesignerTests
```

The Windows and GTK hosts can draw one page without the IDE: `--probe page.xaml picture.png [width height [Light|Dark]]` writes a PNG and
prints the bounds of each element.

The iOS simulator host is built by hand, with `-p:OpenDevelopHostBin=<folder of the OpenDevelop
executable>` and `-r iossimulator-arm64`.

The GPL side's design notes and progress log are in `../externals/MAUI-Designer/maui-designer-native/OPENDEVELOP-ADDIN.md`.

# WinUI/Uno XAML designer

The WinUI and Uno Platform XAML designer, moved here from the OpenDevelop repository together with its
design hosts, language-server wrappers, WinUI Hot Reload agent and integration journeys
(`tests/IntegrationTests/WinUIDesigner`). It builds against an installed OpenDevelop through the Addin SDK.

| Project | Role |
|---|---|
| `WinUIXamlDesigner.AddIn` | the add-in; its build also builds and deploys every child below into its own output folder |
| `WinUIXamlDesigner.UnoDesignHost` | the in-process client of the design hosts (deployed next to the add-in) |
| `WinUIXamlDesigner.UnoHost` | the Uno Skia design host (`UnoHost/`, plus the opt-in `UnoHost.iOS`/`UnoHost.Android` heads) |
| `WinUIXamlDesigner.SurfaceHost.Child` | the WinUI Surface backend child (`SurfaceHost/`, Windows only at run time) |
| `WinUIXamlDesigner.MicrosoftHost` | the Microsoft WinUI host (`MicrosoftHost/<CLR major>/<rid>/`), Windows only |
| `WinUIXamlDesigner.LanguageServer.{WinUI,Uno}` | wrappers that deploy `externals/winappvsce`'s WinUiXaml.LanguageServer under `LanguageServices/` |
| `WinUIHotReload.Agent` (+ `.Tap`) | the WinUI Hot Reload agent (`HotReload/winui/`), Windows only |

On Linux, a Wayland session with an Uno runtime that supplies the native Wayland host uses a private headless
`sway` compositor for the designer, so its rendering window never appears on the user's desktop. Install `sway`
to use that path. If it cannot start, or the project's Uno runtime lacks the Wayland host, the designer uses X11
(including XWayland) and unmaps its window. If neither path is available, the designer reports how to
enable one. The private compositor is stopped when its design host exits.

## Rules

- For blank, missing or disconnected WinUI loads, read `od.output-text` (`WinUI Designer`) and
  `od.winui-designer.child-log` before changing XAML or debugging natively. Distinguish CLR tag resolution from
  compiled-XAML materialisation: a generated `IXamlMetadataProvider` and a compatible TFM/RID/Windows App SDK
  runtime graph are required. Do not replace a real failing control with a synthetic template. WinDbg attaches
  only to the actual matching-architecture child, after the logs name the triggering control. Framework-neutral
  discovery belongs in OpenDevelop's `Designer.Remote`; metadata adaptation belongs in the Microsoft host.
- Manual repro: DevFlow port 9299, matching the observed backend (`OD_WINUI_RUNTIME=uno|surface|microsoft`).
  WinUI needs a built Unpackaged profile.
- The Microsoft WinUI host needs Visual Studio MSBuild (not plain `dotnet`), a matching RID and
  `-p:DisableGitVersionTask=true`. It multi-targets `net10.0`/`net11.0-windows10.0.19041.0`, one child per
  supported designed-app CLR major (net8/net9 apps are unsupported); `UnoDesignRuntimeHostBootstrap` picks the
  child from the app's runtimeconfig. Each child references the matching `DesignerProtocol/<tfm>` of the installed
  OpenDevelop. It cannot be built on macOS.
- Keep the Uno and Microsoft host projects separate, sharing only explicit source links.
- `LeXtudio.WinUISurface` is restored from OpenDevelop's local feed (`pwsh ../OpenDevelop/sync-openavalon-feed.ps1`);
  its version pin lives in OpenDevelop's `Directory.Packages.props`.

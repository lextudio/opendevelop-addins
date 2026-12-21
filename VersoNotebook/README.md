# Verso Notebooks (spike, 2026-12-20)

A feasibility spike, not a proposed add-in: opens Verso (`.verso`) and Jupyter (`.ipynb`) notebooks in OpenDevelop and
runs their cells with [Verso](https://github.com/DataficationSDK/Verso) (MIT, .NET 10), the open-source successor to
Polyglot Notebooks. It is not listed in `addins.txt` and not packed.

## What it does

- `VersoNotebookEditor` (a Keystone `DocumentEditor`, in-process, UI side) shows each cell natively: an AvalonEdit
  editor for the source, read-only text for `text/plain` and errors, a web view for `text/html` (rendered Markdown
  included) and SVG, and bitmap images. Run per cell (button, Shift/Ctrl+Enter), Run All, Stop, Restart, clear outputs,
  add/move/delete cells, a variables pane.
- Edits go into the document's text at once and to the host debounced (`cell/updateSource`); after edits and runs the
  host serializes the notebook (`notebook/save`, which keeps `.ipynb` as Jupyter) and that text replaces the document's,
  so the IDE's normal dirty state and Save apply, also while a cell runs.
- Each open notebook starts one `Verso.Host` process (as Verso's VS Code extension does), with the `dotnet` of the SDK
  from `Workspaces().GetDotNetSdkAsync` (Tools > Options > .NET SDK, else the IDE's own) and no inherited
  `DOTNET_ROOT`/`MSBuildSDKsPath`. Closing the document stops it; the host also exits when the IDE does.
- The view reaches the kernels only through `IVersoNotebookSession`, written to the rules of a Keystone brokered service
  shared between processes, so the implementation can move to a workspace-side extension (see below).

## Build and try

`Verso.Host` is not published as a package (only inside Verso's VSIX), so build it from Verso's sources first:

```bash
git clone https://github.com/DataficationSDK/Verso && cd Verso
/usr/local/share/dotnet/dotnet publish src/Verso.Host/Verso.Host.csproj -c Release -o <host-dir>   # ~121 MB, 117 files
cd <opendevelop-addins>
./build.sh VersoNotebook/src/VersoNotebook.csproj -p:VersoHostDir=<host-dir>
open -n <OpenDevelop.app on OpenAvalon 188+> --args -addindir:$PWD/VersoNotebook/src/bin/Debug
```

`VERSO_HOST_DLL` (set before the IDE starts) points at another `Verso.Host.dll`.

## Verso.Host protocol (Verso commit 51da961, 2026-12-13)

- Transport: line-delimited JSON-RPC 2.0 on the host's stdin/stdout, UTF-8, camelCase. The host announces itself with
  the notification `host/ready {version:"1.0.0"}` (a constant, not negotiated). One process can hold several notebooks;
  every request after `notebook/open` carries `notebookId`.
- Requests run one at a time in order; only `input/response`, `execution/cancel`, `extension/consentResponse` and the
  `debug/*` requests are answered while a cell runs.
- Used here: `notebook/open {content, filePath, workingDir}` -> `{notebookId, cells[{id,type,language,source,outputs}],
  defaultKernel, activeLayout}`; `cell/updateSource {cellId, source}`; `execution/run {cellId}` -> `{status,
  executionCount, elapsedMs, outputs[{mimeType, content, isError, errorName, channel}], errorMessage}`;
  `execution/cancel`; `kernel/restart`; `kernel/getCompletions {cellId, code, cursorPosition}` -> `{items}`;
  `variable/list` -> `{variables[{name,typeName,valuePreview,isExpandable}]}`; `notebook/save` -> `{content}`; and the
  notifications `cell/executionState {cellId, state}` and `output/update {cellId, outputs}` (the whole list each time).
- Not used: hover, diagnostics, semantic tokens, `input/request`, debugging, layouts/themes/panels (HTML for the Blazor
  UI), extensions and consent, parameters, `variable/inspect`, `kernel/restartRequested`.
- Stability: undocumented as a public contract. It is described in `docs/architecture/front-ends.md` as the channel
  between Verso's own VS Code extension and its host, mirrored by hand in `vscode/src/host/protocol.ts`; `Verso.Host`
  ships only inside the VSIX. Expect to pin a Verso commit and follow its changes.
- Runtime: `net10.0` with `RollForward=LatestMajor`; it ran on the .NET 11 runtime of `/usr/local/share/dotnet`.

## Rich outputs (WebView2)

`text/html` and SVG outputs render in OpenAvalon's `WebView2` control from the sibling `WebView2Core` checkout (not packed
yet; referenced from its local build, `-p:WebView2CoreDir=` overrides). The control clips each web view to its containers
itself, so the notebook only scrolls it. That needs WebView2Core d58ec9a or later and an IDE on OpenAvalon
12.0.0-preview.188 or later (`IPortableNativeViewHost.TryGetNativeChildPlacement`): OpenDevelop 6.0.0 (LibreWPF 177) does
not have that API, so build and run the add-in against a newer OpenDevelop with `OPENDEVELOP_APP_PATH`.

## Toward a releasable add-in

- Remote-ready split (Keystone, 6.1): a workspace-side, out-of-process extension owns `Verso.Host` and offers
  `IVersoNotebookSession` as a named, versioned `BrokeredServiceConfiguration` (events are supported); the UI-side
  extension keeps the view and gets a proxy with `BrokeredServices.GetServiceAsync`. The manifest generator allows one
  `Extension` per assembly, so that is two projects and two packages (or one package with two manifests, which
  `pack.sh`/`addins.txt` do not support yet). The contract assembly is shared by both.
- Missing for users: syntax highlighting (TextMate grammar per cell language), completion/hover/diagnostics in the cell
  editors, changing a cell's language, interactive input, outputs that need scripts, remote images or links (blocked in the
  web view; allowing them needs a notion of trusted notebooks), a variables tool window instead of the pane, restarting the host
  after a crash, packaging and updating `Verso.Host`, a packed `WebView2Core`, and any check on Windows and Linux.

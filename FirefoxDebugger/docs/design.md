# Firefox Debugger: design

A `.vscode/launch.json` configuration with `"type": "firefox"` and `"request": "launch"` debugs a page in Firefox or a
browser built on it (Firefox Developer Edition, Nightly, Zen, LibreWolf). Chrome and Edge stay built into OpenDevelop,
which speaks the Chrome DevTools Protocol to them. Firefox dropped its CDP subset and WebDriver BiDi has no breakpoints,
so this add-in runs the adapter VS Code's Debugger for Firefox uses instead of implementing Firefox's own protocol.

## How a session starts

1. F5 in a folder workspace: OpenDevelop's debugger reads launch.json (`LaunchJsonDebugging`), picks the configuration
   and checks that the workspace is trusted to run programs. `firefox` is not a built-in type, so it goes to the
   extension that claims it: this add-in's `FirefoxDebugConfigurationProvider` (a `DebugConfigurationProvider`
   contribution; the generated manifest has a `DebugConfigurationProvider` codon with `types="firefox"`). The provider
   runs in the add-in host process.
2. The provider gets the whole entry as JSON with its variables expanded (`DebugConfigurationContext`) and builds a
   `DebugAdapterLaunch` (`FirefoxLaunch.Create`): Node (`NodeLocator`: `OD_NODE_BIN`, PATH, Homebrew, nvm, Volta) runs
   `FirefoxDebugAdapter/adapter.bundle.js` beside the add-in. The launch arguments are the entry, plus:
   - `name`, `type` and `request` set again: the adapter reads `request` from its arguments and attaches without it.
   - `file` as a full path; `webRoot` as a full path only for a `url` page (the adapter refuses a `webRoot` without a `url`).
   - `firefoxExecutable` from `FirefoxExecutableLocator` (`FIREFOX_PATH`, then the installed browsers) unless the entry names
     one (a path, or the adapter's own `stable`, `developer`, `nightly`).
   - `port`, a free port, unless the entry names one: the adapter's default, 6000, would collide with a second IDE.
   - `timeout` 30 seconds unless the entry names one: the adapter's default, 5, is about what a fresh Zen profile takes
     (3.8 s measured).
3. `Shell().StartDebugAdapterAsync` hands it to the IDE's generic DAP session (the one Python's debugpy also uses):
   breakpoints in script, TypeScript and page files, Continue, Step, Stop, the current line, Call Stack, Locals and Watch.

The adapter starts the browser with `-start-debugger-server <port> -no-remote` and a temporary
`vscode-firefox-debug-profile-*` profile, so it runs beside a browser the user has open; Stop closes it and deletes the
profile. Without `reAttach`, which nothing sets, nothing outlives the session.

## Requirements and limits

- An OpenDevelop with launch.json debug configuration providers (not in a release yet), Node.js, and a Firefox-family browser.
- Only `"request": "launch"`; an `attach` configuration is refused with a message.
- A breakpoint on code that runs while the page first loads may be missed on the first run, because the adapter sets
  breakpoints once the page has started loading (its own README says so); reload the page.
- Blazor WebAssembly's .NET debugging stays Chromium only: the .NET 11 debug proxy still contains a Firefox mode
  (`FirefoxMonoProxy`), but Microsoft documents only Chrome and Edge, and OpenDevelop's Blazor path speaks CDP.

## The vendored adapter

`src/FirefoxDebugAdapter/` holds the npm package `firefox-debugadapter`, unchanged and MIT licensed; `SOURCE.md` there
records the version, the registry URL, the integrity and how to update it. The build copies it beside the add-in.

## Tests

- `FirefoxDebugger/tests`: the launch arguments, the provider's type, and the payload beside the assembly
  (`./build.sh FirefoxDebugger/tests/FirefoxDebugger.Tests.csproj`, then run `FirefoxDebugger.Tests` from its output).
- `tests/IntegrationTests/FirefoxDebuggerTests`: the packed add-in in the IDE; F5 stops at a page breakpoint with its
  locals and Stop closes the debug browser. Skips without Node or a Firefox-family browser. Verified on macOS ARM64 with
  Zen 1.26b, while another Zen was open.

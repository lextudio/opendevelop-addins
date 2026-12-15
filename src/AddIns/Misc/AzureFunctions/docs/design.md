# Azure Functions add-in for .NET developers: research and design

Status: phase 1 is implemented (`addins.txt` entry, unit and integration tests against a canned `func`); it has not been run
against a real Core Tools or Azurite, and nothing is proposed upstream yet (`CONTRIBUTING.md` requires a "New add-in
proposal" first). Research date: 2026-12-15, from Microsoft Learn, GitHub and NuGet. Learn pages show no publication date;
the dates given are the `updated_at` of the page metadata. Nothing was installed or run (no `func`, no Azurite, no Docker, no
Azure account).

Items marked **[unverified]** were not confirmed from a primary source. Items marked **[inference]** are the author's conclusions.

## 1. Summary and recommendation

- Scope the add-in to what the request names: **create an Azure Functions project (C#, isolated worker) and test it locally**.
  Deploying to Azure is a later phase.
- Recommended shape, the same as the Google Cloud add-in: an out-of-process `OpenDevelop.Extensibility` add-in that **wraps the
  user's own Azure Functions Core Tools (`func`)** and, for storage, **Azurite**. The add-in never reimplements the Functions host
  and never ships Microsoft binaries.
- **Emulators: only Azurite is free and open source (MIT).** The Service Bus and Event Hubs emulators are free for development
  and test but are Microsoft-licensed closed software that needs Docker; the Cosmos DB vNext emulator is free to use and its
  license is not stated on its documentation page. Details in section 3.
- The gap is real: VS Code and Visual Studio have first-party Functions tooling; OpenDevelop has none. **[inference]**
- Largest risks: dependency on four external programs (`func`, .NET SDK, Azurite/Node or Docker, optionally `az`), Core Tools
  version drift, debugging an out-of-process worker, and the repository rule that maintainers must be able to maintain an
  add-in without a paid service.

## 2. What exists and what Functions needs locally

| Fact | Source (updated_at of the page) |
|---|---|
| Core Tools is MIT licensed. Install: `brew tap azure/functions` + `brew install azure-functions-core-tools@4`; winget `Microsoft.Azure.FunctionsCoreTools`; npm `azure-functions-core-tools@4`; choco; APT `azure-functions-core-tools-4`; or a release zip. | https://github.com/Azure/azure-functions-core-tools (no date); https://learn.microsoft.com/azure/azure-functions/functions-run-local (2026-11-09) |
| Create and run: `func init MyProj --worker-runtime dotnet-isolated [--target-framework net10.0]`, `func new --template "Http Trigger" --name MyHttpTrigger`, `func start`. Default URL `http://localhost:7071/api/<name>`; test with `curl`. | functions-run-local (2026-11-09) |
| Isolated worker model supports .NET 8, 9, 10 and 11 (11: C# only) and .NET Framework 4.8 on Functions 4.x. The **in-process model's support ended on 2026-11-10**, so a new project must be isolated. | https://learn.microsoft.com/azure/azure-functions/dotnet-isolated-process-guide (2026-11-09) |
| The isolated project SDK is `Azure.Functions.Sdk` (NuGet 1.1.0); with Core Tools installed, `dotnet run` starts the Functions host. Packages `Microsoft.Azure.Functions.Worker` 2.52.0. | dotnet-isolated-process-guide; NuGet (checked 2026-12-15) |
| Minimal isolated HTTP function: `[Function("HttpFunction")] ... [HttpTrigger(AuthorizationLevel.Anonymous, "get")] HttpRequest req` returning `IActionResult`; `Program.cs` uses `new HostBuilder().ConfigureFunctionsWebApplication()...Build().Run()`. | https://learn.microsoft.com/azure/azure-functions/functions-bindings-http-webhook-trigger (2026-10-23); migrate-dotnet-to-isolated-model (2026-11-09) |
| VS Code: `Azure Functions: Create New Project...`, `Create Function`, F5 debug (the same as `func start` plus build tasks and an attached debugger), Deploy. Core Tools is needed for local run and debug, **not** for creating or publishing. | https://learn.microsoft.com/azure/azure-functions/functions-develop-vs-code (2026-11-17) |
| Visual Studio 2022 with the Azure development workload: Azure Functions template, F5 starts `func.exe` (port usually 7071), publish by ZIP deployment. | https://learn.microsoft.com/azure/azure-functions/functions-develop-vs (2026-11-09) |
| `func azure functionapp publish <APP>` deploys to an existing app (Run-From-Package by default; remote build on Linux). Whether `az login` is required is not stated on the page; `--access-token` exists. | https://learn.microsoft.com/azure/azure-functions/functions-core-tools-reference (2026-11-17) |
| `dotnet new` templates exist as the NuGet package `Microsoft.Azure.Functions.Worker.ProjectTemplates` (4.0.5779, `requireLicenseAcceptance=true`, license given only as a Microsoft fwlink). The Learn pages read do not use it. | NuGet nuspec (checked 2026-12-15) |
| Azure CLI is MIT licensed. | https://github.com/Azure/azure-cli (no date) |

Not confirmed: the exact keys `local.settings.json` needs (`AzureWebJobsStorage`, `FUNCTIONS_WORKER_RUNTIME`) were not in the
text read **[unverified]**; the debugger attach procedure for the isolated worker (the Learn text read covers only .NET
Framework 4.8: `func host start --dotnet-isolated-debug`, then attach to the worker process) **[unverified]**.

## 3. Emulators: which are free and open source

| Emulator | Free | Open source | Needs | Source |
|---|---|---|---|---|
| **Azurite** (Blob, Queue, Table; Table is marked preview) | Yes | **Yes, MIT** | Node (`npm install -g azurite`), Docker, or the VS Code extension `Azurite.azurite`; ports 10000/10001/10002 | https://github.com/Azure/Azurite; https://learn.microsoft.com/azure/storage/common/storage-use-azurite (2026-11-26) |
| **Cosmos DB vNext (Linux) emulator** (NoSQL API, gateway mode; no authentication enforcement) | Yes, no subscription needed | **Not stated** on its Learn page; the repo `azure-cosmos-db-emulator-docker` shows MIT, apparently for the scripts (LICENSE not read) **[unverified]** | Docker; ports 8081, 1234, 8080 | https://learn.microsoft.com/azure/cosmos-db/emulator-linux (2026-12-04); GitHub repo |
| **Service Bus emulator** | Yes, for developer/test use | **No.** "available under the Microsoft Software License Terms"; the installer repo's scripts are MIT, the emulator and its SQL backend are under separate terms | Docker, 2 GB RAM, 5 GB disk; also starts a SQL Server container | https://learn.microsoft.com/azure/service-bus-messaging/test-locally-with-service-bus-emulator (2026-08-28) |
| **Event Hubs emulator** | Page says it removes cloud costs (does not say "free") | **No.** Scripts MIT, emulator under separate terms (EULA not read) | Docker; also starts Azurite | https://learn.microsoft.com/azure/event-hubs/overview-emulator (2026-11-26); GitHub installer repo |

So the premise "Microsoft's emulators are free and open source" holds for **Azurite only**. The others are free to use but not
open source, and each needs Docker. The add-in must not bundle or redistribute any of them (CONTRIBUTING: third-party parts must
allow shipping with an MIT add-in, and the add-in "must not link to or load GPL code"; a separate program across a process
boundary may have its own license). Core Tools and Azure CLI are MIT but are still better left to the user's installation.
Azurite does not support Azure Files or Data Lake Storage Gen2, and "support for durable functions requires tables".

Functions' own need: most triggers (queue, blob, timer, durable) need `AzureWebJobsStorage`; **[inference]** pointing it at
Azurite (`UseDevelopmentStorage=true`) is the usual local setup, but this was not in the text read **[unverified]**. HTTP-only
functions do not need storage for the trigger itself. **[inference]**

## 4. Proposed scope

### Phase 1 (local create and test)
- **Environment panel** (Tools > Azure Functions): detects `func` (override variable `OD_FUNC`, PATH, known install locations),
  its version, the .NET SDK, Azurite (npm `azurite`, or a running listener on 10000-10002), Docker presence; each gap shows the
  exact install command for the user's OS. Same locator/status pattern as the Google Cloud add-in.
- **New project**: a "Functions app (isolated worker)" template in New Project that runs `func init --worker-runtime
  dotnet-isolated --target-framework <chosen>` and `func new --template "Http Trigger"` in the chosen folder, instead of
  copying Microsoft templates. Offer net8.0/net10.0 (and net11.0 later) as the picker, since the supported set moves.
- **New function**: command in the project context menu that lists `func new --list` templates and runs `func new`.
- **Run locally**: start `func start` in the integrated terminal (or an Output channel), show the function URLs it prints, and a
  "Call" action for HTTP triggers (GET/POST with a body, like the HttpClient add-in).
- **Local storage**: a button that starts Azurite in a terminal (`azurite --silent --location <dir>`) and offers to set
  `AzureWebJobsStorage` to `UseDevelopmentStorage=true` in `local.settings.json` (only that key; never other settings).
- **Debug**: attach OpenDevelop's .NET debugger to the isolated worker process the host starts. Needs a spike: the worker's PID
  must be discoverable (Core Tools prints it, or find the child of `func`); not read from any source **[unverified]**.

### Not in phase 1 (decided)
- Deploying (`func azure functionapp publish`), Azure sign-in, Application Insights, Function App browsers. Deployment would reuse
  the CLI-first pattern: the user runs `az login`; the add-in shows the command and runs it in the terminal.
- The Cosmos DB, Service Bus and Event Hubs emulators: link to their docs in the environment panel; no Docker orchestration.
- Durable Functions tooling, Logic Apps, Container Apps functions.

### Never
- No credential, connection string with a real key, or `local.settings.json` secret is read, displayed or logged; the add-in
  writes only the storage key above, after a prompt.

## 5. Architecture

- `src/AddIns/Misc/AzureFunctions/`, an out-of-process `OpenDevelop.Extensibility` extension with a Remote UI window, like
  `ContainerManager` and `GoogleCloud`. **[inference]** This keeps WPF out of it.
- `FuncLocator`, `FuncService` (serialized, time-limited process calls; `func --version`, `func new --list`), `FuncCommands`
  (validated operands: template names and project names only match a safe character set), `AzuriteService` (probe ports, start
  in terminal), `FunctionsProject` (reads the `.csproj`/`host.json`/`local.settings.json` key names only).
- Long-running things (`func start`, `azurite`) go to the integrated terminal through `OpenTerminalAsync` so the user sees and
  stops them; the add-in does not own those processes, which means no exit code. The same limitation as the Google Cloud deploy.
- Template listing comes from the user's `func`, so it follows Microsoft's changes without a release of this add-in.

## 6. Tests

- Unit tests behind a fake command runner for locator, command validation, `func new --list` parsing, and the
  `local.settings.json` key edit (no secret read).
- A canned `func` script (as in `GoogleCloudTests`) for the IDE journey: environment panel, New function list, run output.
- A real-`func` test, skipped unless `OD_FUNC` names one: `func init` + `func new` + `dotnet build` + `func start` + an HTTP
  call, in a temp directory, killing the host afterwards. Needs the .NET SDK and Core Tools only (no Azure account).
- A real-Azurite test, skipped unless Azurite is installed: start, probe the three ports, stop.
- Verified by hand on 2026-12-15 (macOS arm64, Core Tools 4.17.0 from the GitHub release zip, Azurite from npm, no Azure account):
  `func init --worker-runtime dotnet-isolated --target-framework net10.0` and `func new --template "Http Trigger" --name Function1`
  work; the generated `local.settings.json` already has `AzureWebJobsStorage=UseDevelopmentStorage=true`; `func start` with Azurite
  running serves `GET /api/Function1` ("Welcome to Azure Functions!"). `RealFuncTests` covers init and new (skipped without `OD_FUNC`).
  Each real `func init` / `func new` takes about 30-35 s of CPU (arm64 Mac), with output captured and stdin closed; the window says
  so. All four offered templates (Http, Timer, Queue, Blob) were created this way.
- Verified 2026-12-15 (integration journey `AzureFunctions_StartAzurite_AndRunATimerFunctionAgainstIt`, real Core Tools 4.17.0 and Azurite from npm): **Start Azurite** in the window opens ports 10000-10002, and a project with a Timer function then runs: `/admin/host/status` reports `Running` with no errors. Control: with no Azurite, `func start` of a project with storage-backed functions fails at startup with "Connection refused (127.0.0.1:10000)".
  Journey `AzureFunctions_RunAQueueFunction_ThatConsumesAMessageFromAzurite` goes further: a message is put in `myqueue-items` through Azurite's REST API (shared key of the public emulator account), the Queue-trigger project is run from the window, and the message is taken from the queue with nothing in the poison queue.

## 7. Risks

| Risk | Plan |
|---|---|
| Core Tools or `func new --list` output changes | Parse tolerantly, show gcloud-style raw message on failure, capture a real sample into a test (done for gcloud) |
| Four external installs make first run painful | The environment panel shows one exact command per gap; nothing installs automatically |
| Isolated worker debugging is unproven | Spike before promising it; ship run-without-debugger first |
| Emulator licenses (Service Bus, Event Hubs, maybe Cosmos) are not open source | Never bundle; link only; state it in the panel |
| Not yet proposed upstream | `CONTRIBUTING.md` requires the proposal and an answer before a pull request |
| Overlap with the Google Cloud add-in's patterns | Share nothing at first; extract a common locator/runner only if a third CLI add-in appears |

## 8. Open questions

1. Is a new project better created by `func init`/`func new` (follows Microsoft, needs Core Tools) or by the
   `Microsoft.Azure.Functions.Worker.ProjectTemplates` package (works without Core Tools, but its license is only a fwlink and it
   requires license acceptance)? Recommended: `func`.
2. Should phase 1 include the "Call" HTTP action, or hand the URL to the HttpClient add-in?
3. Is Docker-based Azurite acceptable, or only the npm one?
4. Which TFMs to offer (net8.0, net10.0, net11.0), given the in-process end on 2026-11-10 and .NET 8's own end of support?
5. Does the Cosmos DB vNext emulator's LICENSE allow redistribution? Not needed unless a Cosmos integration is wanted.
6. May the add-in assume the user installs Core Tools, or is a guided installer wanted? Needs the Core Tools install licensing
   (MIT) and per-OS package managers read again before any installer.

## 9. Sources not read, or read only in part

The `dotnet-isolated-process-guide` local-debugging section and the Azurite page's Functions connection-string text were read only
through a summary. The Event Hubs emulator EULA, the Cosmos emulator LICENSE and the Azure CLI LICENSE text were not read.
GitHub pages carry no dates. Everything above that depends on them is marked **[unverified]**.

## 10. Relationship to Container Manager (read from `src/AddIns/Misc/ContainerManager`, 2026-12-15)

What Container Manager is today: an `OpenDevelop.Extensibility` add-in that drives **Apple's `container` CLI (macOS)** and **WSL
containers (Windows, `wslc`)**. It lists/starts/stops/kills/deletes containers, pulls and deletes images, runs a container from a
form (`RunOptions`: image, name, `host:container` ports, `KEY=value` environment, `host:container` volumes, CPUs, memory, command),
builds images, and opens a shell or logs in the integrated terminal. It has **no Docker runtime, no Linux runtime, no
compose/multi-container support, no network creation, no env-file, no health checks** (searched the sources for these).

What that means for the Azure add-in:

| Piece | Fits Container Manager? |
|---|---|
| Azurite (one image, three ports) | Yes: `mcr.microsoft.com/azure-storage/azurite`, ports 10000-10002, a volume for data. |
| Cosmos DB vNext emulator (one image, NoSQL, ports 8081/1234/8080, ARM64 native) | Yes, as a single container. |
| Service Bus emulator | **No** as it stands: the installer starts the emulator plus a SQL Server container together with a mounted config file and a shared network; Container Manager cannot orchestrate two containers. The SQL Server image is x64, which on Apple silicon would run emulated **[unverified]**. |
| Event Hubs emulator | **No** as it stands: it needs Azurite beside it (two containers). |
| `func`, the .NET SDK, project creation, `func start` | Unrelated to containers. |

Recommendation **[inference]**: do not build the Azure add-in *on top of* Container Manager, and do not make Functions depend on
a container runtime. Azurite is also an npm package, so the Functions add-in can start it directly with Node and works on
Linux, where Container Manager has no runtime. Reuse Container Manager for the optional part:

1. **Presets in Container Manager** (a small, generic feature, useful beyond Azure): a "New from preset" list with Azurite and the
   Cosmos DB vNext emulator (and later Postgres, Redis, SQL Server...), each a prefilled `RunOptions` plus the connection string
   to copy. Nothing Azure-specific is hard-coded beyond the preset data.
2. The Azure Functions panel detects Azurite however it runs (npm process or container listening on 10000-10002) and, when it is
   missing, offers both commands: `azurite` in a terminal, or "open the Azurite preset in Container Manager".
3. Multi-container emulators (Service Bus, Event Hubs) wait for a compose-like feature in Container Manager (several containers,
   a shared network, mounted files, a readiness probe). Until then the Azure add-in only links to their setup pages.

Open: how one extension asks another to open a tool window or run a command. The extensibility API read so far (the Google Cloud
and Container Manager sources) has no cross-extension call **[unverified]**; the fallback is the plain command text shown to the
user, or compiling the shared runtime classes into both add-ins by source link, as the WinUI add-in already does for host code.

## Where the tools are (Tools > Options > Tools > Azure Functions)

An environment variable is not a user interface, so the tool locations are options: a path field with Browse and a line saying what
the automatic search finds. Precedence: the path chosen in Options (used alone: a path that does not exist is reported, never silently
replaced by another install), then `OD_FUNC`, then PATH, then the usual install locations. The page writes its settings when the dialog is
accepted; the window reads them on every refresh. Covered by unit tests (service with a chosen path) and an integration journey that
saves a path through the real options page and sees the window use it over `OD_FUNC`.

## 11. Debugging the isolated worker (researched 2026-12-15)

What was run (integration test `AzureFunctionsDebugTests`, real Core Tools 4.17.0, Azurite, OpenDevelop 6.0.0 on macOS arm64): with
`func start --dotnet-isolated-debug --verbose`, the isolated worker process waits for a debugger. The IDE's own attach
(`SD.Debugger.AttachAsync`, what **Debug > Attach to Process** does; DevFlow `od.debug.attach`) connected to it, a breakpoint on the
`LogInformation` line of an HTTP function was hit by an HTTP call (`od.debug.location` reported the file and line), and **Continue**
let the call return 200. The test needs only `func` itself to create the project.

Facts that shape the design:

- **The worker's process id cannot be read from func's output before the attach.** The line "Azure Functions .NET Worker (PID: n)
  initialized in debug mode. Waiting for debugger to attach..." comes through the worker's gRPC log, which exists only once the worker has
  connected, and it connects after the debugger is attached. The worker is a child process of the func host:
  `dotnet <app>.dll --host 127.0.0.1 --port <p> --workerId <guid> --requestId <guid> --grpcMaxMessageLength ...`. Find it by parent id.
- **The host waits about a minute for the worker** (`ProcessStartupTimeout` 00:01:00), then starts another worker and, after the
  retry count, recycles itself. The attach has to follow the start closely, and a worker that restarts has a new process id.
- **The host listens a moment after the worker is released** (a few hundred milliseconds after the attach): a first request may be refused.
- With 4.17.0, `func start` against an isolated project prints "Running 'func start' directly against a .NET Isolated project may not
  correctly load function extensions. Use 'dotnet run' instead". The functions of the journeys all loaded with `func start`; the hint
  is about extensions and is a reason to try `dotnet run` for **Run** before 1.0.
- A breakpoint matches only when the project was built from the folder that holds the source (a copy of `bin` and `obj` made elsewhere
  keeps the old source paths in the symbols).

Extension API (added 2026-12-15, OpenDevelop commit `11b9db5d1d`, not in the installed 6.0.0): `Shell().AttachDebuggerAsync(processId, ct)`
(ODEXT003) attaches the IDE's debugger to a process and returns when it has attached; it throws `InvalidOperationException` when the
IDE is already debugging or has no debugger. It takes a process id only: finding the worker by parent id stays in the add-in (`ps`),
because that is Azure-specific and needs no IDE help. Still missing, and not needed for this: reading the output of the terminal the
add-in opens.

Plan for **Run (debug)** (not built yet; it needs an IDE build that has the API, so the add-in must probe for it and hide the button on
older hosts):
1. Start `func start --dotnet-isolated-debug --verbose` as a child process of the add-in, output into an Output channel (the terminal
   would hide the process id from the add-in).
2. Poll `ps -axo pid,ppid,command` for the child of that process that matches `dotnet <app>.dll ... --workerId`, for at most 50 s
   (inside the host's one-minute window).
3. Call `AttachDebuggerAsync(workerPid)`; retry once if the worker was recycled (new pid).
4. On Stop, kill the host process tree and stop the debugger.
Windows needs a different process listing (`Win32_Process` through WMI or `wmic`); only macOS is verified.


## 12. Publishing to Azure (planned, 2026-12-15)

Scope of the first version: choose a target, confirm, publish, show the result. Not CI/CD, not containers, not slot swaps.
- **Commands (Azure CLI and Core Tools, nothing else):** `az account show` / `az login` (the user logs in; the add-in never runs
  `az login` for them and never reads tokens), `az functionapp list --query "[].{name:name,resourceGroup:resourceGroup,state:state}"`
  to offer targets, `func azure functionapp publish <app>` to publish. All **[unverified]** against real output until run once on a
  real subscription.
- **Safety:** workspace must be trusted; a confirmation dialog names the subscription, resource group and app that will be
  overwritten; operands validated like the other commands (no leading `-`, no shell metacharacters); no `print-access-token`.
- **Where it runs:** the Google Cloud and AWS add-ins use the integrated terminal (the user answers the tool's questions there; the
  add-in learns nothing about the result). Running in the add-in's own process would show the exit code and the app URL but takes the
  questions away. Decide per tool; the first version here may use the terminal too, like the other two. No new extension API is needed for this version; revisit a "run a process and stream
  its output" API only if several add-ins need it (a public API is hard to take back).
- **Testing:** unit tests for command construction and validation; an integration test with a fake `az`/`func` that records its
  arguments (journey up to the confirmation dialog and the exact command line). A real publish needs a subscription and creates a
  billable resource: it is a manual check, not an automated test, and the manual page must say so.
- **Needs:** `az` location in Options (`AzureFunctions.AzPath`, same rules as the func path).

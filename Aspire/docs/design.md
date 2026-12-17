# Aspire add-in: design

Status: phases 1 and 2 (2026-12-16). Phase 2 needs an OpenDevelop with `ProjectLauncher` (later than 6.0.0-rc4). The facts below were checked by running Aspire CLI 17.0.2 on macOS arm64 without a container runtime.

## 1. What it does

Aspire starts a set of services from one C# project, the AppHost. The add-in wraps the user's own `aspire` CLI:

- **Start with Aspire, two ways.** *File > New Aspire App...* creates the starter solution (`aspire new aspire-starter`) and opens it.
  *Add Aspire Support...* on a solution or a web project creates an AppHost (`aspire init`), names the chosen projects in it, adds it to the
  solution and makes it the startup project. If there is an AppHost already, only the chosen projects are added to it.
- **F5 and Ctrl+F5 on the AppHost** run it and its .NET services from the IDE, one of them under the debugger (section 4).
- **The Aspire window** (Tools > Aspire): run and stop the AppHost, its resources with state, health and endpoints, start, stop, restart or
  rebuild one, follow its logs, open it or the dashboard in the browser, attach the debugger to a .NET project, add an integration
  (`aspire add`), and check the environment (`aspire doctor`).
- **Tools > Options > Tools > Aspire**: where the CLI is. Otherwise `OD_ASPIRE`, `PATH` and the usual install locations are tried.

It does not change the user's service projects. ServiceDefaults (health checks, telemetry) needs an edit to each `Program.cs`, so it is left out
of *Add Aspire Support* for now, and which service calls which (`WithReference`) is left to the user.

## 2. Rules

- **Secrets.** `aspire describe` prints every resource's whole environment, with whatever the user's shell holds. `AspireJson` reads named fields
  only, and no message or log contains the text it was given. The dashboard address has a login token: it is opened, never shown.
- **System settings.** Without `--non-interactive`, `aspire run` first asks macOS to trust the development certificate, with a password prompt, and
  waits for the answer. *Run* is therefore non-interactive: the CLI only warns, and trusting (`aspire certs trust`) stays the user's decision.
- **SDK.** Every call gets `DOTNET_ROOT` and `PATH` of the SDK chosen in Tools > Options > .NET SDK, and none of the IDE's MSBuild variables.
- **Trust.** Nothing runs for an untrusted folder.

## 3. Facts the code relies on

- `aspire init` does not add the project to the solution, and cannot choose between several solution files non-interactively.
- An AppHost is recognized by the package `Aspire.Hosting.AppHost`, the older `Aspire.AppHost.Sdk`, or `IsAspireHost`.
- With the package `Aspire.Hosting.Dotnet`, projects are named by path (`AddDotnetProject`). Older AppHosts use `AddProject<Projects.X>` and a
  project reference; the add-in writes whichever fits.
- `aspire describe --follow --format Json` prints one resource per line, the current state first, ends when the AppHost stops, includes helpers
  named `__...` (hidden here), and shows an empty state for a moment during a restart (ignored here).
- `executable.pid` is the service's own process, so attaching the debugger to it works.
- `aspire doctor` exits with 1 when a check fails and still prints the result.

## 4. F5

`AspireLauncher` takes over the start of a project with `Aspire.Hosting.AppHost` or `Aspire.AppHost.Sdk`. `AspireRun` starts the AppHost as a
project session of the IDE, without the CLI, and `IdeEndpoint` is the IDE's side of Aspire's IDE execution protocol: for each .NET service the
orchestrator (DCP) asks it (`PUT /run_session`) instead of starting the service itself, and the IDE starts that project. Containers and other
programs stay with DCP.

- **Who is debugged.** Every service that has a breakpoint or uses a library that has one, and the AppHost when it has one; or only the
  project chosen with *Debug This Project on F5* in the window's context menu. With no breakpoint nothing is debugged, and the window says
  so. A service that is restarted is debugged again. Each service has a debug session of its own, and while one is stopped the others run;
  the IDE's Processes window lists them and chooses the one the other debugger windows show.
- **Which profile.** Aspire names it with each request; its variables win over the profile's. Without a name no profile is used, not the IDE's.
- **The endpoint** listens on `localhost` only, on a free port, and answers 401 without the token made for this run.
  `DEBUG_SESSION_PORT` must be `localhost:<port>`: a bare port breaks the dashboard.
- **Stop** (Shift+F5) ends the AppHost and every service. After the AppHost was killed, DCP needs some seconds to notice and to clean up.
- **A service outside the solution**, or a single C# file, is run with `dotnet run` and never debugged.
- **Output.** The AppHost's goes to the Output pad's *Aspire* category, with the dashboard's login token cut out. When the AppHost itself is
  debugged, the IDE's Debug output also shows it, and that has the token as the AppHost printed it.
- The browser is not opened; the window has a button for the dashboard.

## 5. Later

Not planned: an own dashboard, deployment, AppHosts in other languages.

## 6. Tests

`Tests/` covers parsing, wiring, command lines, the service, the choice of what is debugged, and the endpoint over real HTTP and a web socket. `tests/IntegrationTests/AspireTests.cs` runs the installed IDE: with a canned `aspire`
always, and with a real one when `OD_ASPIRE` names it (both ways to start, run, attach at a breakpoint, stop; F5 with a breakpoint in a service, in two, and in the AppHost, a restart under the debugger, Ctrl+F5).

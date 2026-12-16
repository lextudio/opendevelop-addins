# Aspire add-in: design

Status: phase 1 (2026-12-16). The facts below were checked by running Aspire CLI 17.0.2 on macOS arm64 without a container runtime.

## 1. What it does

Aspire starts a set of services from one C# project, the AppHost. The add-in wraps the user's own `aspire` CLI:

- **Start with Aspire, two ways.** *File > New Aspire App...* creates the starter solution (`aspire new aspire-starter`) and opens it.
  *Add Aspire Support...* on a solution or a web project creates an AppHost (`aspire init`), names the chosen projects in it, adds it to the
  solution and makes it the startup project. If there is an AppHost already, only the chosen projects are added to it.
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

## 4. Later phases

2. **F5.** The IDE offers Aspire's IDE execution protocol (`DEBUG_SESSION_PORT`, which must be `localhost:<port>`; a bare port breaks the dashboard),
   so that breakpoints work from the first line of a service. It needs a host API that starts a project with an environment and a profile.
3. **Several services debugged at once**, which needs a debugger with more than one session.

Not planned: an own dashboard, deployment, AppHosts in other languages.

## 5. Tests

`Tests/` covers parsing, wiring, command lines and the service. `tests/IntegrationTests/AspireTests.cs` runs the installed IDE: with a canned `aspire`
always, and with a real one when `OD_ASPIRE` names it (both ways to start, run, attach at a breakpoint, stop).

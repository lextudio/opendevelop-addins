# Google Cloud add-in for .NET developers: research and design

Status: Phase 1 is implemented and committed locally (section 10). It is listed in `addins.txt` with runner `none` and in the
README as not released, so it builds and packs locally only; it has not been proposed upstream yet (`CONTRIBUTING.md`).
Research date: 2026-12-11. Every web fact below was read on that date; "no date shown" means the page carries no
publication or update date. Nothing was run: no `gcloud` install, no login, no account, no cloud resource.

Items marked **[unverified]** could not be confirmed from a primary source during this research and must be checked
before they become a commitment. Items marked **[inference]** are conclusions drawn by the author, not statements of a source.

## 1. Summary and recommendation

- Google's own Visual Studio tooling for Google Cloud is gone (deprecated 2026-03-02, shut down 2026-04-02, source archived),
  and Google's stated replacement is the `gcloud` CLI and the client libraries, not another IDE plugin. The Cloud Code
  VS Code repository was archived on 2026-04-27 while its docs and Marketplace page show no deprecation. There is therefore
  no maintained Google-made .NET-oriented IDE integration to copy or to be compatible with, and room for a small add-in.
- Recommended shape: an **out-of-process** `OpenDevelop.Extensibility` add-in (like ContainerManager) that wraps the user's
  installed `gcloud` CLI for authentication state, deployment and logs, with a Remote UI tool window. Sign-in is always done
  by the user in the integrated terminal (`gcloud auth login`, `gcloud auth application-default login`). The IDE never sees a
  password, a refresh token or an access token.
- **Decision (after review): a small add-in, not a large one.** Scope is only: environment status with sign-in guidance,
  deploy the active project to Cloud Run, recent logs, and one project template. Client-library browsers, emulators,
  Cloud Run functions tooling and GKE helpers are **not planned**; section 6 lists them as options to reconsider only if
  users ask. Reason: section 3 shows every .NET compute target is a container or a source build handed to a platform, client
  libraries are plain NuGet packages that need no IDE support, and Google itself moved users to the CLI.
- Largest risks: `gcloud` JSON/command drift and no parallel-call support, no redistributable `gcloud`, Windows `gcloud.cmd`
  launching, and the repository rule that maintainers must be able to maintain the add-in without a paid service
  (`CONTRIBUTING.md`).

## 2. Current state of the tools

### 2.1 Google

| Product | Finding | Source (read 2026-12-11) |
|---|---|---|
| Cloud Tools for Visual Studio | Source repo archived by owner 2025-05-16, read-only. License Apache-2.0. README: builds with VS 2017, needs Cloud SDK >= 174.0.0, "depends on the Cloud SDK for certain functionality". 1,022 commits, no releases listed, last commit date not shown. | https://github.com/GoogleCloudPlatform/google-cloud-visualstudio |
| Cloud Tools for Visual Studio, status | Deprecated 2026-03-02, shutdown 2026-04-02, removed from distribution, not installed by default since April 2025. Replacement guidance: gcloud CLI or client libraries (Cloud Code is not named). | https://docs.cloud.google.com/tools/deprecations (no date shown); https://docs.cloud.google.com/tools/visual-studio/docs/release-notes (no date shown) |
| Cloud Tools for Visual Studio, features | Not verified from a primary source: Explorer, App Engine/Compute publish, Secret Manager/Pub/Sub/Storage browsers, Logging viewer, VS 2022 support. The docs how-to page was not opened. **[unverified]** | https://docs.cloud.google.com/tools/visual-studio/docs/how-to (not read) |
| Cloud Tools for PowerShell | Deprecated 2026-01-14, shutdown 2026-02-16; use gcloud in PowerShell. | https://docs.cloud.google.com/tools/deprecations |
| Cloud Tools for Android Studio | Shut down 2025-09-04, replaced by Cloud Code for IntelliJ. | same page |
| Cloud Code (docs) | IDE extension for Kubernetes and Cloud Run apps with samples, debugging, Gemini Code Assist. IDEs: VS Code, IntelliJ, Cloud Shell. Lists .NET Core for VS Code and Cloud Shell; IntelliJ .NET support unclear. Cloud Run in all three, Cloud Run functions in VS Code and Cloud Shell. No deprecation notice on the page. | https://docs.cloud.google.com/code/docs (no date shown) |
| Cloud Code for VS Code, Marketplace | Version 2.43.0, about 2.2 M installs, no deprecation notice, no update date; changelog newest entries seen in search results are from Feb 2025 (stale-looking). | https://marketplace.visualstudio.com/items?itemName=GoogleCloudTools.cloudcode |
| Cloud Code for VS Code, repo | Archived by owner 2026-04-27, read-only; 186 commits, no releases; license type not shown. **Contradicts** the docs and Marketplace page above; no official explanation found. | https://github.com/GoogleCloudPlatform/cloud-code-vscode |
| Cloud Code for IntelliJ, repo | Apache-2.0, not archived, described as docs-and-issues repository (so probably not the full source). | https://github.com/GoogleCloudPlatform/cloud-code-intellij |
| Cloud Code Cloud Run emulator | A search result says Cloud Code for VS Code has a built-in Cloud Run emulator; the page was not read. **[unverified]** | https://docs.cloud.google.com/code/docs/vscode/features (not read) |
| Gemini Code Assist | Per a search snippet, consumer tiers stopped being served by IDE extensions from 2026-06-18. **[unverified]**, not relevant to this add-in's scope. | https://developers.google.com/gemini-code-assist/docs/deprecations (not opened) |

Cloud Code is a Kubernetes/Cloud Run tool for VS Code, IntelliJ and Cloud Shell, not for Visual Studio or Rider, so it
does not cover the "Visual Studio-like" .NET workflow.

### 2.2 AWS and Azure for .NET, for comparison

| Vendor | Product | IDEs | Key features | Source license | Maintenance | Source |
|---|---|---|---|---|---|---|
| AWS | Toolkit for Visual Studio | VS 2019/2022 | AWS Explorer (EC2, S3, DynamoDB, Lambda, CloudFormation), publish to Elastic Beanstalk/Lambda, IAM, SQS/SNS | Apache-2.0 repo (issues only); page also cites the AWS Customer Agreement | Marketplace shows 1.112.0.0 (no date); GitHub releases page shows 1.55.0.0, 2024-07-11. Conflict; last release date **[unverified]** | https://github.com/aws/aws-toolkit-visual-studio; https://marketplace.visualstudio.com/items?itemName=AmazonWebServices.AWSToolkitforVisualStudio2022 |
| AWS | Toolkit for JetBrains | IntelliJ family; Rider **[unverified]** | SAM, Lambda | Apache-2.0 | not archived, release date unverified | https://github.com/aws/aws-toolkit-jetbrains |
| AWS | Toolkit for VS Code | VS Code | SSO/IAM, SAM local Lambda debug, CloudFormation, CloudWatch | Apache-2.0 | not archived | https://github.com/aws/aws-toolkit-vscode |
| AWS | Deploy Tool for .NET | CLI | `dotnet aws deploy` style deployment | Apache-2.0 | not archived | https://github.com/aws/aws-dotnet-deploy |
| AWS | Amazon.Lambda.Templates | `dotnet new` | Lambda blueprints | Apache-2.0 | not archived | https://github.com/aws/aws-lambda-dotnet |
| Microsoft | Azure tools in Visual Studio | VS | browse/provision resources, publish with GitHub Actions, Connected Services with emulators, Functions debugging | closed source | page updated 2026-10-20 | https://learn.microsoft.com/en-us/visualstudio/azure/overview-azure-integration |
| Microsoft | Azure Developer CLI (azd) | CLI | provision and deploy | MIT | not archived | https://github.com/Azure/azure-dev |
| Microsoft | Azure MCP Server | VS Code etc. | AI access to Azure | MIT | not archived | https://github.com/microsoft/mcp |
| JetBrains | Azure Toolkit for Rider | Rider | ASP.NET deploy | **[unverified]** | v4.0 preview announced 2024-05-14; current state unverified | https://plugins.jetbrains.com/plugin/11220-azure-toolkit-for-rider |
| Microsoft | Azure Toolkit for IntelliJ | IntelliJ | Java-focused | **[unverified]** | not archived | https://github.com/microsoft/azure-tools-for-java |

Reading: AWS and Azure keep a maintained IDE toolkit for the IDEs .NET developers use; Google does not, and points users to
the CLI. The common pattern across vendors that survive (azd, AWS Deploy Tool, Google's own deprecation guidance) is a CLI
as the integration surface.

## 3. What Google Cloud supports for .NET today

| Area | Finding | Source |
|---|---|---|
| Cloud Run functions runtimes | dotnet10: deprecation 2028-11-14, decommission 2029-05-14. dotnet8: deprecation 2026-11-10 (already passed), decommission 2027-05-10. dotnet6 decommissioned 2025-11-12. No dotnet9 listed. Dates may be delayed per the page. | https://docs.cloud.google.com/functions/docs/runtime-support (no date shown) |
| Cloud Run functions source deploy | `--source . --function <entry> --base-image dotnet10`; stacks: dotnet10 uses google-24, dotnet8 uses google-22. | https://docs.cloud.google.com/run/docs/runtimes/dotnet (no date shown) |
| Cloud Run services | `gcloud run deploy --source .`; quickstart uses stock `dotnet new web`; a Dockerfile is used when present, otherwise buildpacks. Source deploys need the Cloud Build service account to hold `roles/run.builder`; images go to an Artifact Registry repo `cloud-run-source-deploy`. The buildpack detail comes from a search summary, the page itself was not opened. | https://docs.cloud.google.com/run/docs/quickstarts/build-and-deploy/deploy-dotnet-service (no date shown) |
| App Engine | Flexible supports .NET (buildpacks, example uses .NET 10, latest LTS if `runtime_version` unset). Standard does **not** support .NET (lists Go, Java, Node.js, Python, PHP, Ruby). | https://docs.cloud.google.com/appengine/docs/flexible/dotnet ; https://docs.cloud.google.com/appengine/docs/standard/runtimes (no date shown) |
| GKE, Compute Engine | No .NET-specific page was read. **[unverified]** | none |
| Buildpacks | google-24 (default): .NET 8.x and 10.x, .NET 9 not mentioned. google-22: 6, 7, 8. v1: 3.1, 6, 7, 8 (the older rows were reported by the fetch of the same page and not independently re-read). Repo: Apache-2.0. | https://docs.cloud.google.com/docs/buildpacks/builders (no date shown); https://github.com/GoogleCloudPlatform/buildpacks |
| Client libraries | `googleapis/google-cloud-dotnet`, Apache-2.0. `Google.Cloud.Run.V2` 2.21.0 (2026-11-18, net462 + netstandard2.0); `Google.Cloud.Storage.V1` 5.1.0 (2026-12-03). Packages seen in the repo table: Firestore, Functions V1/V2, ArtifactRegistry.V1, Container.V1 (GKE), ErrorReporting.V1Beta1. The table was read only partly, so SecretManager, PubSub and ResourceManager presence is **[unverified]**. | https://github.com/googleapis/google-cloud-dotnet ; https://www.nuget.org/packages/Google.Cloud.Run.V2 ; https://www.nuget.org/packages/Google.Cloud.Storage.V1 |
| Functions Framework and templates | `functions-framework-dotnet`: Apache-2.0, .NET 8+, not archived. `Google.Cloud.Functions.Templates` 3.0.1 (2025-05-16, net8.0), `dotnet new -i Google.Cloud.Functions.Templates`. No Google Cloud Run `dotnet new` template found; the quickstart uses `dotnet new web`. | https://github.com/GoogleCloudPlatform/functions-framework-dotnet ; https://www.nuget.org/packages/Google.Cloud.Functions.Templates |
| Emulators | Pub/Sub: `gcloud components install pubsub-emulator`, `gcloud beta emulators pubsub start --project=<id>`, `$(gcloud beta emulators pubsub env-init)` sets `PUBSUB_EMULATOR_HOST`; the page says C# clients need code changes (`EmulatorDetection` on the client builders). Firestore, Bigtable, Spanner, Datastore, Cloud Storage and Cloud Run local development were not read. **[unverified]** | https://docs.cloud.google.com/pubsub/docs/emulator (no date shown); https://docs.cloud.google.com/dotnet/docs/reference/Google.Cloud.PubSub.V1/latest/index.html |
| Logging and Error Reporting | Error Reporting recommends `Google.Cloud.Diagnostics.AspNetCore3`, `.AspNetCore`, `.Common`. NuGet: AspNetCore3 5.3.0 and Common 5.3.0, both updated 2025-04-15, no deprecation banner. About 20 months without a release while other packages released in Nov/Dec 2026: looks like maintenance mode **[inference]**. Error Reporting can also infer errors from Cloud Logging entries. `gcloud logging read` and Cloud Run log commands were not checked. **[unverified]** | https://docs.cloud.google.com/error-reporting/docs/setup/dotnet (no date shown); NuGet pages for the two packages |

Cloud Run functions deprecation of dotnet8 and the absence of .NET 9 on both the functions runtime list and the google-24
builder mean the add-in must read supported versions from the project (`TargetFrameworks`) and warn, not hard-code a list.

## 4. Implementation options

### 4.1 `gcloud` CLI

| Topic | Finding | Source |
|---|---|---|
| Platforms | Linux x86_64/Arm64/x86 (tarball, apt, dnf/yum, snap), macOS x86_64/ARM64/x86 (tarball + `install.sh`), Windows 8.1+/Server 2012+ installer. Needs Python 3.11 to 3.15; Linux packages and the Windows installer bundle Python, the macOS installer installs 3.14 if missing. | https://docs.cloud.google.com/sdk/docs/install (no date shown) |
| Release cadence | Release notes list 594.0.1 on 2026-11-21 while the install page says 595.0.0 (unresolved). Releases carry a "Breaking Changes" section: 594.0.0 (2026-11-17) changed `--account`/`--project` override behaviour; 590.0.0 (2026-10-20) removed three components. | https://docs.cloud.google.com/sdk/docs/release-notes |
| Scripting | Use `--format=json` with `--filter`/projections; "the default output for any command may change", error text may change, check exit codes. `--quiet` disables prompts. **Parallel gcloud invocations are not supported** per the page. | https://docs.cloud.google.com/sdk/docs/scripting-gcloud (no date shown) |
| Configuration | `~/.config/gcloud` (macOS, Linux), `%APPDATA%\gcloud` (Windows); `CLOUDSDK_CONFIG` overrides. Named configurations; `CLOUDSDK_ACTIVE_CONFIG_NAME` sets the active one for one process; property env vars follow `CLOUDSDK_<SECTION>_<PROP>`. Setting those on a child process isolates the IDE from the global configuration **[inference]**. | https://docs.cloud.google.com/sdk/docs/configurations (no date shown) |
| Auth | `gcloud auth login` browser flow, `--no-launch-browser`, `--no-browser` (gcloud >= 372.0.0). `gcloud auth print-access-token` gives a roughly 1 hour token; the page warns anyone with file-system access can use stored credentials and prefers Workload Identity Federation over service account keys. | https://docs.cloud.google.com/sdk/docs/authorizing (no date shown) |
| Components | Alpha/beta are separate components; `gcloud components` does not work for apt/yum installs; no deprecation policy stated. | https://docs.cloud.google.com/sdk/docs/components |
| License / redistribution | **[unverified]**. The SDK terms and license pages returned 404 and no source on redistribution was found. Do not bundle `gcloud`. | https://docs.cloud.google.com/sdk/terms (404); https://docs.cloud.google.com/sdk/docs/license (404) |

Not read, so command shape is **[unverified]**: `gcloud config list --format=json`, `gcloud auth list --format=json`,
`gcloud run deploy`, `gcloud run services list --format=json`, Cloud Run log commands, `gcloud logging read`,
`gcloud functions deploy`, `gcloud container clusters get-credentials`, `gcloud projects list`. They are standard commands,
but their JSON field names must be captured from a real install before parsers are written (this research was not allowed to
install `gcloud`).

### 4.2 Application Default Credentials and client libraries

- ADC order: `GOOGLE_APPLICATION_CREDENTIALS`, then the well-known file written by `gcloud auth application-default login`
  (`~/.config/gcloud/application_default_credentials.json`, or `%APPDATA%\gcloud\...` on Windows), then the metadata server.
  The page says service account keys "create a security risk and are not recommended". `gcloud` itself does **not** use ADC;
  the two stores are separate. Source: https://docs.cloud.google.com/docs/authentication/application-default-credentials and
  https://docs.cloud.google.com/docs/authentication/provide-credentials-adc (no date shown).
- Consequence: an IDE can rely on the user running `gcloud auth application-default login` in a terminal; the client
  library then reads the file itself. `GoogleCredential.GetApplicationDefault()` following this chain is expected but the
  `Google.Apis.Auth` page was not fetched. **[unverified]**
- Cloud Run Admin API v2 REST: `GET https://run.googleapis.com/v2/{parent}/services`; listing across all regions with `-` is not
  supported in v2, so a client must iterate regions. Source: https://docs.cloud.google.com/run/docs/reference/rest (no date shown).

### 4.3 Official MCP servers (possible reuse, not a dependency)

- `googleapis/gcloud-mcp`: Apache-2.0, "preview and may see breaking changes", not an officially supported Google product;
  exposes `run_gcloud_command`. https://github.com/googleapis/gcloud-mcp
- `GoogleCloudPlatform/cloud-run-mcp`: Apache-2.0, 643 stars, 318 commits, requires both `gcloud auth login` and
  `gcloud auth application-default login`; `SKIP_IAM_CHECK` defaults to true. https://github.com/GoogleCloudPlatform/cloud-run-mcp
- These are for AI agents. The Chat add-in could use them; this add-in should not.

### 4.4 Licenses of reusable code

| Repo | License | Notes |
|---|---|---|
| googleapis/google-cloud-dotnet | Apache-2.0 | |
| GoogleCloudPlatform/functions-framework-dotnet | Apache-2.0 | |
| GoogleCloudPlatform/google-cloud-visualstudio | Apache-2.0 | archived; built for VS 2017 / WPF, no direct reuse expected |
| GoogleCloudPlatform/cloud-code-vscode | not shown | archived; check before copying anything |
| GoogleCloudPlatform/buildpacks | Apache-2.0 | |
| googleapis/gcloud-mcp, cloud-run-mcp | Apache-2.0 | |

General note, not legal advice: Apache-2.0 packages can be referenced from an MIT add-in if their license text and NOTICE
files are preserved in the package; GPL code must not be linked (`CONTRIBUTING.md`). All the repositories above are
Apache-2.0 apart from the unverified one.

### 4.5 Recommendation

1. **CLI first.** It shares the user's sign-in, matches what Google tells users to do after deprecating its own plugins, and
   fits the ContainerManager pattern (locate tool, run command, parse JSON, show in Remote UI).
2. **Serialize every `gcloud` call** through one queue (parallel use is unsupported), always pass `--format=json` and
   `--quiet`, treat every JSON field as optional, apply a timeout, and surface stderr unchanged.
3. **Client libraries in phase 2**, for read-heavy typed calls that would otherwise spawn many Python processes (Cloud Run
   Admin v2, Storage, Secret Manager). They use ADC, so the IDE still holds no credential. gcloud start-up time was not
   measured or sourced; the benefit is **[inference]**.
4. **Deploy and sign-in run in the integrated terminal** so prompts, browser flows and API-enabling questions stay with the
   user and the IDE never captures credentials. The cost is that the IDE does not learn the exit code (see section 6).
5. **Never** call `gcloud auth print-access-token`, never read the ADC file, never create or store service account keys,
   never store anything in `Setting.Secret` (it is stored unencrypted per `Settings.cs`).
6. Do not bundle `gcloud`; detect it and link to the install page.

## 5. Fit with OpenDevelop

Existing add-ins used as reference (read from this checkout):

- `src/AddIns/Misc/ContainerManager`: out-of-process extension, `[Contribution]` `Extension`, `Command` in the Tools menu,
  `ToolWindow` returning a `RemoteUserControl` (XAML embedded as text, data context deriving from
  `NotifyPropertyChangedObject`, `AsyncCommand`), `ContainerCliLocator` (override variable, PATH, known locations),
  `ProcessCommandRunner` behind an `ICommandRunner` interface, `CliContainerRuntime`, unit tests, and a
  `ContainerManagerTests` integration class.
- `src/AddIns/Misc/HttpClient`: in-process (`RequiresInProcessHosting = true`) because it edits the active document;
  shows auth flows (OIDC with `HttpListener` and `Process.Start`) but those use in-process code.

Only `OpenDevelop.Extensibility` is to be used (sources `OpenDevelop/src/Main/Extensibility`, docs
`opendevelop-docs/extensibility`).

| Needed capability | API | Status |
|---|---|---|
| Declare the add-in, run out of process | `Extension`, `ExtensionMetadata` (`InstallationTargetOperatingSystems` for platform limits) | have |
| Menu entry, context menu on a project | `Command`, `CommandPlacement.KnownPlacements.ToolsMenu`, `SolutionExplorerProjectContextMenu`, `EnabledWhen` constraints | have |
| Tool window with lists and buttons | `ToolWindow`, `RemoteUserControl`, `ObservableList<T>`, `AsyncCommand` (standard WPF types only, no custom controls, no code-behind) | have; a tree control in Remote UI is **[unverified]**, ContainerManager uses lists |
| Prompts, input, folder/file pickers | `ShellExtensibility.ShowPromptAsync`, input prompts, dialogs | have |
| Progress for long calls | `StartProgressReportingAsync` with cancellable option | have |
| Output of commands | `Views().CreateOutputChannelAsync` | have |
| Run a command visibly in a terminal | `ShellExtensibility.OpenTerminalAsync(TerminalRequest)` with `SessionKey` reuse | have; result is fire-and-forget, no exit code or output returned |
| Active project, target frameworks, packages, MSBuild properties | `Workspaces().GetActiveProjectAsync`, `ProjectSnapshot.TargetFrameworks`, `PackageReferences`, `GetProjectPropertiesAsync` | have |
| Build before deploy | `Workspaces().BuildAsync` | in the OpenDevelop source (commit 337202fd14, 2026-12-11) but **not in the installed OpenDevelop 5.9.8 build** this add-in compiles against; the add-in does not use it |
| Workspace trust check before running programs | `IsTrustedForAsync(WorkspaceCapability.RunProgram / LaunchTerminal)` | have |
| Persist the chosen project/region per solution | `Configuration().WritePersistedStateAsync` | have |
| User settings (gcloud path, default region) | `OptionsPage`, `Setting`, `ExternalSetting` | have |
| `dotnet new` project template | `Templates` contribution (folder of `.template.config`) | have |
| Add a package reference (client libraries) | `WorkspaceUpdateBatch.SetPackageReference` | have |
| Edit launch profile string properties | `SetLaunchProfileProperty` | have |
| Inject environment variables (for example `PUBSUB_EMULATOR_HOST`) into the debug launch | `LaunchProfileSnapshot.Properties` documents string, number and boolean values only, so a launch profile's `environmentVariables` object is probably not settable | **missing / unverified** |
| Exit code and output of a terminal command | none | **missing** |
| Open a URL in the default browser | no API | **missing**; `Process.Start` with `UseShellExecute` works from the add-in host but is OS-specific (HttpClient does this in-process) |
| Encrypted secret storage | none; `Setting.Secret` only masks the value | **missing**; not needed if the design stores no secrets |
| Notification or toast when a long job ends | none seen (prompts and progress only) | **missing**, minor |
| Tree-style "cloud explorer" contribution point | none | **missing**; a tool window of lists is enough |

## 6. Scope: a small add-in

### Why not a large add-in

- Every .NET compute target in section 3 (Cloud Run services and functions, App Engine flexible, GKE) takes a container or a
  source build; Compute Engine is the only virtual-machine case, and it needs no IDE integration beyond SSH.
- The client libraries are NuGet packages used from code; no IDE feature is needed to use them.
- Google replaced its own IDE plugins with the CLI (section 2.1). A browser for every service would copy what Google
  withdrew and would have to be kept up with weekly `gcloud` releases.
- The existing ContainerManager manages the local container runtime (Apple `container`, WSL containers). Cloud sign-in,
  deploying and cloud logs are a different job, and `gcloud run deploy --source .` builds in Cloud Build and needs no local
  container runtime. So this is a separate small add-in, not an extension of ContainerManager.

### Phase 0: spike (about 3 to 5 days)
Capture real `gcloud` output on a developer's machine for each command in 4.1, decide the JSON models, confirm Windows
`gcloud.cmd` launching and the known install locations per OS. Optionally check whether Remote UI can show a tree (not needed
for this scope). Answers the "unverified" items; produces fixtures for the tests.

### Phase 1: the add-in (about 2 to 3 weeks)
- Locator (override variable, PATH, known install locations per OS) and a status panel: gcloud version, active
  configuration, account, project, whether ADC exists, with the exact command to fix each gap.
- "Sign in" buttons that open `gcloud auth login` and `gcloud auth application-default login` in the integrated terminal.
- Deploy the active project: check sign-in state and trust, show the planned command, run `gcloud run deploy <name> --source .` in the
  terminal; warn when the project's target framework is outside the buildpack list.
- Cloud Run services list (read-only) with refresh and a console link, so the user sees the result of a deploy.
- Logs: the latest entries of a service into an Output channel.
- Project template: a minimal ASP.NET Core "Cloud Run" template (own files, MIT) listed in New Project.
- Tests: unit tests behind an `ICommandRunner` fake (no Google account needed), plus an `AddIn_IsLoaded` integration test.

### Not doing (decided)
- Our own OAuth flow, token storage, token display, service account key creation or storage.
- Bundling or auto-installing `gcloud`.
- Client-library browsers (Secret Manager, Storage, Artifact Registry), a general Cloud Explorer.
- Emulator management, Cloud Run functions tooling, GKE helpers, Error Reporting or Diagnostics guidance.
- Resource creation wizards, IAM editing, billing, project creation.
- App Engine (standard does not support .NET; flexible is out of scope).
- Gemini or MCP integration (the Chat add-in's job).

### Reconsider only on user demand
Typed client libraries with ADC, Pub/Sub emulator start/stop (depends on whether launch profiles can carry environment
variables), a Functions Framework template and deploy, GKE `get-credentials`. Each would be its own proposal; none is
estimated here.

## 7. Risks

| Risk | Mitigation |
|---|---|
| `gcloud` output and flags change weekly; breaking changes are listed per release | Pin explicit `--format`, GA commands only, optional JSON fields, fixtures from real output, a visible "unsupported output" state |
| Parallel `gcloud` not supported; Python start-up cost | One serialized queue with cancellation; move reads to client libraries in phase 2 |
| macOS GUI apps do not inherit the shell PATH; Windows entry point is `gcloud.cmd` | Locator with known locations and a settings override; Phase 0 verifies `.cmd` launching **[inference: install locations to be confirmed]** |
| `gcloud` redistribution terms unknown | Detect only; link to the install page |
| gcloud auth and ADC are separate identities | Show both in the status panel and warn when they differ |
| Maintainers cannot test against a paid service (`CONTRIBUTING.md` "Maintainable") | All logic behind fakes; integration tests load-only; keep cloud-dependent checks manual and documented |
| Deploy in a terminal returns no exit code | Accept in phase 1; show the command and a "refresh services" button; ask for an API (section 5) |
| .NET runtime support moves (dotnet8 deprecated 2026-11-10, no .NET 9) | Read the project TFM, link to the runtime support page, do not hard-code versions |
| Cloud Code archive and Google IDE deprecations suggest Google may change the CLI-first story | Keep the add-in thin; its value is not depending on any Google plugin |
| Not yet proposed upstream | `CONTRIBUTING.md` requires a "New add-in proposal" issue and an answer before a pull request; not done here by instruction |

## 8. Open questions

1. May the add-in assume the user installs `gcloud` (recommended), or is a guided installer wanted? Needs the SDK license read.
2. Which regions does the Cloud Run list cover by default, given v2 cannot list across regions? Does the CLI list all regions?
3. Is it worth asking `lextudio/OpenDevelop` for terminal exit codes? Without them the add-in cannot tell whether a
   deploy succeeded, and relies on the services list refresh instead.
4. (Resolved) Scope is a small Cloud Run-only add-in; see section 6.
5. Template content: own minimal template or reuse of `Google.Cloud.Functions.Templates` (Apache-2.0, notice required)?
6. Do maintainers want this add-in at all, given no maintainer can run it against a real project without an account?

## 9. Sources not reachable or not read

GitHub API calls during the AWS/Azure/Google comparison were rate-limited or returned 403, so many release and commit
dates are missing; the SDK terms pages returned 404; Cloud Code release notes (guessed URL) returned 404; the
`GoogleCredential.GetApplicationDefault()` reference page returned 404; the `google.dotnet` buildpack page returned 404.

## 10. Implementation status (Phase 1, local)

Files: `src/AddIns/Misc/GoogleCloud/` (add-in, `Tests/`, `Templates/CloudRunWeb`, `Views/GoogleCloudView.xaml`) and
`tests/IntegrationTests/GoogleCloudTests.cs`. Built and packed (`./pack.sh GoogleCloud`) against the installed OpenDevelop 6.0.0;
47 unit tests pass with a fake command runner, and two integration tests pass in that IDE without gcloud: the add-in loads
(`AddIn_IsLoaded`) and Tools > Google Cloud opens the window with its status line. Checked against a real gcloud 596.0.0
(2026-12-15, unpacked from Google's tarball, scratch `CLOUDSDK_CONFIG`, never signed in): `--version`, `config list --format=json`
(`core.project`, `run.region`) and `auth list --format=json` (`[]` when signed out) have the shapes the parsers expect, and
`RealGcloudTests` reads them through the add-in's own code when `OD_GCLOUD` names a gcloud. `run services list` fails with "no
active account" when signed out, which the add-in avoids by listing only with an account. Signed in with a real account in a scratch
config (revoked and deleted afterwards): `auth list --format=json` returns `[{"account":...,"status":"ACTIVE"}]` and
`config list` gains `core.account`, both as the parsers expect. After enabling the Cloud Run Admin API in a billing-enabled
project and deploying Google's hello sample image (deleted again afterwards), `run services list --format=json` returned the
Knative shape the parser reads (`metadata.name`, `metadata.labels["cloud.googleapis.com/location"]`, `status.url`,
`status.conditions[Ready]`, `status.latestReadyRevisionName`); a sanitized copy is the sample of `RealGcloudSampleTests`.
`run services logs read` printed plain text lines (`<timestamp> <message>`), which the add-in shows unchanged. Right after the
API was enabled, `services list` still answered `PERMISSION_DENIED ... disabled` for a moment while `deploy` and `logs read`
already worked; the add-in shows gcloud's message and a refresh succeeds a little later. Cloud Run requires a billing account
on the project (`UREQ_PROJECT_BILLING_NOT_OPEN` otherwise). Still open: the upstream proposal.

What was built: gcloud locator (`OD_GCLOUD`, PATH, install locations), a serialized and time-limited `GcloudService`, status
(version, account, project, region, whether the ADC file exists; the file is never opened), Cloud Run services list,
logs into an Output channel, sign-in buttons that open `gcloud auth login` and `gcloud auth application-default login` in the
integrated terminal, "Deploy to Cloud Run..." (Tools menu and project context menu), and the `cloudrun-web` template.

Differences from the plan above:
- **No local build before deploy**: `WorkspacesExtensibility.BuildAsync` is not in the installed OpenDevelop. Cloud Build builds
  the source anyway. Revisit when the add-in targets a host that ships it.
- **Everything about gcloud's output is still assumed.** The JSON parsers and the test samples follow the documented shape and were
  never checked against a real gcloud run (installing gcloud was out of bounds). The commands `gcloud run services list`,
  `gcloud run services logs read`, `gcloud config list --format=json` and `gcloud auth list --format=json` are **[unverified]**;
  Phase 0 must capture real output first.
- Service name limit (49 characters), the buildpack framework list (net8.0, net10.0) and the install locations in
  `GcloudLocator` come from the research above or from memory and are marked as such in the code.
- Security properties tested: no command uses `print-access-token`, `print-identity-token` or impersonation; user-supplied
  operands cannot start with `-` or contain shell metacharacters (they go through `cmd.exe` on Windows).

## Where the tools are (Tools > Options > Tools > Google Cloud)

An environment variable is not a user interface, so the tool locations are options: a path field with Browse and a line saying what
the automatic search finds. Precedence: the path chosen in Options (used alone: a path that does not exist is reported, never silently
replaced by another install), then `OD_GCLOUD`, then PATH, then the usual install locations. The page writes its settings when the dialog is
accepted; the window reads them on every refresh. Covered by unit tests (service with a chosen path) and an integration journey that
saves a path through the real options page and sees the window use it over `OD_GCLOUD`.

## 11. Deploying to Cloud Run: what exists and what could improve (2026-12-15)

**Deploy to Cloud Run...** exists (section 10): it validates the service name and region, asks for confirmation naming project, region and
service, requires workspace trust, and runs `gcloud run deploy <service> --source .` in the integrated terminal. The IDE never sees a
credential, and it does not learn the exit code or the service URL: the services list shows the result after a Refresh. `gcloud` 596.0.0
was run for real for the list and logs commands (see the manual page); the deploy itself was not run from the IDE.

Possible improvement, not built: run the deploy in the add-in's own process with its output in the window, so the exit code and the
service URL can be shown and opened (`gcloud run services describe --format=json`). The cost is that the user can no longer answer
gcloud's own questions (for example allowing unauthenticated access) in a terminal, so those would have to become explicit options in
the dialog, with unauthenticated access off by default and named in the confirmation. Cancel would kill the local process; a build
already submitted to Cloud Build keeps running, which the window must say. No new extension API is needed.

A real deploy needs billing, the Cloud Run Admin and Cloud Build APIs, and a login the user authorizes; the Cloud Run Admin API is already
enabled on the test project. It stays a manual check.

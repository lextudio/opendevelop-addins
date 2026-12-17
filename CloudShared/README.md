# CloudShared

Source shared by the cloud add-ins (GoogleCloud, AwsLambda, AzureFunctions, Aspire). It is not a project and not a package: each add-in
compiles `src/*.cs` of this folder into its own assembly (`<Compile Include="..\..\CloudShared\src\*.cs" />`), because an add-in is a separate
package and must not depend on another add-in or on a shared assembly the IDE does not ship.

Holds only what knows no cloud and no command line: `CliException`, `CommandResult`, `ICommandRunner`, `ProcessCommandRunner`
(takes the add-in's own "safe for cmd.exe" check), `ToolSearch` (override variable, PATH, known locations), `ToolPathHint`,
`BrowserLink` and tolerant JSON reading (`JsonRead`). Each add-in keeps its own exception type (derived from `CliException`),
its command builders, validation and parsers.

AzureFunctions uses `ToolSearch`, `ToolPathHint` and `BrowserLink` only: its runner also takes a working directory, so it keeps its
own `ICommandRunner`. Aspire needs a working directory, an environment and streamed lines too, so it has its own process class and
takes the start of a program (`ProcessCommandRunner.CreateStartInfo`, with the `cmd.exe` rules) from here.

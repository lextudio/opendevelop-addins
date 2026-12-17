namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// Copilot CLI for Chat in the installed IDE: an out-of-process OpenDevelop.Extensibility extension without a user
/// interface, which only offers the service that the Chat add-in reads its agents from.
/// </summary>
public sealed class CopilotAgentTests() : AddInTestBase("OpenDevelop.CopilotAgent", "OpenDevelop.CopilotAgent.addin");

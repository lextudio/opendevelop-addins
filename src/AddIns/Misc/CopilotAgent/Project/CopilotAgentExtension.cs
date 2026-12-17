using OpenDevelop.Extensibility;

namespace OpenDevelop.CopilotAgent;

[Contribution]
public sealed class CopilotAgentExtension : Extension
{
	public override ExtensionConfiguration ExtensionConfiguration => new() {
		Metadata = new ExtensionMetadata("OpenDevelop.CopilotAgent", new Version(1, 0), "LeXtudio", "Copilot CLI for Chat", "Adds GitHub Copilot CLI to the agents of the Chat window"),
	};
}

// The Chat add-in's contract, as its README gives it: the two sides match by the service's name and version, not by an
// assembly they share.

public sealed record ChatAgentDescription(string Id, string Name, string Command, IReadOnlyList<string> Arguments)
{
	public string? CommandVariable { get; init; }
	public string? InstallHint { get; init; }
	public string? Badge { get; init; }
	public IReadOnlyList<string>? NewTerminalArguments { get; init; }
	public IReadOnlyList<string>? ResumeTerminalArguments { get; init; }
}

public interface IChatAgentSource
{
	Task<IReadOnlyList<ChatAgentDescription>> GetAgentsAsync(CancellationToken cancellationToken);
}

/// <summary>GitHub Copilot CLI 1.0 or later, which has an Agent Client Protocol server.</summary>
public sealed class CopilotAgentSource : IChatAgentSource
{
	[Contribution]
	public static BrokeredServiceConfiguration Configuration { get; } = new("OpenDevelop.Chat.Agents", new Version(1, 0), typeof(IChatAgentSource), typeof(CopilotAgentSource));

	public Task<IReadOnlyList<ChatAgentDescription>> GetAgentsAsync(CancellationToken cancellationToken)
		=> Task.FromResult<IReadOnlyList<ChatAgentDescription>>(new[] {
			new ChatAgentDescription("copilot", "Copilot CLI", "copilot", new[] { "--acp", "--stdio" }) {
				CommandVariable = "OD_COPILOT_BIN",
				InstallHint = "Copilot CLI is not available. Install version 1.0 or later with 'npm install -g @github/copilot' and sign in with 'copilot login', or set OD_COPILOT_BIN to its absolute path.",
				Badge = "GH",
				NewTerminalArguments = Array.Empty<string>(),
				ResumeTerminalArguments = new[] { "--resume={sessionId}" },
			},
		});
}

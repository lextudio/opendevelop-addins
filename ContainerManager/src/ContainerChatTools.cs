using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility;

namespace ICSharpCode.ContainerManager
{
	// The Chat add-in's contract for the coding agents' tools, service OpenDevelop.Chat.Tools 1.0 (its README, "Tools of other
	// add-ins"). This add-in has its own copy, as it has none of Chat's assemblies.
	public sealed record ChatTool(string Name, string Description, string InputSchema);

	public sealed record ChatToolResult(string Text, bool IsError = false);

	public interface IChatToolSource
	{
		Task<string?> GetInstructionsAsync(CancellationToken cancellationToken);
		Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken);
		Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken);
	}

	/// <summary>Lets the coding agents in the Chat window read what the Containers window shows.</summary>
	public sealed class ContainerChatTools : IChatToolSource
	{
		[Contribution]
		public static BrokeredServiceConfiguration Configuration { get; } =
			new("OpenDevelop.Chat.Tools", new Version(1, 0), typeof(IChatToolSource), typeof(ContainerChatTools));

		const string NoArguments = """{"type":"object","properties":{}}""";
		const string ContainerArgument = """{"type":"object","properties":{"id":{"type":"string","description":"The container's name or id."}},"required":["id"]}""";

		readonly ContainerService service;

		public ContainerChatTools() : this(ContainerService.Default) { }

		internal ContainerChatTools(ContainerService service) => this.service = service;

		public async Task<string?> GetInstructionsAsync(CancellationToken cancellationToken)
		{
			var engine = await service.GetEngineAsync(cancellationToken).ConfigureAwait(false);
			var text = new StringBuilder("The Containers window manages containers, images, volumes and networks with the '")
				.Append(engine.Engine.ToolName).Append("' command line tool; you may run it yourself, for example for a container's logs.");
			if (await HowToRunAsync(engine, cancellationToken).ConfigureAwait(false) is { } how)
				text.Append(' ').Append(how);
			if (ContainersData.Shown?.SelectedContainerId is { } selected)
				text.Append(" The container selected in the window now is '").Append(selected)
					.Append("': when the user says \"this container\", they mean it.");
			return text.ToString();
		}

		/// <summary>What the tool needs before its command to reach this engine, such as Docker's context.</summary>
		static async Task<string?> HowToRunAsync(ContainerEngineClient engine, CancellationToken cancellationToken)
		{
			const string container = "NAME";
			try {
				var command = await engine.GetCommandLineAsync(new(CommandKind.Exec, container), cancellationToken).ConfigureAwait(false);
				string text = $"The user chose the engine '{engine.Engine.Name}'; what runs in a container starts with: {engine.Engine.ToolName} {string.Join(' ', command.Arguments)}.";
				// Their values may be secrets.
				return command.Environment.Count == 0 ? text : text + " The tool also needs these environment variables, set as the user has them: " + string.Join(", ", command.Environment.Keys) + ".";
			} catch (ContainerOperationException) {
				return null;
			}
		}

		public Task<IReadOnlyList<ChatTool>> GetToolsAsync(CancellationToken cancellationToken)
			=> Task.FromResult<IReadOnlyList<ChatTool>>(new[] {
				new ChatTool("list_containers", "Lists every container with its image, state, address and published ports.", NoArguments),
				new ChatTool("list_images", "Lists the local images with their digest and size.", NoArguments),
				new ChatTool("inspect_container", "Returns the full configuration and state of a container as the tool reports it.", ContainerArgument),
				new ChatTool("container_stats", "One sample of CPU, memory, network and process use per running container.", NoArguments),
			});

		public async Task<ChatToolResult> CallToolAsync(string name, string arguments, CancellationToken cancellationToken)
		{
			var engine = await service.GetEngineAsync(cancellationToken).ConfigureAwait(false);
			try {
				switch (name) {
					case "list_containers":
						return Json(await engine.ListAsync(ResourceKind.Containers, r => r.Containers, cancellationToken).ConfigureAwait(false));
					case "list_images":
						return Json(await engine.ListAsync(ResourceKind.Images, r => r.Images, cancellationToken).ConfigureAwait(false));
					case "container_stats":
						return Json(await engine.ListAsync(ResourceKind.Statistics, r => r.Statistics, cancellationToken).ConfigureAwait(false));
					case "inspect_container":
						using (var document = JsonDocument.Parse(arguments)) {
							if (!document.RootElement.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 } container)
								return new ChatToolResult("The argument 'id' is required.", true);
							return new ChatToolResult(await engine.InspectAsync(container, cancellationToken).ConfigureAwait(false));
						}
					default:
						return new ChatToolResult("There is no tool " + name + ".", true);
				}
			} catch (Exception ex) when (ex is ContainerOperationException or InvalidOperationException or JsonException) {
				return new ChatToolResult(ex.Message, true);
			}
		}

		static readonly JsonSerializerOptions options = new() { WriteIndented = false, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

		static ChatToolResult Json<T>(T value) => new(JsonSerializer.Serialize(value, options));
	}
}

using System;
using System.Collections.Generic;
using System.Linq;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// A ready-made "New Container" form for a local development service: the image, the ports and the first words about how to
	/// connect to it. The images are Microsoft's own emulators and are only started here, never bundled; each is under its own license.
	/// </summary>
	public sealed record ContainerPreset(string Name, string Image, string ContainerName, IReadOnlyList<string> Ports,
		IReadOnlyList<string> Environment, IReadOnlyList<string> Volumes, string? Memory, string Notes)
	{
		public ContainerSpecification ToSpecification() => new(Image) { Name = ContainerName, Ports = Ports, Environment = CliArguments.ParseEnvironment(Environment), Volumes = Volumes, Memory = Memory };

		/// <summary>The form values in the order of the New Container form: image, name, ports, environment, volumes, CPUs, memory, command.</summary>
		public string[] ToFormValues() => new[] {
			Image, ContainerName, string.Join(", ", Ports), string.Join(", ", Environment), string.Join(", ", Volumes), "", Memory ?? "", "",
		};
	}

	public static class ContainerPresets
	{
		/// <summary>Azurite and the Azure Cosmos DB vNext emulator (docs: learn.microsoft.com/azure/storage/common/storage-use-azurite and
		/// learn.microsoft.com/azure/cosmos-db/emulator-linux, read 2026-12-15). Ports and image names are as those pages state them.</summary>
		public static IReadOnlyList<ContainerPreset> All { get; } = new[] {
			new ContainerPreset("azurite", "mcr.microsoft.com/azure-storage/azurite", "azurite",
				new[] { "10000:10000", "10001:10001", "10002:10002" }, Array.Empty<string>(), Array.Empty<string>(), null,
				"Azurite (Blob 10000, Queue 10001, Table 10002; MIT): connection string UseDevelopmentStorage=true. Data is lost when the container is deleted."),
			new ContainerPreset("cosmosdb", "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-latest", "cosmosdb-emulator",
				new[] { "8081:8081", "1234:1234", "8080:8080" }, Array.Empty<string>(), Array.Empty<string>(), null,
				"Cosmos DB vNext emulator (NoSQL API only): endpoint localhost:8081, Data Explorer http://localhost:1234, health http://localhost:8080/ready."),
		};

		public static ContainerPreset? Find(string name) =>
			All.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

		/// <summary>
		/// The values of the preset form (field 0 is the preset name, 1..8 the New Container fields) after the user changed field
		/// <paramref name="changedIndex"/>: the preset's values when field 0 names a preset, otherwise null (nothing to refill).
		/// </summary>
		public static string[]? Refill(IReadOnlyList<string> values, int changedIndex)
		{
			if (changedIndex != 0 || Find(values[0]) is not { } preset)
				return null;
			return new[] { values[0] }.Concat(preset.ToFormValues()).ToArray();
		}

		public static string Names => string.Join(", ", All.Select(p => p.Name));
	}
}

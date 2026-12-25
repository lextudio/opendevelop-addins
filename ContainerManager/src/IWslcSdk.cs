using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Containers;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// The part of the Microsoft.WSL.Containers SDK the add-in uses, as plain strings and records of the contract, so the runtime logic
	/// is testable without Windows. The real binding (<see cref="WslcSdkBinding"/>, over wslcsdk.dll) implements it over one WSL
	/// session; containers are addressed by name or id, whoever created them.
	/// </summary>
	public interface IWslcSdk
	{
		/// <summary>
		/// Creates the session containers live in, if this process has not yet, and returns its name; the CLI is pointed at the same
		/// one with <c>wslc --session name</c>, which finds only a session that exists. Throws <see cref="ContainerOperationException"/>
		/// when it cannot be created.
		/// </summary>
		string OpenSession();
		/// <summary>Terminates the session (every container in it stops); the next <see cref="OpenSession"/> creates a new one.</summary>
		Task TerminateSessionAsync(CancellationToken ct);
		/// <summary>True after <see cref="TerminateSessionAsync"/> until the next <see cref="OpenSession"/>: the user stopped the
		/// service, so a status refresh must report it stopped instead of starting a new session.</summary>
		bool Stopped { get; }
		string? Version { get; }
		/// <summary>Components WSL still needs before containers can run (empty when ready).</summary>
		IReadOnlyList<string> MissingComponents();
		Task StartAsync(string nameOrId, CancellationToken ct);
		Task StopAsync(string nameOrId, bool kill, CancellationToken ct);
		Task DeleteAsync(string nameOrId, CancellationToken ct);
		Task<string> InspectAsync(string nameOrId, CancellationToken ct);
		/// <summary>Creates and starts a container; returns its id.</summary>
		Task<string> RunAsync(ContainerSpecification options, CancellationToken ct);
		Task PullImageAsync(string reference, CancellationToken ct);
		Task DeleteImageAsync(string nameOrId, CancellationToken ct);
		Task<IReadOnlyList<ImageResource>> ListImagesAsync(CancellationToken ct);
	}
}

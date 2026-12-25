using System;
using System.Collections.Generic;

namespace ICSharpCode.ContainerManager
{
	/// <summary>How a command line tool is doing, before what it can do is added (<see cref="CliContainerRuntime.GetStateAsync"/>).</summary>
	public sealed record RuntimeStatus(bool Available, bool ServiceRunning, string? Version, string Detail);

	/// <summary>A failed <c>container</c> invocation; <see cref="Message"/> carries its stderr.</summary>
	public sealed class ContainerOperationException : Exception
	{
		public ContainerOperationException(string message) : base(message) { }
	}

	public sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError)
	{
		public bool Succeeded => ExitCode == 0;
	}

	/// <summary>Spawns a process with an explicit argument list; never a shell string.</summary>
	public interface ICommandRunner
	{
		System.Threading.Tasks.Task<CommandResult> RunAsync(
			string executable, IReadOnlyList<string> arguments, System.Threading.CancellationToken cancellationToken = default);
	}
}

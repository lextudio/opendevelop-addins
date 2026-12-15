using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.AwsLambda
{
	public sealed record CommandResult(int ExitCode, string StdOut, string StdErr);

	/// <summary>Runs one program and collects its output. Tests replace it; the product uses <see cref="ProcessCommandRunner"/>.</summary>
	public interface ICommandRunner
	{
		Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default);
	}

	/// <summary>An aws call failed or printed something this add-in cannot read. The message is shown to the user.</summary>
	public sealed class AwsException : Exception
	{
		public AwsException(string message) : base(message) { }
	}

	/// <summary>Who <c>aws sts get-caller-identity</c> says the caller is. Only the account id and the ARN are read.</summary>
	public sealed record AwsIdentity(string? Account, string? Arn);

	/// <summary>One function of <c>aws lambda list-functions</c>.</summary>
	public sealed record LambdaFunction(string Name, string? Runtime, string? Arn, string? LastModified, string? State, int? MemorySize);

	public sealed record AwsStatus(bool Available, string? ExecutablePath, string? Version, string? Account, string? Arn, string? Region, string Detail)
	{
		public static AwsStatus NotLoaded { get; } = new(false, null, null, null, null, null, "Not loaded yet.");
	}
}

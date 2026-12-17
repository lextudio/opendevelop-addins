using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.CloudTools;

namespace ICSharpCode.AwsLambda
{
	/// <summary>
	/// The one place that runs aws: calls are serialized, each has a time limit, and the result is a snapshot with one change
	/// event that the tool window shows.
	/// </summary>
	public sealed class AwsService
	{
		public static AwsService Default { get; } = new AwsService(new ProcessCommandRunner(AwsCommands.IsSafeValue), AwsLocator.Locate);

		readonly ICommandRunner runner;
		readonly Func<string?> locate;
		readonly SemaphoreSlim gate = new(1, 1);

		public AwsService(ICommandRunner runner, Func<string?> locate)
		{
			this.runner = runner;
			this.locate = locate;
		}

		/// <summary>The aws path chosen in Tools &gt; Options &gt; AWS Lambda; empty means "find it". When set it is used alone.</summary>
		public string? ConfiguredPath { get; set; }

		string? Locate() => string.IsNullOrWhiteSpace(ConfiguredPath) ? locate() : File.Exists(ConfiguredPath) ? ConfiguredPath : null;

		string NotFoundMessage() => string.IsNullOrWhiteSpace(ConfiguredPath)
			? "The aws command was not found. Install the AWS CLI (https://docs.aws.amazon.com/cli/latest/userguide/getting-started-install.html), "
				+ $"or choose its location in Tools > Options > AWS Lambda (or set {AwsLocator.OverrideVariable}). See {HelpLink.Url}"
			: $"The aws chosen in Tools > Options > AWS Lambda does not exist: {ConfiguredPath}";

		public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
		public AwsStatus Status { get; private set; } = AwsStatus.NotLoaded;
		public IReadOnlyList<LambdaFunction> Functions { get; private set; } = Array.Empty<LambdaFunction>();
		public string? LastError { get; private set; }

		public event EventHandler? Changed;

		public async Task RefreshAsync(CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				LastError = null;
				try {
					Status = await ReadStatusAsync(ct).ConfigureAwait(false);
					Functions = Status is { Available: true, Account: not null, Region: not null }
						? AwsJson.ParseFunctions(await RunAsync(AwsCommands.ListFunctions(Status.Region), ct).ConfigureAwait(false))
						: Array.Empty<LambdaFunction>();
				} catch (CliException ex) {
					LastError = ex.Message;
					Functions = Array.Empty<LambdaFunction>();
				} catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested) {
					LastError = "aws could not be read: " + ex.Message;
					Functions = Array.Empty<LambdaFunction>();
				}
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
		}

		public async Task<string> ReadLogsAsync(string function, string region, CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				return await RunAsync(AwsCommands.ReadLogs(region, function), ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
		}

		async Task<AwsStatus> ReadStatusAsync(CancellationToken ct)
		{
			var path = Locate();
			if (path == null)
				return new AwsStatus(false, null, null, null, null, null, NotFoundMessage());
			var version = AwsJson.ParseVersion(await RunAsync(AwsCommands.Version(), ct, path).ConfigureAwait(false));
			var region = (await RunAsync(AwsCommands.Region(), ct, path, allowFailure: true).ConfigureAwait(false)).Trim();
			AwsIdentity identity;
			try {
				identity = AwsJson.ParseIdentity(await RunAsync(AwsCommands.Identity(), ct, path).ConfigureAwait(false));
			} catch (AwsException) {
				// Not signed in (or the session expired): the window offers Sign In instead of failing.
				identity = new AwsIdentity(null, null);
			}
			return new AwsStatus(true, path, version, identity.Account, identity.Arn, region.Length == 0 ? null : region, "");
		}

		async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct, string? path = null, bool allowFailure = false)
		{
			path ??= Status.ExecutablePath ?? Locate() ?? throw new AwsException("The aws command was not found.");
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeout.CancelAfter(Timeout);
			CommandResult result;
			try {
				result = await runner.RunAsync(path, arguments, timeout.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
				throw new AwsException($"aws did not finish within {Timeout.TotalSeconds:0} seconds: aws {string.Join(' ', arguments.Take(3))}");
			}
			if (result.ExitCode != 0) {
				if (allowFailure)
					return "";
				throw new AwsException(FirstLines(result.StdErr, result.StdOut, arguments));
			}
			// aws v1 prints its version on stderr.
			return result.StdOut.Length == 0 && arguments.Count == 1 && arguments[0] == "--version" ? result.StdErr : result.StdOut;
		}

		static string FirstLines(string stderr, string stdout, IReadOnlyList<string> arguments)
		{
			var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
			var message = string.Join(" ", text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(4));
			return message.Length > 0 ? message : $"aws {string.Join(' ', arguments.Take(2))} failed.";
		}
	}
}

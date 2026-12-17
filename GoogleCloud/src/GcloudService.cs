using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.CloudTools;

namespace ICSharpCode.GoogleCloud
{
	/// <summary>
	/// The one place that runs gcloud: calls are serialized (gcloud documents that parallel invocations are not supported),
	/// each has a time limit, and the result is a snapshot with one change event that the tool window shows.
	/// </summary>
	public sealed class GcloudService
	{
		public static GcloudService Default { get; } = new GcloudService(new ProcessCommandRunner(GcloudCommands.IsSafeValue), GcloudLocator.Locate, GcloudLocator.DetectAdc);

		readonly ICommandRunner runner;
		readonly Func<string?> locate;
		readonly Func<AdcState> detectAdc;
		readonly SemaphoreSlim gate = new(1, 1);

		public GcloudService(ICommandRunner runner, Func<string?> locate, Func<AdcState> detectAdc)
		{
			this.runner = runner;
			this.locate = locate;
			this.detectAdc = detectAdc;
		}

		/// <summary>
		/// The gcloud path the user chose in Tools &gt; Options &gt; Google Cloud; empty means "find it". When set it is used alone: a path
		/// that does not exist is reported, not silently replaced by another gcloud.
		/// </summary>
		public string? ConfiguredPath { get; set; }

		string? Locate() => string.IsNullOrWhiteSpace(ConfiguredPath) ? locate() : File.Exists(ConfiguredPath) ? ConfiguredPath : null;

		string NotFoundMessage() => string.IsNullOrWhiteSpace(ConfiguredPath)
			? "The gcloud command was not found. Install the Google Cloud CLI (https://cloud.google.com/sdk/docs/install), "
				+ $"or choose its location in Tools > Options > Google Cloud (or set {GcloudLocator.OverrideVariable}). See {HelpLink.Url}"
			: $"The gcloud chosen in Tools > Options > Google Cloud does not exist: {ConfiguredPath}";

		public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(60);
		public GcloudStatus Status { get; private set; } = GcloudStatus.NotLoaded;
		public IReadOnlyList<CloudRunService> Services { get; private set; } = Array.Empty<CloudRunService>();
		public string? LastError { get; private set; }

		/// <summary>Raised after every refresh, on whichever thread finished it.</summary>
		public event EventHandler? Changed;

		/// <summary>Reads the status, and the Cloud Run services when there is an account and a project.</summary>
		public async Task RefreshAsync(CancellationToken ct = default)
		{
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				LastError = null;
				try {
					Status = await ReadStatusAsync(ct).ConfigureAwait(false);
					Services = Status is { Available: true, Account: not null, Project: not null }
						? GcloudJson.ParseServices(await RunAsync(GcloudCommands.ListServices(Status.Project), ct).ConfigureAwait(false))
						: Array.Empty<CloudRunService>();
				} catch (CliException ex) {
					LastError = ex.Message;
					Services = Array.Empty<CloudRunService>();
				} catch (Exception ex) when (ex is not OperationCanceledException && !ct.IsCancellationRequested) {
					// A refresh that nobody awaits (the window starts one) must show its failure instead of dropping it.
					LastError = "gcloud could not be read: " + ex.Message;
					Services = Array.Empty<CloudRunService>();
				}
			} finally {
				gate.Release();
			}
			Changed?.Invoke(this, EventArgs.Empty);
		}

		/// <summary>The latest log lines of a service, as gcloud prints them.</summary>
		public async Task<string> ReadLogsAsync(string service, string region, int limit, CancellationToken ct = default)
		{
			var project = Status.Project ?? throw new GcloudException("No Google Cloud project is set. Run: gcloud config set project PROJECT_ID");
			await gate.WaitAsync(ct).ConfigureAwait(false);
			try {
				return await RunAsync(GcloudCommands.ReadLogs(project, region, service, limit), ct).ConfigureAwait(false);
			} finally {
				gate.Release();
			}
		}

		async Task<GcloudStatus> ReadStatusAsync(CancellationToken ct)
		{
			var adc = detectAdc();
			var path = Locate();
			if (path == null)
				return new GcloudStatus(false, null, null, null, null, null, adc,
					NotFoundMessage());
			var version = GcloudJson.ParseVersion(await RunAsync(GcloudCommands.Version(), ct, path).ConfigureAwait(false));
			var config = GcloudJson.ParseConfig(await RunAsync(GcloudCommands.ConfigList(), ct, path).ConfigureAwait(false));
			var account = config.Account;
			if (account == null)
				account = GcloudJson.ParseAccounts(await RunAsync(GcloudCommands.AuthList(), ct, path).ConfigureAwait(false)).FirstOrDefault(a => a.Active)?.Account;
			return new GcloudStatus(true, path, version, account, config.Project, config.Region, adc, "");
		}

		/// <summary>Runs gcloud with a time limit; a non-zero exit becomes a <see cref="GcloudException"/> with gcloud's own message.</summary>
		async Task<string> RunAsync(IReadOnlyList<string> arguments, CancellationToken ct, string? path = null)
		{
			path ??= Status.ExecutablePath ?? Locate() ?? throw new GcloudException("The gcloud command was not found.");
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
			timeout.CancelAfter(Timeout);
			CommandResult result;
			try {
				result = await runner.RunAsync(path, arguments, timeout.Token).ConfigureAwait(false);
			} catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
				throw new GcloudException($"gcloud did not finish within {Timeout.TotalSeconds:0} seconds: gcloud {string.Join(' ', arguments.Take(3))}");
			}
			if (result.ExitCode != 0)
				throw new GcloudException(FirstLines(result.StdErr, result.StdOut, arguments));
			return result.StdOut;
		}

		static string FirstLines(string stderr, string stdout, IReadOnlyList<string> arguments)
		{
			var text = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
			var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(4);
			var message = string.Join(" ", lines);
			return message.Length > 0 ? message : $"gcloud {string.Join(' ', arguments.Take(2))} failed.";
		}
	}
}

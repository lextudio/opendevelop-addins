using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.GoogleCloud
{
	public sealed class ProcessCommandRunner : ICommandRunner
	{
		public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
		{
			var psi = new ProcessStartInfo {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			// On Windows gcloud is a .cmd script, which only cmd.exe can start. Every argument is a value that
			// GcloudCommands validated (no shell metacharacters), so passing them through cmd.exe is safe.
			if (OperatingSystem.IsWindows() && executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) {
				foreach (var a in arguments)
					if (!GcloudCommands.IsSafeValue(a))
						throw new GcloudException("Refusing to pass an unsafe argument to cmd.exe: " + a);
				psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
				psi.ArgumentList.Add("/d");
				psi.ArgumentList.Add("/c");
				psi.ArgumentList.Add(executable);
			} else {
				psi.FileName = executable;
			}
			foreach (var a in arguments)
				psi.ArgumentList.Add(a);
			using var process = new Process { StartInfo = psi };
			try {
				process.Start();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				throw new GcloudException($"Cannot start '{Path.GetFileName(executable)}': {ex.Message}");
			}
			process.StandardInput.Close();
			var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
			var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
			try {
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
				// The readers were cancelled with the token; observe them so their failure is not left unobserved.
				await Task.WhenAll(stdout, stderr).ContinueWith(_ => { }, TaskScheduler.Default).ConfigureAwait(false);
				throw;
			}
			return new CommandResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
		}
	}
}

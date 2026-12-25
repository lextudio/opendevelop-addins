using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ICSharpCode.ContainerManager
{
	/// <param name="environment">Added to the IDE's own.</param>
	public sealed class ProcessCommandRunner(IReadOnlyDictionary<string, string>? environment = null) : ICommandRunner
	{
		public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
		{
			var psi = new ProcessStartInfo(executable) {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			foreach (var a in arguments)
				psi.ArgumentList.Add(a);
			foreach (var variable in environment ?? new Dictionary<string, string>())
				psi.Environment[variable.Key] = variable.Value;
			using var process = new Process { StartInfo = psi };
			try {
				process.Start();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				throw new ContainerOperationException($"Cannot start '{executable}': {ex.Message}");
			}
			process.StandardInput.Close();
			var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
			var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
			try {
				await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
			} catch (OperationCanceledException) {
				try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
				throw;
			}
			return new CommandResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
		}
	}
}

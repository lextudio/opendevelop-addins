using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

// Source shared by the cloud add-ins (Google Cloud, AWS Lambda, Azure Functions): each add-in compiles this folder into its own
// assembly (an add-in is a separate package and must not depend on another add-in). Nothing here knows a cloud or a command line.
namespace ICSharpCode.CloudTools
{
	/// <summary>A tool call failed or printed something an add-in cannot read. The message is shown to the user.</summary>
	public class CliException : Exception
	{
		public CliException(string message) : base(message) { }
	}

	public sealed record CommandResult(int ExitCode, string StdOut, string StdErr);

	/// <summary>Runs one program and collects its output. Tests replace it; the product uses <see cref="ProcessCommandRunner"/>.</summary>
	public interface ICommandRunner
	{
		Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default);
	}

	/// <summary>
	/// Starts a program with redirected input and output and a process-tree kill on cancel. On Windows a <c>.cmd</c> launcher can
	/// only be started by cmd.exe; every argument must then pass <paramref name="isSafeForCmd"/> (no shell metacharacters), or the
	/// call is refused.
	/// </summary>
	public sealed class ProcessCommandRunner : ICommandRunner
	{
		readonly Func<string, bool> isSafeForCmd;

		public ProcessCommandRunner(Func<string, bool> isSafeForCmd) => this.isSafeForCmd = isSafeForCmd;

		/// <summary>The start of <paramref name="executable"/> with redirected streams, through cmd.exe for a <c>.cmd</c> launcher on Windows.</summary>
		public static ProcessStartInfo CreateStartInfo(string executable, IReadOnlyList<string> arguments, Func<string, bool> isSafeForCmd)
		{
			var psi = new ProcessStartInfo {
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				RedirectStandardInput = true,
				UseShellExecute = false,
				CreateNoWindow = true,
			};
			if (OperatingSystem.IsWindows() && executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) {
				foreach (var a in arguments)
					if (!isSafeForCmd(a))
						throw new CliException("Refusing to pass an unsafe argument to cmd.exe: " + a);
				psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
				psi.ArgumentList.Add("/d");
				psi.ArgumentList.Add("/c");
				psi.ArgumentList.Add(executable);
			} else {
				psi.FileName = executable;
			}
			foreach (var a in arguments)
				psi.ArgumentList.Add(a);
			return psi;
		}

		public async Task<CommandResult> RunAsync(string executable, IReadOnlyList<string> arguments, CancellationToken cancellationToken = default)
		{
			var psi = CreateStartInfo(executable, arguments, isSafeForCmd);
			using var process = new Process { StartInfo = psi };
			try {
				process.Start();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) {
				throw new CliException($"Cannot start '{Path.GetFileName(executable)}': {ex.Message}");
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

	/// <summary>Finds an executable: an override variable, then PATH, then the usual install locations (the IDE is often started from the desktop, whose PATH lacks the user's shell additions).</summary>
	public static class ToolSearch
	{
		/// <summary>A set override variable is used alone: a file that does not exist gives null, never another install.</summary>
		public static string? Locate(string name, string overrideVariable, bool isWindows, Func<string, string?> env, Func<string, bool> exists,
			Func<Func<string, string?>, IEnumerable<string>>? known = null)
		{
			var overridePath = env(overrideVariable);
			if (!string.IsNullOrWhiteSpace(overridePath))
				return exists(overridePath) ? overridePath : null;
			var separator = isWindows ? ';' : ':';
			var names = isWindows ? new[] { name + ".exe", name + ".cmd" } : new[] { name };
			foreach (var dir in (env("PATH") ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				foreach (var n in names) {
					var candidate = Path.Combine(dir, n);
					if (exists(candidate))
						return candidate;
				}
			if (known != null)
				foreach (var candidate in known(env))
					if (exists(candidate))
						return candidate;
			return null;
		}
	}

	/// <summary>What an options page says about a chosen path and about what the automatic search finds.</summary>
	public static class ToolPathHint
	{
		public static string Describe(string chosen, string? found)
		{
			if (!string.IsNullOrWhiteSpace(chosen))
				return File.Exists(chosen.Trim()) ? "This file will be used." : "This file does not exist; the window will report the tool as not found.";
			return found != null ? "Found automatically: " + found : "Not found automatically.";
		}
	}

	public static class BrowserLink
	{
		/// <summary>Starts the default browser on <paramref name="url"/>. Callers pass a constant; nothing the user typed reaches the shell.</summary>
		public static void Open(string url)
		{
			try {
				Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
			} catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException) {
				throw new InvalidOperationException("Could not open the browser. The documentation is at " + url, ex);
			}
		}
	}

	/// <summary>Tolerant JSON reading for CLI output: keys match without regard to case and every field is optional.</summary>
	public static class JsonRead
	{
		/// <summary>Null for empty text; <paramref name="notJson"/> makes the exception for text that is not JSON.</summary>
		public static JsonElement? Parse(string json, Func<string, Exception> notJson)
		{
			if (string.IsNullOrWhiteSpace(json))
				return null;
			try {
				return JsonDocument.Parse(json).RootElement.Clone();
			} catch (JsonException) {
				throw notJson(Truncate(json));
			}
		}

		public static JsonElement? Get(JsonElement? element, string name)
		{
			if (element is not { ValueKind: JsonValueKind.Object } e)
				return null;
			foreach (var property in e.EnumerateObject())
				if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
					return property.Value;
			return null;
		}

		public static string? String(JsonElement? element) => element is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;

		public static string Truncate(string text) => text.Length <= 200 ? text.Trim() : text[..200].Trim() + "...";
	}
}

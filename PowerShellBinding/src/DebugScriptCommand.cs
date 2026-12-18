// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>
	/// Debug PowerShell Script: debugs the active script the way VS Code's PowerShell extension does. The script runs in a
	/// PowerShell debug console in the IDE's terminal, so its output shows there and the user can type commands while it is
	/// paused; the IDE's debugger (breakpoints, stepping, Call Stack, Locals, Watch) reaches that console's debug service.
	/// </summary>
	/// <remarks>
	/// The IDE starts a debug adapter over standard input and output, and the console serves the debugger on a named pipe,
	/// so the adapter is <c>DebugRelay.ps1</c>, which joins the two through a pipe this add-in owns. The add-in passes the
	/// traffic on unchanged and watches it for <c>powerShell/sendKeyPress</c>: the console waits for a key at its prompt and
	/// cannot run the script or a debugger request until one arrives, so the add-in types one into its terminal, as VS Code
	/// does.
	/// </remarks>
	[Contribution]
	public sealed class DebugScriptCommand : Command
	{
		/// <summary>A no-break space: the key VS Code sends, which the console's prompt drops.</summary>
		public const string KeyPress = "\u00a0";

		/// <summary>
		/// Typed into the console when the session has ended, so it does not stay behind with its own PowerShell Editor Services;
		/// the tab keeps the script's output. The console ignores <c>exit</c>, so the process is ended outright.
		/// </summary>
		public const string EndConsole = "[System.Environment]::Exit(0)\r";

		static readonly TimeSpan ConsoleStartTimeout = TimeSpan.FromSeconds(60);
		static readonly TraceSource Log = new("PowerShellBinding", SourceLevels.Information);

		public override CommandConfiguration CommandConfiguration => new("Debug PowerShell Script") {
			ItemId = "DebugPowerShellScript",
			Placements = [
				CommandPlacement.KnownPlacements.TextEditorContextMenu.WithVisibleWhen(RunScriptCommand.ScriptActive),
				CommandPlacement.KnownPlacements.DebugMenu.WithVisibleWhen(RunScriptCommand.ScriptActive),
			],
			EnabledWhen = RunScriptCommand.ScriptActive,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? script = await context.GetActiveDocumentPathAsync(cancellationToken);
			if (script == null || !script.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
				return;
			var settings = await PowerShellSettings.ReadAsync(Extensibility, cancellationToken);
			await Extensibility.Documents().SaveDocumentAsync(script, cancellationToken);
			await DebugAsync(Extensibility, script, settings.ScriptArguments, ScriptRun.WorkingDirectory(script), Path.GetFileName(script), settings, cancellationToken);
		}

		/// <summary>
		/// Debugs <paramref name="script"/> with <paramref name="scriptArguments"/> in a debug console in the terminal, titled
		/// "Debug <paramref name="title"/>", in <paramref name="workingDirectory"/>. Run Pester Tests debugs its runner script
		/// this way, so the breakpoints of the test file stop.
		/// </summary>
		internal static async Task DebugAsync(OpenDevelopExtensibility extensibility, string script, string? scriptArguments, string workingDirectory,
			string title, PowerShellSettings settings, CancellationToken cancellationToken)
		{
			Task ShowAsync(string message, CancellationToken token)
				=> extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, token);
			string? shell = PwshLocator.Locate(settings.Executable);
			// The debugger is PowerShell Editor Services too, so it needs the version the language server does.
			string? problem = shell == null ? PowerShellLanguage.MissingServerMessage : await PwshVersion.CheckAsync(shell, cancellationToken);
			if (shell == null || problem != null) {
				await ShowAsync(problem + " " + PowerShellLanguage.HelpUrl, cancellationToken);
				return;
			}
			string bundle = EditorServicesLaunch.BundleFolder;
			string relay = RelayScript;
			if (!File.Exists(EditorServicesLaunch.StartScript(bundle)) || !File.Exists(relay)) {
				await ShowAsync("PowerShell Editor Services is missing from " + bundle + "; reinstall the PowerShell Binding.", cancellationToken);
				return;
			}
			var session = DebugSession.Create(EditorServicesLaunch.PrepareSessionFolder());
			Func<Task> endConsole = () => extensibility.Shell().SendTerminalTextAsync(session.TerminalKey, EndConsole, CancellationToken.None);
			var server = new NamedPipeServerStream(session.BridgePipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
			NamedPipeClientStream? console = null;
			try {
				await extensibility.Shell().OpenTerminalAsync(new TerminalRequest(shell,
					EditorServicesLaunch.DebugConsoleArguments(bundle, session.LogPath, session.DetailsPath, OperatingSystem.IsWindows(), EditorServicesLaunch.HostVersion),
					workingDirectory, "Debug " + title, session.TerminalKey), cancellationToken);
				string? consolePipe = await SessionDetails.WaitForDebugPipeAsync(session.DetailsPath, ConsoleStartTimeout, cancellationToken);
				if (consolePipe == null) {
					server.Dispose();
					await endConsole();
					await ShowAsync("The PowerShell debug console did not start; its log is " + session.LogPath + ".", cancellationToken);
					return;
				}
				console = new NamedPipeClientStream(".", consolePipe, PipeDirection.InOut, PipeOptions.Asynchronous);
				await console.ConnectAsync((int)ConsoleStartTimeout.TotalMilliseconds, cancellationToken);
			} catch {
				server.Dispose();
				console?.Dispose();
				await endConsole();
				throw;
			}
			// From here the bridge owns both pipes and ends the console however the session ends, also when the relay never
			// comes because the adapter did not start.
			_ = DebugBridge.RunAsync(server, console, ConsoleStartTimeout,
				() => extensibility.Shell().SendTerminalTextAsync(session.TerminalKey, KeyPress, CancellationToken.None), endConsole)
				.ContinueWith(t => Log.TraceEvent(TraceEventType.Warning, 0, "The PowerShell debug session ended: " + t.Exception!.GetBaseException().Message),
					TaskContinuationOptions.OnlyOnFaulted);
			try {
				await extensibility.Shell().StartDebugAdapterAsync(CreateLaunch(shell, relay, session.BridgePipe, script, scriptArguments, workingDirectory), cancellationToken);
			} catch (InvalidOperationException ex) {
				await ShowAsync(ex.Message, cancellationToken);
			}
		}

		/// <summary>The relay script beside this add-in.</summary>
		public static string RelayScript => Path.Combine(Path.GetDirectoryName(typeof(DebugScriptCommand).Assembly.Location)!, "DebugRelay.ps1");

		/// <summary>The adapter the IDE starts: <paramref name="relay"/>, joined to the add-in's <paramref name="bridgePipe"/>.</summary>
		/// <param name="scriptArguments">PowerShell Editor Services runs the script with them as written (<c>. 'script' args</c>).</param>
		public static DebugAdapterLaunch CreateLaunch(string shell, string relay, string bridgePipe, string script, string? scriptArguments = null,
			string? workingDirectory = null)
		{
			var arguments = new List<string> { "-NoLogo", "-NoProfile", "-NonInteractive" };
			EditorServicesLaunch.AddExecutionPolicy(arguments, OperatingSystem.IsWindows());
			arguments.AddRange(["-File", relay, "-PipeName", bridgePipe]);
			string folder = workingDirectory ?? ScriptRun.WorkingDirectory(script);
			var configuration = new JsonObject {
				["type"] = "PowerShell",
				["script"] = script,
				["args"] = string.IsNullOrWhiteSpace(scriptArguments) ? new JsonArray() : new JsonArray(scriptArguments.Trim()),
				["cwd"] = folder,
				["createTemporaryIntegratedConsole"] = false,
			};
			return new DebugAdapterLaunch("PowerShell: " + Path.GetFileName(script), shell, arguments, configuration.ToJsonString()) {
				AdapterId = "PowerShell",
				WorkingDirectory = folder,
				BreakpointExtensions = [".ps1", ".psm1"],
			};
		}
	}

	/// <summary>The names one debug run uses: its terminal, its pipe and its console's files, unique to the run.</summary>
	public sealed record DebugSession(string TerminalKey, string BridgePipe, string DetailsPath, string LogPath)
	{
		public static DebugSession Create(string sessionFolder)
		{
			string id = Guid.NewGuid().ToString("N");
			// A short pipe name: on Unix .NET makes it a socket in the temporary folder, and macOS allows 104 characters for the
			// whole path.
			return new DebugSession("powershell:debug:" + id, "od-ps-" + id[..16],
				Path.Combine(sessionFolder, "debug-" + id + ".json"), Path.Combine(sessionFolder, "debug-" + id + ".log"));
		}
	}

	/// <summary>The session file PowerShell Editor Services writes once it has started.</summary>
	public static class SessionDetails
	{
		/// <summary>The debug service's pipe, as a pipe client names it; null until the file says the service started.</summary>
		public static string? TryReadDebugPipe(string json)
		{
			try {
				using var document = JsonDocument.Parse(json);
				var root = document.RootElement;
				if (root.ValueKind != JsonValueKind.Object
					|| !root.TryGetProperty("status", out var status) || status.GetString() != "started"
					|| !root.TryGetProperty("debugServicePipeName", out var pipe) || pipe.ValueKind != JsonValueKind.String)
					return null;
				string name = pipe.GetString()!;
				// Windows names the pipe in full; a pipe client wants the name alone. On Unix it is a socket path, used as is.
				const string WindowsPrefix = @"\\.\pipe\";
				return name.StartsWith(WindowsPrefix, StringComparison.OrdinalIgnoreCase) ? name[WindowsPrefix.Length..] : name;
			} catch (JsonException) {
				// Still being written.
				return null;
			}
		}

		public static async Task<string?> WaitForDebugPipeAsync(string path, TimeSpan timeout, CancellationToken cancellationToken)
		{
			var stopwatch = Stopwatch.StartNew();
			while (stopwatch.Elapsed < timeout) {
				if (File.Exists(path)) {
					try {
						string? pipe = TryReadDebugPipe(await File.ReadAllTextAsync(path, cancellationToken));
						if (pipe != null)
							return pipe;
					} catch (IOException) {
						// Still being written.
					}
				}
				await Task.Delay(200, cancellationToken);
			}
			return null;
		}
	}

	/// <summary>
	/// Passes a debug session between the IDE's adapter (through the relay) and the debug console, unchanged, and calls
	/// back when the console asks for a key press.
	/// </summary>
	public static class DebugBridge
	{
		public const string SendKeyPressEvent = "powerShell/sendKeyPress";

		/// <summary>
		/// Waits for the relay, passes the session on until either side ends, then calls <paramref name="ended"/>; also when the
		/// relay never connects or the session fails.
		/// </summary>
		public static async Task RunAsync(NamedPipeServerStream ide, Stream console, TimeSpan connectTimeout, Func<Task> pressKey, Func<Task> ended)
		{
			try {
				using (ide)
				using (console) {
					using (var waiting = new CancellationTokenSource(connectTimeout))
						await ide.WaitForConnectionAsync(waiting.Token);
					await PumpAsync(ide, console, pressKey);
				}
			} finally {
				await ended();
			}
		}

		/// <summary>Copies both ways until either side ends.</summary>
		public static async Task PumpAsync(Stream ide, Stream console, Func<Task> pressKey)
		{
			Task toConsole = ide.CopyToAsync(console);
			Task toIde = CopyWatchingAsync(console, ide, pressKey);
			await Task.WhenAny(toConsole, toIde);
		}

		static async Task CopyWatchingAsync(Stream from, Stream to, Func<Task> pressKey)
		{
			var scanner = new DapEventScanner();
			var buffer = new byte[16384];
			int read;
			while ((read = await from.ReadAsync(buffer)) > 0) {
				await to.WriteAsync(buffer.AsMemory(0, read));
				await to.FlushAsync();
				foreach (string name in scanner.Feed(buffer.AsSpan(0, read)))
					if (name == SendKeyPressEvent)
						await pressKey();
			}
		}
	}

	/// <summary>Reads Debug Adapter Protocol messages out of a byte stream and names the events among them.</summary>
	public sealed class DapEventScanner
	{
		static readonly byte[] HeaderEnd = "\r\n\r\n"u8.ToArray();
		readonly List<byte> pending = new();

		public IReadOnlyList<string> Feed(ReadOnlySpan<byte> bytes)
		{
			pending.AddRange(bytes.ToArray());
			var events = new List<string>();
			while (true) {
				byte[] data = pending.ToArray();
				int headerEnd = data.AsSpan().IndexOf(HeaderEnd);
				if (headerEnd < 0)
					break;
				int? length = ContentLength(Encoding.ASCII.GetString(data, 0, headerEnd));
				if (length == null) {
					// Not a message header: drop it and look for the next one.
					pending.RemoveRange(0, headerEnd + HeaderEnd.Length);
					continue;
				}
				int start = headerEnd + HeaderEnd.Length;
				if (data.Length < start + length.Value)
					break;
				string? name = EventName(data.AsSpan(start, length.Value));
				if (name != null)
					events.Add(name);
				pending.RemoveRange(0, start + length.Value);
			}
			return events;
		}

		static int? ContentLength(string header)
		{
			foreach (string line in header.Split("\r\n")) {
				int colon = line.IndexOf(':');
				if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
					&& int.TryParse(line[(colon + 1)..].Trim(), out int length) && length >= 0)
					return length;
			}
			return null;
		}

		static string? EventName(ReadOnlySpan<byte> body)
		{
			try {
				var reader = new Utf8JsonReader(body);
				using var document = JsonDocument.ParseValue(ref reader);
				var root = document.RootElement;
				return root.ValueKind == JsonValueKind.Object
					&& root.TryGetProperty("type", out var type) && type.GetString() == "event"
					&& root.TryGetProperty("event", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
			} catch (JsonException) {
				return null;
			}
		}
	}
}

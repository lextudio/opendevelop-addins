using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace OpenDevelop.VersoNotebook
{
	/// <summary>
	/// One notebook in one Verso.Host process, spoken to as the Verso VS Code extension does: line-delimited JSON-RPC 2.0
	/// on the process's standard input and output (Verso's src/Verso.Host/Protocol/MethodNames.cs). Every request but the
	/// first carries the notebookId the host gave in its notebook/open answer.
	/// </summary>
	public sealed class VersoHostSession : IVersoNotebookSession, IDisposable
	{
		static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

		readonly Process process;
		readonly StreamWriter input;
		readonly object writeGate = new();
		readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode>> pending = new();
		readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
		readonly StringBuilder errorLog = new();
		long nextId;
		string notebookId;
		volatile Exception lost;

		public event EventHandler<CellOutputsChanged> OutputsChanged;
		public event EventHandler<CellStateChanged> StateChanged;

		VersoHostSession(Process process)
		{
			this.process = process;
			input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = false };
			_ = Task.Run(ReadLoopAsync);
			process.ErrorDataReceived += (_, e) => {
				if (e.Data != null)
					lock (errorLog)
						errorLog.AppendLine(e.Data);
			};
			process.BeginErrorReadLine();
		}

		/// <summary>Text the host wrote to standard error (its own diagnostics).</summary>
		public string ErrorLog {
			get { lock (errorLog) return errorLog.ToString(); }
		}

		/// <summary>
		/// Starts Verso.Host with <paramref name="dotnetPath"/>, the dotnet of the SDK chosen in Tools &gt; Options, and
		/// waits for its host/ready notification.
		/// </summary>
		public static async Task<VersoHostSession> StartAsync(string dotnetPath, string hostDll, string workingDirectory, CancellationToken cancellationToken)
		{
			var info = new ProcessStartInfo(dotnetPath) {
				RedirectStandardInput = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				UseShellExecute = false,
				StandardOutputEncoding = Encoding.UTF8,
				StandardErrorEncoding = Encoding.UTF8,
				WorkingDirectory = workingDirectory,
			};
			info.ArgumentList.Add(hostDll);
			// The host runs on the chosen SDK's runtime only: nothing the IDE inherited may point it at another root.
			foreach (string name in new[] { "DOTNET_ROOT", "DOTNET_ROOT_ARM64", "DOTNET_ROOT_X64", "DOTNET_HOST_PATH", "MSBuildSDKsPath", "MSBUILD_EXE_PATH", "MSBuildExtensionsPath" })
				info.Environment.Remove(name);
			info.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(dotnetPath);
			info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
			var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start " + dotnetPath);
			var session = new VersoHostSession(process);
			using (cancellationToken.Register(() => session.ready.TrySetCanceled()))
			using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
			using (timeout.Token.Register(() => session.ready.TrySetException(new TimeoutException("Verso.Host did not report host/ready within 60 seconds.\n" + session.ErrorLog))))
				try {
					await session.ready.Task.ConfigureAwait(false);
				} catch {
					session.Dispose();
					throw;
				}
			return session;
		}

		async Task ReadLoopAsync()
		{
			try {
				var output = process.StandardOutput;
				string line;
				while ((line = await output.ReadLineAsync().ConfigureAwait(false)) != null) {
					if (line.Length == 0)
						continue;
					JsonNode message;
					try {
						message = JsonNode.Parse(line);
					} catch (JsonException) {
						continue; // not ours: the host's stdout belongs to the protocol, but be lenient
					}
					if (message == null)
						continue;
					if (message["id"] is JsonValue idValue && idValue.TryGetValue(out long id) && message["method"] == null) {
						if (pending.TryRemove(id, out var tcs)) {
							if (message["error"] is JsonNode error)
								tcs.TrySetException(new InvalidOperationException((string)error["message"] ?? "Verso.Host error"));
							else
								tcs.TrySetResult(message["result"]);
						}
						continue;
					}
					OnNotification((string)message["method"], message["params"]);
				}
			} catch (Exception ex) {
				ready.TrySetException(ex);
			}
			lost = new IOException("Verso.Host exited.\n" + ErrorLog);
			ready.TrySetException(lost);
			foreach (var entry in pending)
				entry.Value.TrySetException(lost);
		}

		void OnNotification(string method, JsonNode parameters)
		{
			switch (method) {
				case "host/ready":
					ready.TrySetResult();
					break;
				case "output/update":
					OutputsChanged?.Invoke(this, new CellOutputsChanged((string)parameters?["cellId"], ReadOutputs(parameters?["outputs"])));
					break;
				case "cell/executionState":
					StateChanged?.Invoke(this, new CellStateChanged((string)parameters?["cellId"], (string)parameters?["state"]));
					break;
				// input/request, variable/changed, kernel/restartRequested, debug/stateChanged ... are not handled in the spike.
			}
		}

		async Task<JsonNode> RequestAsync(string method, object parameters, CancellationToken cancellationToken)
		{
			long id = Interlocked.Increment(ref nextId);
			var tcs = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);
			pending[id] = tcs;
			JsonObject body = parameters == null ? new JsonObject() : JsonSerializer.SerializeToNode(parameters, Json)!.AsObject();
			if (notebookId != null && !body.ContainsKey("notebookId"))
				body["notebookId"] = notebookId;
			var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = body };
			if (lost is Exception gone) {
				pending.TryRemove(id, out _);
				throw new IOException(gone.Message, gone);
			}
			lock (writeGate) {
				input.WriteLine(message.ToJsonString());
				input.Flush();
			}
			using (cancellationToken.Register(() => { if (pending.TryRemove(id, out var t)) t.TrySetCanceled(); }))
				return await tcs.Task.ConfigureAwait(false);
		}

		static IReadOnlyList<CellOutput> ReadOutputs(JsonNode outputs)
			=> outputs is JsonArray array
				? array.Select(o => new CellOutput((string)o?["mimeType"] ?? "text/plain", (string)o?["content"] ?? "",
					(bool?)o?["isError"] ?? false, (string)o?["errorName"])).ToList()
				: Array.Empty<CellOutput>();

		public async Task<NotebookSnapshot> OpenAsync(string content, string filePath, CancellationToken cancellationToken)
		{
			if (notebookId != null)
				await RequestAsync("notebook/close", null, cancellationToken).ConfigureAwait(false);
			notebookId = null;
			var result = await RequestAsync("notebook/open", new {
				content,
				filePath,
				workingDir = Path.GetDirectoryName(filePath),
			}, cancellationToken).ConfigureAwait(false);
			notebookId = (string)result["notebookId"];
			var cells = (result["cells"] as JsonArray ?? new JsonArray()).Select(c => new CellSnapshot(
				(string)c["id"], (string)c["type"] ?? "code", (string)c["language"], (string)c["source"] ?? "", ReadOutputs(c["outputs"]))).ToList();
			return new NotebookSnapshot((string)result["defaultKernel"] ?? "csharp", cells);
		}

		public async Task<CellSnapshot> InsertCellAsync(int index, string type, string language, CancellationToken cancellationToken)
		{
			var c = await RequestAsync("cell/insert", new { index, type, language, source = "" }, cancellationToken).ConfigureAwait(false);
			return new CellSnapshot((string)c["id"], (string)c["type"] ?? type, (string)c["language"], (string)c["source"] ?? "", ReadOutputs(c["outputs"]));
		}

		public Task RemoveCellAsync(string cellId, CancellationToken cancellationToken)
			=> RequestAsync("cell/remove", new { cellId }, cancellationToken);

		public Task MoveCellAsync(int fromIndex, int toIndex, CancellationToken cancellationToken)
			=> RequestAsync("cell/move", new { fromIndex, toIndex }, cancellationToken);

		public Task ClearOutputsAsync(CancellationToken cancellationToken)
			=> RequestAsync("output/clearAll", null, cancellationToken);

		public Task UpdateSourceAsync(string cellId, string source, CancellationToken cancellationToken)
			=> RequestAsync("cell/updateSource", new { cellId, source }, cancellationToken);

		public async Task<CellRunResult> RunCellAsync(string cellId, CancellationToken cancellationToken)
		{
			var r = await RequestAsync("execution/run", new { cellId }, cancellationToken).ConfigureAwait(false);
			return new CellRunResult((string)r["cellId"], (string)r["status"], (int?)r["executionCount"] ?? 0,
				(double?)r["elapsedMs"] ?? 0, ReadOutputs(r["outputs"]), (string)r["errorMessage"]);
		}

		public Task CancelAsync(CancellationToken cancellationToken)
			=> RequestAsync("execution/cancel", null, cancellationToken);

		public Task RestartKernelAsync(CancellationToken cancellationToken)
			=> RequestAsync("kernel/restart", null, cancellationToken);

		public async Task<IReadOnlyList<CompletionEntry>> GetCompletionsAsync(string cellId, string code, int cursorPosition, CancellationToken cancellationToken)
		{
			var r = await RequestAsync("kernel/getCompletions", new { cellId, code, cursorPosition }, cancellationToken).ConfigureAwait(false);
			return (r?["items"] as JsonArray ?? new JsonArray()).Select(i => new CompletionEntry(
				(string)i["displayText"], (string)i["insertText"], (string)i["kind"], (string)i["description"])).ToList();
		}

		public async Task<IReadOnlyList<VariableEntry>> ListVariablesAsync(CancellationToken cancellationToken)
		{
			var r = await RequestAsync("variable/list", null, cancellationToken).ConfigureAwait(false);
			return (r?["variables"] as JsonArray ?? new JsonArray()).Select(v => new VariableEntry(
				(string)v["name"], (string)v["typeName"], (string)v["valuePreview"])).ToList();
		}

		public async Task<string> SaveAsync(CancellationToken cancellationToken)
		{
			// No format: the host keeps the format of the file it was opened from (.ipynb stays Jupyter).
			var r = await RequestAsync("notebook/save", null, cancellationToken).ConfigureAwait(false);
			return (string)r["content"] ?? "";
		}

		public void Dispose()
		{
			try {
				if (!process.HasExited) {
					lock (writeGate) {
						input.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"host/shutdown\",\"params\":{}}");
						input.Flush();
					}
					if (!process.WaitForExit(3000))
						process.Kill(entireProcessTree: true);
				}
			} catch (Exception ex) when (ex is IOException or InvalidOperationException) {
			}
			process.Dispose();
		}
	}
}

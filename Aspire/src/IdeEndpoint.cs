using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using ICSharpCode.CloudTools;

namespace ICSharpCode.Aspire
{
	/// <summary>A service that Aspire asks the IDE to run. Its variables can hold secrets, so its text does not name them.</summary>
	public sealed record ServiceRequest(string ProjectPath, bool UseLaunchProfile, string? LaunchProfile, IReadOnlyList<string>? Arguments,
		IReadOnlyDictionary<string, string> Environment, string? Configuration)
	{
		public override string ToString() => ProjectPath;
	}

	/// <summary>What a service the IDE runs reports to Aspire.</summary>
	public interface IServiceEvents
	{
		void Started(int processId);
		void Output(string line, bool isError);
		void Ended(int? exitCode);
	}

	/// <summary>Runs the services for the <see cref="IdeEndpoint"/>.</summary>
	public interface IServiceRunner
	{
		/// <summary>Returns when the service was started; the way to stop it.</summary>
		Task<Func<Task>> StartAsync(ServiceRequest request, IServiceEvents events, CancellationToken cancellationToken);
	}

	/// <summary>
	/// The IDE's side of Aspire's IDE execution protocol: Aspire's orchestrator (DCP) asks here for each .NET service to be run instead of
	/// starting it itself, and hears back about its process, output and end. It listens on this machine only and wants a token with every
	/// request, which only the AppHost it was made for is given.
	/// </summary>
	public sealed class IdeEndpoint : IDisposable
	{
		static readonly string[] Versions = { "2024-03-03", "2024-04-23", "2025-10-01" };

		readonly HttpListener listener = new();
		readonly IServiceRunner runner;
		readonly Channel<string> notifications = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
		readonly CancellationTokenSource closed = new();
		readonly Dictionary<string, Func<Task>> sessions = new();
		readonly string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
		readonly int port;

		public IdeEndpoint(IServiceRunner runner)
		{
			this.runner = runner;
			// HttpListener cannot choose a free port itself, and another program can take the one found here first.
			for (int attempt = 0; ; attempt++) {
				port = FreePort();
				listener.Prefixes.Clear();
				listener.Prefixes.Add($"http://localhost:{port}/");
				try {
					listener.Start();
					break;
				} catch (HttpListenerException) when (attempt < 5) {
				} catch (HttpListenerException ex) {
					throw new AspireException("Cannot listen for Aspire on this machine: " + ex.Message);
				}
			}
			_ = AcceptAsync();
		}

		/// <summary>What the AppHost needs to find this endpoint. The port is given with its host: the dashboard cannot use a bare number.</summary>
		public IReadOnlyDictionary<string, string> Environment => new Dictionary<string, string> {
			["DEBUG_SESSION_PORT"] = "localhost:" + port,
			["DEBUG_SESSION_TOKEN"] = token,
		};

		static int FreePort()
		{
			using var probe = new TcpListener(IPAddress.Loopback, 0);
			probe.Start();
			return ((IPEndPoint)probe.LocalEndpoint).Port;
		}

		async Task AcceptAsync()
		{
			while (!closed.IsCancellationRequested) {
				HttpListenerContext context;
				try {
					context = await listener.GetContextAsync().ConfigureAwait(false);
				} catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException) {
					return;
				}
				_ = HandleAsync(context);
			}
		}

		async Task HandleAsync(HttpListenerContext context)
		{
			try {
				var (method, path) = (context.Request.HttpMethod, context.Request.Url?.AbsolutePath.TrimEnd('/') ?? "");
				if (!IsAuthorized(context.Request.Headers["Authorization"])) {
					Respond(context, 401);
				} else if (method == "GET" && path == "/info") {
					Respond(context, 200, new JsonObject {
						["protocols_supported"] = new JsonArray(Versions.Select(v => (JsonNode)v).ToArray()),
						["supported_launch_configurations"] = new JsonArray("project"),
					});
				} else if (method == "GET" && path == "/run_session/notify" && context.Request.IsWebSocketRequest) {
					await NotifyAsync((await context.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket).ConfigureAwait(false);
				} else if (method == "PUT" && path == "/run_session") {
					await StartAsync(context).ConfigureAwait(false);
				} else if (method == "DELETE" && path.StartsWith("/run_session/", StringComparison.Ordinal)) {
					Respond(context, await StopAsync(path["/run_session/".Length..]).ConfigureAwait(false) ? 200 : 204);
				} else {
					Respond(context, 404);
				}
			} catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException or IOException or WebSocketException or OperationCanceledException) {
				// The other side went away, or this one is closing.
			}
		}

		bool IsAuthorized(string? header)
			=> CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header ?? ""), Encoding.UTF8.GetBytes("Bearer " + token));

		static void Respond(HttpListenerContext context, int status, JsonObject? body = null, string? location = null)
		{
			context.Response.StatusCode = status;
			if (location != null)
				context.Response.Headers["Location"] = location;
			if (body != null) {
				context.Response.ContentType = "application/json";
				context.Response.Close(Encoding.UTF8.GetBytes(body.ToJsonString()), willBlock: false);
			} else {
				context.Response.Close();
			}
		}

		async Task StartAsync(HttpListenerContext context)
		{
			var id = Guid.NewGuid().ToString("N");
			try {
				using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
				var request = ReadRequest(await reader.ReadToEndAsync(closed.Token).ConfigureAwait(false));
				var stop = await runner.StartAsync(request, new Events(this, id), closed.Token).ConfigureAwait(false);
				lock (sessions)
					sessions[id] = stop;
				if (closed.IsCancellationRequested)
					await StopAsync(id).ConfigureAwait(false);
			} catch (Exception ex) when (ex is not (HttpListenerException or ObjectDisposedException or OperationCanceledException)) {
				// Aspire shows the message in the service's log.
				Respond(context, ex is AspireException ? 400 : 500, new JsonObject { ["error"] = new JsonObject { ["code"] = "StartFailed", ["message"] = ex.Message } });
				return;
			}
			Respond(context, 201, location: $"http://localhost:{port}/run_session/{id}");
		}

		async Task<bool> StopAsync(string id)
		{
			Func<Task>? stop;
			lock (sessions)
				if (!sessions.Remove(id, out stop))
					return false;
			try {
				await stop().ConfigureAwait(false);
			} catch (Exception ex) when (ex is not OperationCanceledException) {
				// It has ended already, or the IDE is closing.
			}
			return true;
		}

		/// <summary>Reads a run session request. No message quotes it: it carries the service's secrets.</summary>
		public static ServiceRequest ReadRequest(string json)
		{
			if (JsonRead.Parse(json, _ => new AspireException("Aspire sent a request that is not JSON.")) is not { } request)
				throw new AspireException("Aspire sent an empty request.");
			if (JsonRead.Get(request, "launch_configurations") is not { ValueKind: JsonValueKind.Array } configurations
				|| configurations.EnumerateArray().FirstOrDefault(c => JsonRead.String(JsonRead.Get(c, "type")) == "project") is not { ValueKind: JsonValueKind.Object } project
				|| JsonRead.String(JsonRead.Get(project, "project_path")) is not { Length: > 0 } path)
				throw new AspireException("OpenDevelop runs .NET projects only.");
			var environment = new Dictionary<string, string>();
			if (JsonRead.Get(request, "env") is { ValueKind: JsonValueKind.Array } variables)
				foreach (var variable in variables.EnumerateArray())
					if (JsonRead.String(JsonRead.Get(variable, "name")) is { Length: > 0 } name)
						environment[name] = JsonRead.String(JsonRead.Get(variable, "value")) ?? "";
			return new ServiceRequest(path,
				JsonRead.Get(project, "disable_launch_profile") is not { ValueKind: JsonValueKind.True },
				JsonRead.String(JsonRead.Get(project, "launch_profile")),
				JsonRead.Get(request, "args") is { ValueKind: JsonValueKind.Array } arguments ? arguments.EnumerateArray().Select(a => a.GetString() ?? "").ToArray() : null,
				environment,
				JsonRead.String(JsonRead.Get(project, "build_configuration")));
		}

		void Notify(string type, string id, JsonObject notification)
		{
			notification["notification_type"] = type;
			notification["session_id"] = id;
			notifications.Writer.TryWrite(notification.ToJsonString());
		}

		async Task NotifyAsync(WebSocket socket)
		{
			using (socket) {
				using var gone = CancellationTokenSource.CreateLinkedTokenSource(closed.Token);
				// Reading answers pings and notices the end; Aspire sends nothing else.
				var reading = ReadToEndAsync(socket, gone);
				try {
					await foreach (var line in notifications.Reader.ReadAllAsync(gone.Token).ConfigureAwait(false))
						await socket.SendAsync(Encoding.UTF8.GetBytes(line + "\n"), WebSocketMessageType.Text, true, gone.Token).ConfigureAwait(false);
				} catch (OperationCanceledException) {
				}
				await reading.ConfigureAwait(false);
			}
		}

		static async Task ReadToEndAsync(WebSocket socket, CancellationTokenSource gone)
		{
			var buffer = new byte[1024];
			try {
				while ((await socket.ReceiveAsync(buffer, gone.Token).ConfigureAwait(false)).MessageType != WebSocketMessageType.Close) { }
			} catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException) {
			}
			gone.Cancel();
		}

		/// <summary>Stops the services that still run and closes the endpoint. Aspire stops them before it ends, but not when it was killed.</summary>
		public void Dispose()
		{
			closed.Cancel();
			string[] left;
			lock (sessions)
				left = sessions.Keys.ToArray();
			foreach (var id in left)
				_ = StopAsync(id);
			listener.Close();
		}

		sealed class Events(IdeEndpoint owner, string id) : IServiceEvents
		{
			public void Started(int processId) => owner.Notify("processRestarted", id, new JsonObject { ["pid"] = processId });
			public void Output(string line, bool isError) => owner.Notify("serviceLogs", id, new JsonObject { ["is_std_err"] = isError, ["log_message"] = line + "\n" });

			public void Ended(int? exitCode)
			{
				var notification = new JsonObject();
				// An unsigned number in the protocol; a crash on Windows is a negative one here.
				if (exitCode is { } code)
					notification["exit_code"] = unchecked((uint)code);
				owner.Notify("sessionTerminated", id, notification);
			}
		}
	}
}

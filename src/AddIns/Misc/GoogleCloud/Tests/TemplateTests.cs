using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace GoogleCloud.Tests;

/// <summary>
/// The cloudrun-web template as a user gets it: installed into a private template hive (the user's own templates are
/// untouched), instantiated, built, and started the way Cloud Run starts a container, with PORT set.
/// </summary>
public class TemplateTests
{
	static string Dotnet => Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";

	static string TemplateDirectory()
	{
		for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent) {
			var candidate = Path.Combine(dir.FullName, "Templates", "CloudRunWeb");
			if (File.Exists(Path.Combine(candidate, ".template.config", "template.json")))
				return candidate;
		}
		throw new DirectoryNotFoundException("Templates/CloudRunWeb was not found above " + AppContext.BaseDirectory);
	}

	static async Task<string> RunAsync(string workingDirectory, CancellationToken ct, params string[] arguments)
	{
		var psi = new ProcessStartInfo(Dotnet) { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
		foreach (var a in arguments)
			psi.ArgumentList.Add(a);
		psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
		psi.Environment["DOTNET_NOLOGO"] = "1";
		using var process = Process.Start(psi)!;
		var output = process.StandardOutput.ReadToEndAsync(ct);
		var error = process.StandardError.ReadToEndAsync(ct);
		await process.WaitForExitAsync(ct);
		var text = await output + await error;
		Assert.True(process.ExitCode == 0, $"dotnet {string.Join(' ', arguments)} failed ({process.ExitCode}):\n{text}");
		return text;
	}

	static int FreePort()
	{
		using var listener = new TcpListener(IPAddress.Loopback, 0);
		listener.Start();
		return ((IPEndPoint)listener.LocalEndpoint).Port;
	}

	[Fact]
	public async Task CloudRunWebTemplateBuildsAndAnswersOnThePortCloudRunProvides()
	{
		using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeout.CancelAfter(TimeSpan.FromMinutes(4));
		var ct = timeout.Token;
		var root = Path.Combine(Path.GetTempPath(), "od-gcloud-template-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(root);
		try {
			var hive = Path.Combine(root, "hive");
			await RunAsync(root, ct, "new", "install", TemplateDirectory(), "--debug:custom-hive", hive);
			var listed = await RunAsync(root, ct, "new", "list", "cloudrun-web", "--debug:custom-hive", hive);
			Assert.Contains("cloudrun-web", listed);
			await RunAsync(root, ct, "new", "cloudrun-web", "-n", "Demo.Service", "-o", Path.Combine(root, "app"), "--debug:custom-hive", hive);
			var app = Path.Combine(root, "app");
			Assert.True(File.Exists(Path.Combine(app, "Demo.Service.csproj")), "The template did not rename its project to the chosen name.");
			await RunAsync(app, ct, "build", "-c", "Release", "-o", Path.Combine(root, "out"));

			var port = FreePort();
			var psi = new ProcessStartInfo(Dotnet) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
			psi.ArgumentList.Add(Path.Combine(root, "out", "Demo.Service.dll"));
			psi.Environment["PORT"] = port.ToString();
			psi.Environment.Remove("ASPNETCORE_URLS");
			psi.Environment.Remove("DOTNET_URLS");
			using var server = Process.Start(psi)!;
			try {
				using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
				string? body = null;
				for (int i = 0; i < 60 && body == null && !server.HasExited; i++) {
					try { body = await http.GetStringAsync($"http://127.0.0.1:{port}/", ct); }
					catch (HttpRequestException) { await Task.Delay(500, ct); }
				}
				Assert.True(body != null, "The service did not answer on PORT=" + port + ".\n" + (server.HasExited ? await server.StandardError.ReadToEndAsync(ct) : ""));
				Assert.Equal("Hello from Cloud Run", body);
			} finally {
				if (!server.HasExited) server.Kill(entireProcessTree: true);
			}
		} finally {
			try { Directory.Delete(root, recursive: true); } catch (IOException) { }
		}
	}
}

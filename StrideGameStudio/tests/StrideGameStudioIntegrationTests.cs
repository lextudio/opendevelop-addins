using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using OpenDevelop.IntegrationTests;
using Xunit;

namespace Stride.OpenDevelop.AddIn.Tests;

/// <summary>
/// The Stride add-in, end to end: open a real game (Stride's First Person Shooter template), see its assets in the Projects pad,
/// edit a script, build and run the game, debug it, and open a scene in the editor. Each test has an IDE of its own, with the
/// build output of the add-in passed through <c>-addindir:</c>, and a copy of the game, whose projects refer to the packs beside it.
/// Needs STRIDE_ADDIN_DIR (the build output of the add-in) and OD_IT_IDE_DLL (OpenDevelop.dll of the host under test); skipped
/// otherwise. The game comes from the Stride submodule, or from STRIDE_CHECKOUT_ROOT.
/// </summary>
public sealed class StrideGameStudioIntegrationTests : IDisposable
{
	readonly string work = StrideAddInPaths.NewWorkFolder();
	string gameDir = "", gameProjectPath = "", gameScriptPath = "", scenePath = "";

	static string StrideRoot =>
		Environment.GetEnvironmentVariable("STRIDE_CHECKOUT_ROOT") ?? Path.Combine(StrideAddInPaths.Repository, "externals", "stride");

	async Task<IsolatedIde> StartAsync()
	{
		string? addIn = Environment.GetEnvironmentVariable("STRIDE_ADDIN_DIR");
		string templates = Path.Combine(StrideRoot, "samples", "Templates");
		Assert.SkipUnless(Directory.Exists(addIn) && Directory.Exists(templates) && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OD_IT_IDE_DLL")),
			"Set STRIDE_ADDIN_DIR (build output of the add-in) and OD_IT_IDE_DLL (host OpenDevelop.dll); the Stride submodule has the game.");
		StrideAddInPaths.CopyGame(templates, work);
		string root = Path.Combine(work, "FirstPersonShooter", "FirstPersonShooter");
		gameDir = Path.Combine(root, "FirstPersonShooter.Game");
		gameProjectPath = Path.Combine(gameDir, "FirstPersonShooter.Game.csproj");
		gameScriptPath = Path.Combine(gameDir, "Player", "PlayerController.cs");
		scenePath = Path.Combine(root, "Assets", "MainScene.sdscene");
		var ide = await IsolatedIde.StartAsync(Directory.CreateDirectory(Path.Combine(work, "config")).FullName,
			new Dictionary<string, string?>(), "-addindir:" + addIn);
		try {
			await StrideAddInPaths.SelectDotNetAsync(ide);
			return ide;
		} catch {
			ide.Dispose();
			throw;
		}
	}

	/// <summary>Has the add-in make the project that starts the game, and returns its path.</summary>
	static async Task<string> EnsureLauncherAsync(IsolatedIde app)
	{
		var launcher = await app.InvokeAsync("od.stride.ensure-launcher");
		Assert.True(launcher.GetProperty("success").GetBoolean(), launcher.ToString());
		string path = launcher.GetProperty("launcherProjectPath").GetString()!;
		Assert.True(File.Exists(path), "Launcher project was not created at " + path);
		Assert.True(launcher.GetProperty("setAsStartupProject").GetBoolean(),
			"The launcher was not made the startup project, so Run and Debug have nothing to start.");
		return path;
	}

	public void Dispose()
	{
		try { Directory.Delete(work, true); } catch (IOException) { }
	}

	/// <summary>
	/// The scene editor: the game draws into the document, a click selects the entity under it, nothing is drawn while another
	/// document covers it, closing it ends the game, and looking at a scene changes no file.
	/// </summary>
	[Fact]
	public async Task Scene_IsDrawnInTheDocument_TakesClicks_AndRestsWhileHidden()
	{
		using var app = await StartAsync();
		var opened = await app.InvokeAsync("od.open-solution", gameProjectPath);
		Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
		string sceneBefore = File.ReadAllText(scenePath);
		var besideIde = WrittenBesideIde();

		await app.InvokeAsync("od.open-file", scenePath);
		var status = await WaitForSceneAsync(app, s => s.GetProperty("running").GetBoolean() && s.GetProperty("colors").GetInt32() > 50, "to be drawn");
		Assert.True(status.GetProperty("width").GetInt32() > 100 && status.GetProperty("height").GetInt32() > 100, status.ToString());

		// The floor or a wall of the arena is under some of these points, whatever the shape of the view
		foreach (double y in new[] { 0.5, 0.7, 0.9 }) {
			await app.InvokeAsync("od.stride.click", 0.5, y);
			await Task.Delay(1000);
			status = await app.InvokeAsync("od.stride.scene-status");
			if (status.GetProperty("selected").GetArrayLength() > 0)
				break;
		}
		Assert.True(status.GetProperty("selected").GetArrayLength() > 0, $"No click selected an entity: {status}\n{app.Output}");

		await app.InvokeAsync("od.open-file", gameScriptPath);
		await Task.Delay(1000);
		int hidden = (await app.InvokeAsync("od.stride.scene-status")).GetProperty("frames").GetInt32();
		await Task.Delay(2000);
		Assert.InRange((await app.InvokeAsync("od.stride.scene-status")).GetProperty("frames").GetInt32() - hidden, 0, 2);

		await app.InvokeAsync("od.open-file", scenePath);
		await WaitForSceneAsync(app, s => s.GetProperty("frames").GetInt32() > hidden + 20, "to be drawn again");
		await app.InvokeAsync("od.close-active-view");
		await WaitForSceneAsync(app, s => !s.GetProperty("running").GetBoolean(), "to end");
		Assert.True((await app.InvokeAsync("od.active-view")).ValueKind == JsonValueKind.Object, app.Output);
		Assert.Equal(sceneBefore, File.ReadAllText(scenePath));
		// The engine keeps its caches in the user's folder: that of the IDE can be read-only, or signed
		Assert.Equal(besideIde, WrittenBesideIde());
	}

	/// <summary>The files and folders beside the IDE's program where the engine writes by default, with the time of their last change.</summary>
	static string[] WrittenBesideIde()
	{
		string ide = Path.GetDirectoryName(Environment.GetEnvironmentVariable("OD_IT_IDE_DLL"))!;
		return new[] { "cache", "local", "roaming", "data" }
			.Select(name => Path.Combine(ide, name))
			.Where(Directory.Exists)
			.SelectMany(folder => Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Prepend(folder))
			.Select(path => $"{path} {File.GetLastWriteTimeUtc(path):O}")
			.Order(StringComparer.Ordinal)
			.ToArray();
	}

	[Fact]
	public async Task Scene_ThatIsClosed_GivesItsMemoryBack()
	{
		using var app = await StartAsync();
		await app.InvokeAsync("od.open-solution", gameProjectPath);
		// The first rounds load the engine and fill the caches of the session
		const int warmUp = 3, rounds = 8;
		var megabytes = new List<long>();
		for (int round = 1; round <= rounds; round++) {
			await app.InvokeAsync("od.open-file", scenePath);
			await WaitForSceneAsync(app, s => s.GetProperty("running").GetBoolean() && s.GetProperty("colors").GetInt32() > 50, "to be drawn");
			await app.InvokeAsync("od.close-active-view");
			await WaitForSceneAsync(app, s => !s.GetProperty("running").GetBoolean(), "to end");
			megabytes.Add((await app.InvokeAsync("od.perf.timeline")).GetProperty("workingSetMB").GetInt64());
		}
		// One scene kept in memory each time is some hundred megabytes
		TestContext.Current.TestOutputHelper?.WriteLine("Megabytes after each round: " + string.Join(", ", megabytes));
		Assert.True(megabytes[^1] - megabytes[warmUp - 1] < 300, "The memory of closed scenes is not given back: " + string.Join(", ", megabytes));
	}

	static async Task<JsonElement> WaitForSceneAsync(IsolatedIde app, Func<JsonElement, bool> condition, string what)
	{
		JsonElement status = default;
		bool met = await OpenDevelopAppFixture.PollUntilAsync(async () => {
			status = await app.InvokeAsync("od.stride.scene-status");
			return condition(status);
		}, TimeSpan.FromSeconds(180));
		Assert.True(met, $"Waited for the scene {what}: {status}\n{app.Output}");
		return status;
	}

	[Fact]
	public async Task StrideGame_OpenEditInspectRun()
	{
		using var app = await StartAsync();

		// ── 1. OPEN — load the Stride game project ────────────────────────────────────────────
		var opened = await app.InvokeAsync("od.open-solution", gameProjectPath);
		Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

		// The .sdpkg-backed Assets subtree must appear under the game project in the Projects pad.
		var browser = await app.InvokeAsync("od.project-browser-state", "FirstPersonShooter.Game");
		Assert.True(browser.GetProperty("success").GetBoolean(), browser.ToString());
		var projectNode = browser.GetProperty("project");
		var assets = FindNode(projectNode, n => n.GetProperty("name").GetString() == "Assets");
		Assert.NotNull(assets);
		var assetsNode = assets!.Value;
		Assert.Equal("Folder", assetsNode.GetProperty("kind").GetString());

		// The virtual asset tree is derived from the .sdpkg AssetFolders (../Assets, Effects), so
		// the Assets subtree must contain at least one folder and one file somewhere (nesting is
		// package-dependent: the root "Assets" node typically wraps a folder of the same name that
		// holds the actual asset files). Assert recursively rather than on direct children.
		var allNodes = Flatten(assetsNode).ToList();
		Assert.Contains(allNodes, n => n.GetProperty("kind").GetString() == "Folder");
		Assert.Contains(allNodes, n => n.GetProperty("kind").GetString() == "File");
		Assert.True(allNodes.Any(n => n.GetProperty("kind").GetString() == "File"
			&& n.GetProperty("name").GetString()!.EndsWith(".sdscene", StringComparison.OrdinalIgnoreCase)),
			"The .sdpkg scene asset should surface as a File node: " + assetsNode);

		// ── 2. EDIT — open a game script for editing ─────────────────────────────────────────
		var script = await app.InvokeAsync("od.open-file", gameScriptPath);
		Assert.True(script.GetProperty("opened").GetBoolean(), script.ToString());
		var active = await WaitForActiveEditorAsync(app);
		Assert.True(active.GetProperty("active").GetBoolean(), active.ToString());
		Assert.True(active.GetProperty("isAvalonEdit").GetBoolean(),
			"The game script should open in the AvalonEdit text editor: " + active);
		Assert.True(active.GetProperty("textLength").GetInt32() > 0, "Script should have content: " + active);

		// ── 3. INSPECT — the tree/editor hold after the edit ─────────────────────────────────
		// Tree still intact (project + Assets subtree), and the script is the active view.
		var browserAgain = await app.InvokeAsync("od.project-browser-state", "FirstPersonShooter.Game");
		Assert.True(browserAgain.GetProperty("success").GetBoolean(), browserAgain.ToString());
		var assetsAgain = FindNode(browserAgain.GetProperty("project"), n => n.GetProperty("name").GetString() == "Assets");
		Assert.NotNull(assetsAgain);
		_ = assetsAgain!.Value;
		Assert.Equal("FirstPersonShooter.Game", browserAgain.GetProperty("project").GetProperty("name").GetString());

		var activeAgain = await app.InvokeAsync("od.active-view");
		Assert.Equal(gameScriptPath, activeAgain.GetProperty("fileName").GetString());

		// ── 4. RUN — build the game, then launch it ──────────────────────────────────────────
		// Building runs the Stride SDK asset pipeline (the kept CLI). od.build-solution is NOT
		// usable here yet: it builds only the current (single-project) solution and does not
		// transitively build the game's ProjectReference packs (mannequinModel, VFXPackage, ...),
		// so CSC fails on their missing ref assemblies - that is an open build-integration item
		// (see technote). Build the game csproj directly instead, which builds the packs
		// transitively and exercises the real Stride asset-pipeline build.
		var buildOutput = await BuildProjectAsync(gameProjectPath);
		Assert.True(buildOutput.exitCode == 0, "Stride game build failed:\n" + buildOutput.output);

		// The game project is a class library and cannot be started; the addin's launcher service
		// resolves or generates the startable "<Game>.Desktop" entry project, adds it to the
		// solution, and makes it the startup project. That happens automatically on solution open;
		// calling it explicitly makes the assertion independent of that hook's timing.
		string launcherPath = await EnsureLauncherAsync(app);

		// Building the launcher builds the game and its packs transitively and runs the Stride
		// asset pipeline for the launcher's own platform.
		var launcherBuild = await BuildProjectAsync(launcherPath);
		Assert.True(launcherBuild.exitCode == 0, "Stride launcher build failed:\n" + launcherBuild.output);

		// Run through the IDE's own launch surface: od.run-project reuses IProject.CreateStartInfo
		// (the behavior chain the Debug > Start Without Debugging command uses) but keeps the
		// launched Process, so the smoke check can poll it and stop it again.
		var run = await app.InvokeAsync("od.run-project");
		Assert.True(run.GetProperty("success").GetBoolean(), run.ToString());
		Assert.True(run.GetProperty("processId").GetInt32() > 0, run.ToString());
		try
		{
			// The generated launcher sets GraphicsDeviceManager.SkipBackBufferClampToWindow, which
			// is what keeps this alive on macOS: without it the Vulkan presenter lets the Retina
			// CAMetalLayer extent feed back into the backbuffer size until a texture descriptor
			// exceeds Metal's 16384 cap and the game aborts within seconds (see technote). Staying
			// alive here is therefore a real regression guard on that line, not just a liveness poll.
			await Task.Delay(TimeSpan.FromSeconds(10));
			var status = await app.InvokeAsync("od.run-status");
			Assert.True(status.GetProperty("running").GetBoolean(),
				"The launched game exited instead of running: " + status);
		}
		finally
		{
			await app.InvokeAsync("od.stop-project");
		}
	}

	/// <summary>
	/// The scenario the other two Stride tests don't cover: a GAME developer (not an addin
	/// developer) presses F5 on their game and expects the real debugger to launch it.
	/// <see cref="StrideAddInDebuggingTests.StrideAddInProject_IsStartable_AndDebuggingBreaksInsideTheAddIn"/> only covers
	/// addin projects, which reach the debugger through a different behavior branch
	/// (StartAction=Program + an explicit StartProgram, emitted by the Addin SDK). A game launcher
	/// is an ordinary Exe with neither, so it goes through DotNetStartBehavior's default
	/// StartAction.Project branch and Project.OutputAssemblyFullPath instead - a path no test
	/// exercised, and one that was completely broken on macOS/Linux:
	///
	/// WindowsDebugger.ResolveManagedAssemblyPath has to map the native apphost the project system
	/// hands it to the sibling managed .dll, because the DAP adapter launches the debuggee as
	/// `dotnet &lt;program&gt;`. It used Path.GetFileNameWithoutExtension, which is right for the
	/// Windows "&lt;AssemblyName&gt;.exe" shape but wrong for the EXTENSIONLESS Unix apphost whenever
	/// AssemblyName itself contains a dot: "FirstPersonShooter.Desktop" had ".Desktop" stripped as
	/// if it were an extension, so it probed for a nonexistent "FirstPersonShooter.dll", fell back
	/// to the apphost, and the dotnet muxer rejected the path as a command name ("Could not execute
	/// because the specified command or file was not found ... dotnet-&lt;path&gt; does not exist").
	/// Dotted assembly names are utterly ordinary, so F5 was broken for a large class of projects.
	///
	/// Asserting on the Debug output channel's "&gt; Debugging: &lt;file&gt;" line is what pins the
	/// regression precisely: it prints Path.GetFileName(targetPath) AFTER that mapping, so the
	/// ".dll" suffix is the direct evidence the apphost was resolved rather than passed through.
	/// (Reading that channel back at all depends on the matching CompilerMessageViewViewModel
	/// .GetOrCreateCategory fix - it previously matched categories on DisplayCategory only, so a
	/// lookup of "Debug" never found the debugger's channel and silently created a second, empty
	/// one, which is exactly what hid this failure from tooling in the first place.)
	///
	/// The breakpoint half guards a second, independent bug, in od.debug.start itself: it used to
	/// call OpenSolutionOrProject unconditionally, and on a bare .csproj that builds an ad-hoc
	/// single-project solution and CLOSES the current one, discarding its breakpoint bookmarks.
	/// Since the generated launcher lives in the GAME's solution (ensure-launcher adds it there and
	/// makes it the startup project), debugging it by path threw away the breakpoints just set in
	/// the game's scripts and the session ran straight through - which looked exactly like "the
	/// debugger can't bind breakpoints in Stride game code" and was nothing of the sort. The
	/// launcher path is passed here deliberately, to keep that reopen-suppression covered.
	/// </summary>
	[Fact]
	public async Task StrideGame_ScriptDebuggingBreaksInsidePlayerScript()
	{
		using var app = await StartAsync();

		var opened = await app.InvokeAsync("od.open-solution", gameProjectPath);
		Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

		var buildOutput = await BuildProjectAsync(gameProjectPath);
		Assert.True(buildOutput.exitCode == 0, "Stride game build failed:\n" + buildOutput.output);

		string launcherPath = await EnsureLauncherAsync(app);

		var launcherBuild = await BuildProjectAsync(launcherPath);
		Assert.True(launcherBuild.exitCode == 0, "Stride launcher build failed:\n" + launcherBuild.output);

		// Move()'s body runs unconditionally every frame (no input needed), so this is reached
		// without simulating keyboard/mouse into the running game.
		var breakpointLine = FindLine(gameScriptPath, "character.SetVelocity(moveDirection");

		await app.InvokeAsync("od.open-file", gameScriptPath);
		await app.InvokeAsync("od.debug.clear-breakpoints");
		var breakpoint = await app.InvokeAsync("od.debug.set-breakpoint", gameScriptPath, breakpointLine);
		Assert.True(breakpoint.GetProperty("success").GetBoolean(), breakpoint.ToString());

		try
		{
			// Booting a real Stride game (Vulkan/MoltenVK init, asset load) before the first frame
			// runs takes a while, hence the generous timeout.
			var start = await app.InvokeAsync("od.debug.start", launcherPath, true, 180);
			Assert.True(start.GetProperty("stopped").GetBoolean(),
				"Debugging the game never stopped at the breakpoint in the player script: " + start);
			Assert.EndsWith("PlayerController.cs",
				(start.GetProperty("currentFile").GetString() ?? string.Empty).Replace('\\', '/'));
			Assert.Equal(breakpointLine, start.GetProperty("currentLine").GetInt32());

			// The frame really is the player script's own Move(), reached through Stride's
			// ScriptSystem - not a same-named method elsewhere.
			var stack = await app.InvokeAsync("od.debug.call-stack");
			var frames = stack.EnumerateArray().Select(f => f.GetProperty("Name").GetString() ?? string.Empty).ToList();
			Assert.Contains(frames, n => n.Contains("PlayerController.Move()", StringComparison.Ordinal));
			Assert.Contains(frames, n => n.Contains("ScriptSystem", StringComparison.Ordinal));

			// The breakpoint hitting at all already proves the apphost was mapped to the managed
			// .dll, but assert the mapping explicitly so a regression there is reported as such
			// rather than as a mysterious missed breakpoint.
			var debugText = await WaitForDebugOutputAsync(app, "> Debugging: ");
			Assert.Contains("FirstPersonShooter.Desktop.dll", debugText);
			Assert.DoesNotContain("Could not execute because the specified command or file was not found", debugText);

			// The reopen-suppression fix: debugging a project that already belongs to the open
			// solution must not swap it for an ad-hoc single-project one.
			var solution = await app.InvokeAsync("od.solution.status");
			Assert.EndsWith("FirstPersonShooter.Game.sln",
				(solution.GetProperty("path").GetString() ?? string.Empty).Replace('\\', '/'));
		}
		finally
		{
			await app.InvokeAsync("od.debug.stop");
			await app.InvokeAsync("od.debug.clear-breakpoints");
		}
	}

	/// <summary>
	/// The game developer's actual inner loop, which no other test covers end to end: change a
	/// script IN THE IDE, save, rebuild, run - and have the new code actually execute. The existing
	/// tests only ever open a script read-only, so nothing proved an edit reaches the running game;
	/// a stale-output or wrong-OutputPath regression would leave them all green while every real
	/// code change silently did nothing.
	///
	/// The edit goes through od.file.edit-text + od.file.save, i.e. the same AvalonEdit
	/// Document.Insert and Ctrl+S path a keystroke takes, rather than writing the file behind the
	/// IDE's back - so the IDE's own edit/save//file-watcher behaviour is part of what is verified.
	///
	/// od.file.edit-text can only append at end-of-document, so the probe is a self-contained
	/// namespace block appended after the last brace, using [ModuleInitializer] - it runs when the
	/// game loads FirstPersonShooter.Game.dll, with no entity/scene wiring needed and no dependence
	/// on input or on which scripts the scene happens to attach.
	/// </summary>
	[Fact]
	public async Task StrideGame_EditedScriptIsRebuiltAndRuns()
	{
		using var app = await StartAsync();

		const string marker = "OD_STRIDE_EDIT_MARKER";
		var opened = await app.InvokeAsync("od.open-solution", gameProjectPath);
		Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());

		var openFile = await app.InvokeAsync("od.open-file", gameScriptPath);
		Assert.True(openFile.GetProperty("opened").GetBoolean(), openFile.ToString());

		var probe = "\n\nnamespace FirstPersonShooter.OdProbe\n{\n"
			+ "\tinternal static class EditMarker\n\t{\n"
			+ "\t\t[System.Runtime.CompilerServices.ModuleInitializer]\n"
			+ "\t\tinternal static void Init() => System.Console.WriteLine(\"" + marker + "\");\n"
			+ "\t}\n}\n";
		var edit = await app.InvokeAsync("od.file.edit-text", gameScriptPath, probe);
		Assert.True(edit.GetProperty("success").GetBoolean(), edit.ToString());
		Assert.True(edit.GetProperty("isDirty").GetBoolean(),
			"Inserting into the editor document did not dirty the file: " + edit);

		var saved = await app.InvokeAsync("od.file.save", gameScriptPath);
		Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		Assert.False(saved.GetProperty("isDirty").GetBoolean(), "File still dirty after save: " + saved);
		Assert.Contains(marker, await File.ReadAllTextAsync(gameScriptPath));

		string launcherPath = await EnsureLauncherAsync(app);

		var launcherBuild = await BuildProjectAsync(launcherPath);
		Assert.True(launcherBuild.exitCode == 0, "Stride launcher build failed:\n" + launcherBuild.output);

		var run = await app.InvokeAsync("od.run-project");
		Assert.True(run.GetProperty("success").GetBoolean(), run.ToString());
		try
		{
			var output = await WaitForRunOutputAsync(app, marker);
			Assert.Contains(marker, output);
		}
		finally
		{
			await app.InvokeAsync("od.stop-project");
		}
	}

	/// <summary>
	/// Polls the console output captured from od.run-project until it contains
	/// <paramref name="marker"/>, returning whatever it holds if the marker never arrives so the
	/// caller's assertion shows the real output instead of a bare timeout.
	/// </summary>
	static async Task<string> WaitForRunOutputAsync(IsolatedIde app, string marker)
	{
		string text = string.Empty;
		for (var i = 0; i < 60; i++)
		{
			var output = await app.InvokeAsync("od.run-output");
			text = output.GetProperty("text").GetString() ?? string.Empty;
			if (text.Contains(marker, StringComparison.Ordinal))
				return text;
			await Task.Delay(TimeSpan.FromSeconds(1));
		}
		return text;
	}

	static async Task<(int exitCode, string output)> BuildProjectAsync(string projectPath)
	{
		(int exitCode, string output) result = (-1, string.Empty);
		for (var attempt = 0; attempt < 2; attempt++)
		{
			if (attempt > 0)
			{
				// A bare retry can just re-read the same corrupted obj/project.assets.json from the
				// lost race (MSBuild's up-to-date check skips restore when its timestamp looks
				// fresh) - wipe obj/bin so this attempt is a genuinely fresh restore + build.
				var projectDir = Path.GetDirectoryName(projectPath)!;
				foreach (var name in new[] { "obj", "bin" })
				{
					var dir = Path.Combine(projectDir, name);
					if (Directory.Exists(dir))
						Directory.Delete(dir, recursive: true);
				}
			}
			var psi = new ProcessStartInfo(Path.Combine(StrideAddInPaths.DotNetRoot, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"), "build \"" + projectPath + "\" -c Debug")
			{
				// The SDK of the game's folder, not the one this repository asks for
				WorkingDirectory = Path.GetDirectoryName(projectPath),
				UseShellExecute = false,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			};
			// The tools that a Stride build starts take theirs from here
			psi.Environment["DOTNET_ROOT"] = StrideAddInPaths.DotNetRoot;
			psi.Environment["PATH"] = StrideAddInPaths.DotNetRoot + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
			using var process = Process.Start(psi);
			var stdout = await process!.StandardOutput.ReadToEndAsync();
			var stderr = await process.StandardError.ReadToEndAsync();
			await process.WaitForExitAsync();
			result = (process.ExitCode, stdout + stderr);
			if (result.exitCode == 0)
				return result;
		}
		return result;
	}

	/// <summary>
	/// Polls the Output pad's "Debug" channel until it contains <paramref name="marker"/>, then
	/// returns its full text (returning whatever it holds if the marker never appears, so the
	/// caller's assertion reports the real content rather than a bare timeout).
	/// </summary>
	static async Task<string> WaitForDebugOutputAsync(IsolatedIde app, string marker)
	{
		string text = string.Empty;
		for (var i = 0; i < 60; i++)
		{
			var output = await app.InvokeAsync("od.output-text", "Debug");
			text = output.GetProperty("text").GetString() ?? string.Empty;
			if (text.Contains(marker, StringComparison.Ordinal))
				return text;
			await Task.Delay(TimeSpan.FromSeconds(1));
		}
		return text;
	}

	static async Task<JsonElement> WaitForActiveEditorAsync(IsolatedIde app)
	{
		for (var i = 0; i < 20; i++)
		{
			var active = await app.InvokeAsync("od.active-view");
			if (active.GetProperty("active").GetBoolean() && active.GetProperty("isAvalonEdit").GetBoolean())
				return active;
			await Task.Delay(TimeSpan.FromMilliseconds(500));
		}
		return await app.InvokeAsync("od.active-view");
	}

	static JsonElement? FindNode(JsonElement root, Func<JsonElement, bool> predicate)
	{
		if (predicate(root))
			return root;
		if (root.TryGetProperty("children", out var children))
		{
			foreach (var child in children.EnumerateArray())
			{
				var match = FindNode(child, predicate);
				if (match.HasValue)
					return match;
			}
		}
		return null;
	}

	static IEnumerable<JsonElement> Flatten(JsonElement root)
	{
		yield return root;
		if (root.TryGetProperty("children", out var children))
		{
			foreach (var child in children.EnumerateArray())
			{
				foreach (var descendant in Flatten(child))
					yield return descendant;
			}
		}
	}

	/// <summary>1-based line number of the first line containing <paramref name="marker"/>.</summary>
	static int FindLine(string file, string marker)
	{
		var lines = File.ReadAllLines(file);
		for (var i = 0; i < lines.Length; i++)
		{
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"No line containing '{marker}' in {file}");
	}
}

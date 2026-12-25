using System.Text.Json;
using OpenDevelop.IntegrationTests;
using Xunit;

namespace Stride.OpenDevelop.AddIn.Tests;

/// <summary>
/// Opening a game made with an older Stride asks whether to upgrade it. The answer decides: no answer and "Skip" leave every
/// file as it is, "Upgrade" upgrades the game and keeps a copy of what it overwrites. The add-in once answered for the user.
/// Needs STRIDE_ADDIN_DIR (the build output of the add-in) and OD_IT_IDE_DLL (OpenDevelop.dll of the host under test); skipped
/// otherwise.
/// </summary>
public sealed class StrideUpgradeQuestionTests
{
	const string Question = "need to be upgraded";

	[Theory]
	[InlineData("4.3.0.2507")]
	[InlineData("4.4.0")]
	public async Task GameOfAnOlderStride_IsNotChangedWithoutAnAnswer(string version)
	{
		await OpenOldGameAsync(version, null, async (ide, folder, before) =>
		{
			await WaitForOutputAsync(ide, "it was not upgraded. No file of it was changed");
			Assert.Equal(1, await CountQuestionsAsync(ide));

			// A scene of the game says why it is not shown, and does not ask again
			string scene = Path.Combine(folder, "Assets", "MainScene.sdscene");
			await ide.InvokeAsync("od.open-file", scene);
			await WaitForOutputAsync(ide, $"'{scene}' is not shown: This game was made with an older version of Stride");
			Assert.Equal(1, await CountQuestionsAsync(ide));

			Assert.Equal(before, ReadFiles(folder));
		});
	}

	/// <summary>All in one running IDE: what one attempt leaves behind must not stop the next one.</summary>
	[Theory]
	[InlineData("4.3.0.2507")]
	[InlineData("4.4.0")]
	public async Task GameThatWasDeclined_CanBeOpenedAgainAndUpgraded(string version)
	{
		await OpenOldGameAsync(version, null, async (ide, folder, before) =>
		{
			await WaitForOutputAsync(ide, "it was not upgraded. No file of it was changed");
			await ide.InvokeAsync("od.close-active-view");

			string broken = Path.Combine(folder, "..", "Broken.sdpkg");
			File.WriteAllText(broken, "!Package\nMeta: [");
			await ide.InvokeAsync("od.open-file", broken);
			await WaitForOutputAsync(ide, "Broken.sdpkg' could not be opened");
			await ide.InvokeAsync("od.close-active-view");

			// Stride adds an upgrade to a report that is there, and starts one only when it leaves something to do by hand
			bool hasReport = version == "4.4.0";
			string report = Path.Combine(folder, "upgrade-report.md");
			if (hasReport)
				File.WriteAllText(report, "# Upgrades\n");

			Assert.True((await ide.InvokeAsync("od.test.queue-dialog-answer", "button", JsonSerializer.Serialize(new[] { "0" }))).GetProperty("success").GetBoolean());
			await ide.InvokeAsync("od.open-file", Path.Combine(folder, "Old.Game.sdpkg"));
			string project = Path.Combine(folder, "Old.Game.csproj");
			bool upgraded = await OpenDevelopAppFixture.PollUntilAsync(
				() => Task.FromResult(!File.ReadAllText(project).Contains(version)), TimeSpan.FromSeconds(90));
			Assert.True(upgraded, "The project still names the old version:\n" + File.ReadAllText(project) + "\n" + ide.Output);
			string backup = Assert.Single(Directory.GetDirectories(folder, ".stride-backup-*"));
			Assert.Equal(before["Old.Game.csproj"], File.ReadAllText(Path.Combine(backup, "Old.Game.csproj")));

			// Stride goes on to the assets without asking a third time
			await WaitForOutputAsync(ide, "[Stride] Build of ");
			Assert.Equal(2, await CountQuestionsAsync(ide));

			// What the upgrade did is shown when Stride writes it down
			if (hasReport) {
				bool reported = await OpenDevelopAppFixture.PollUntilAsync(
					async () => (await ide.InvokeAsync("od.open-files")).ToString().Contains("upgrade-report.md"), TimeSpan.FromSeconds(30));
				Assert.True(reported, "The report of the upgrade is not open:\n" + ide.Output);
				Assert.Contains("4.5.12-beta", File.ReadAllText(report));
			}

			// The upgraded game was opened and saved, so its scene is shown
			Assert.DoesNotContain("Old.Game.sdpkg' could not be opened", ide.Output);
			await ide.InvokeAsync("od.open-file", Path.Combine(folder, "Assets", "MainScene.sdscene"));
			bool shown = await OpenDevelopAppFixture.PollUntilAsync(
				async () => (await ide.InvokeAsync("od.stride.scene-status")).GetProperty("running").GetBoolean(), TimeSpan.FromSeconds(120));
			Assert.True(shown, "The scene of the upgraded game is not shown:\n" + ide.Output);
		});
	}

	/// <summary>Opens a game of an older Stride and checks that the question was shown. <paramref name="button"/> is the
	/// index of the button to press, null leaves the question unanswered.</summary>
	static async Task OpenOldGameAsync(string oldVersion, string? button, Func<IsolatedIde, string, SortedDictionary<string, string>, Task> check)
	{
		string? addIn = Environment.GetEnvironmentVariable("STRIDE_ADDIN_DIR");
		Assert.SkipUnless(Directory.Exists(addIn) && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OD_IT_IDE_DLL")),
			"Set STRIDE_ADDIN_DIR (build output of the add-in) and OD_IT_IDE_DLL (host OpenDevelop.dll).");

		string work = StrideAddInPaths.NewWorkFolder();
		string folder = Directory.CreateDirectory(Path.Combine(work, "Old.Game")).FullName;
		string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
		try
		{
			File.WriteAllText(Path.Combine(folder, "Old.Game.csproj"), $"""
				<Project Sdk="Microsoft.NET.Sdk">
				  <PropertyGroup>
				    <TargetFramework>net10.0</TargetFramework>
				  </PropertyGroup>
				  <ItemGroup>
				    <PackageReference Include="Stride.Engine" Version="{oldVersion}" PrivateAssets="contentfiles;analyzers" />
				  </ItemGroup>
				</Project>
				""");
			File.WriteAllText(Path.Combine(folder, "Old.Game.sdpkg"), """
				!Package
				SerializedVersion: {Assets: 3.1.0.0}
				Meta:
				    Name: Old.Game
				    Version: 1.0.0
				    Authors: []
				    Owners: []
				    Dependencies: null
				AssetFolders:
				    -   Path: !dir Assets
				""");
			Directory.CreateDirectory(Path.Combine(folder, "Assets"));
			File.WriteAllText(Path.Combine(folder, "Assets", "MainScene.sdscene"), """
				!SceneAsset
				Id: 5f0a4bb8-7c5e-4d0c-9d1c-3b1f3f5f1c11
				SerializedVersion: {Stride: 3.1.0.1}
				Tags: []
				ChildrenIds: []
				Offset: {X: 0.0, Y: 0.0, Z: 0.0}
				Hierarchy:
				    RootParts: []
				    Parts: []
				""");
			var before = ReadFiles(folder);

			using var ide = await IsolatedIde.StartAsync(config, new Dictionary<string, string?>(), "-addindir:" + addIn);
			if (button != null)
				Assert.True((await ide.InvokeAsync("od.test.queue-dialog-answer", "button", JsonSerializer.Serialize(new[] { button }))).GetProperty("success").GetBoolean());
			var opened = await ide.InvokeAsync("od.open-file", Path.Combine(folder, "Old.Game.sdpkg"));
			Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());

			JsonElement dialogs = default;
			bool asked = await OpenDevelopAppFixture.PollUntilAsync(async () =>
			{
				dialogs = (await ide.InvokeAsync("od.test.suppressed-dialogs")).GetProperty("dialogs");
				return dialogs.EnumerateArray().Any(d => d.GetString()!.Contains(Question));
			}, TimeSpan.FromSeconds(120));
			Assert.True(asked, "Stride's question was not shown: " + dialogs + "\n" + ide.Output);
			string text = dialogs.EnumerateArray().Select(d => d.GetString()!).First(d => d.Contains(Question));
			Assert.Contains(oldVersion, text);
			Assert.Contains("Back up each modified file", text);
			Assert.Contains("a preview version", text);
			Assert.Contains("Without it no file changes", text);
			Assert.DoesNotContain("**", text);

			await check(ide, folder, before);
		}
		finally
		{
			try { Directory.Delete(work, true); } catch (IOException) { }
		}
	}

	static async Task<int> CountQuestionsAsync(IsolatedIde ide) =>
		(await ide.InvokeAsync("od.test.suppressed-dialogs")).GetProperty("dialogs").EnumerateArray().Count(d => d.GetString()!.Contains(Question));

	static SortedDictionary<string, string> ReadFiles(string folder) =>
		new(new[] { "Old.Game.csproj", "Old.Game.sdpkg", Path.Combine("Assets", "MainScene.sdscene") }
			.ToDictionary(name => name, name => File.ReadAllText(Path.Combine(folder, name))));

	static async Task WaitForOutputAsync(IsolatedIde ide, string text)
	{
		bool found = await OpenDevelopAppFixture.PollUntilAsync(() => Task.FromResult(ide.Output.Contains(text)), TimeSpan.FromSeconds(90));
		Assert.True(found, $"\"{text}\" did not appear in the output:\n{ide.Output}");
	}
}

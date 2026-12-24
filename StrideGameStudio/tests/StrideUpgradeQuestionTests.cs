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
	const string OldVersion = "4.3.0.2507";
	const string Question = "need to be upgraded";

	[Fact]
	public async Task GameOfAnOlderStride_IsNotChangedWithoutAnAnswer()
	{
		await OpenOldGameAsync(null, async (ide, folder, before) =>
		{
			await WaitForOutputAsync(ide, "The game was not opened, because Stride's question was answered with \"Skip\"");
			Assert.Equal(1, await CountQuestionsAsync(ide));
			Assert.Equal(before, ReadFiles(folder, before.Keys));
		});
	}

	[Fact]
	public async Task GameOfAnOlderStride_IsUpgradedWithABackupAfterTheAnswer()
	{
		await OpenOldGameAsync("0", async (ide, folder, before) =>
		{
			string project = Path.Combine(folder, "Old.Game.csproj");
			bool upgraded = await OpenDevelopAppFixture.PollUntilAsync(
				() => Task.FromResult(!File.ReadAllText(project).Contains(OldVersion)), TimeSpan.FromSeconds(90));
			Assert.True(upgraded, "The project still names the old version:\n" + File.ReadAllText(project) + "\n" + ide.Output);
			string backup = Assert.Single(Directory.GetDirectories(folder, ".stride-backup-*"));
			Assert.Equal(before["Old.Game.csproj"], File.ReadAllText(Path.Combine(backup, "Old.Game.csproj")));

			// One answer is enough: Stride goes on to the assets without asking again.
			await WaitForOutputAsync(ide, "[StrideGameStudio] ");
			Assert.Equal(1, await CountQuestionsAsync(ide));
		});
	}

	/// <summary>Opens a game of <see cref="OldVersion"/> and checks that the question was shown. <paramref name="button"/> is the
	/// index of the button to press, null leaves the question unanswered.</summary>
	static async Task OpenOldGameAsync(string? button, Func<IsolatedIde, string, SortedDictionary<string, string>, Task> check)
	{
		string? addIn = Environment.GetEnvironmentVariable("STRIDE_ADDIN_DIR");
		Assert.SkipUnless(Directory.Exists(addIn) && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OD_IT_IDE_DLL")),
			"Set STRIDE_ADDIN_DIR (build output of the add-in) and OD_IT_IDE_DLL (host OpenDevelop.dll).");

		string work = Path.Combine(Path.GetTempPath(), "od-it-stride-" + Guid.NewGuid().ToString("N"));
		string folder = Directory.CreateDirectory(Path.Combine(work, "Old.Game")).FullName;
		string config = Directory.CreateDirectory(Path.Combine(work, "config")).FullName;
		try
		{
			File.WriteAllText(Path.Combine(folder, "Old.Game.csproj"), $"""
				<Project Sdk="Microsoft.NET.Sdk">
				  <PropertyGroup>
				    <TargetFramework>net8.0</TargetFramework>
				  </PropertyGroup>
				  <ItemGroup>
				    <PackageReference Include="Stride.Engine" Version="{OldVersion}" PrivateAssets="contentfiles;analyzers" />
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
			var before = ReadFiles(folder, ["Old.Game.csproj", "Old.Game.sdpkg"]);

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
			Assert.Contains(OldVersion, text);
			Assert.Contains("Back up each modified file", text);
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

	static SortedDictionary<string, string> ReadFiles(string folder, IEnumerable<string> names) =>
		new(names.ToDictionary(name => name, name => File.ReadAllText(Path.Combine(folder, name))));

	static async Task WaitForOutputAsync(IsolatedIde ide, string text)
	{
		bool found = await OpenDevelopAppFixture.PollUntilAsync(() => Task.FromResult(ide.Output.Contains(text)), TimeSpan.FromSeconds(90));
		Assert.True(found, $"\"{text}\" did not appear in the output:\n{ide.Output}");
	}
}

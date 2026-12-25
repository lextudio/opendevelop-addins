using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using OpenDevelop.IntegrationTests;
using Xunit;

namespace Stride.OpenDevelop.AddIn.Tests;

/// <summary>Where this repository is (the tests run beside the sources they were built from), and what the tests of a game share.</summary>
static class StrideAddInPaths
{
	public static string Repository { get; } = Path.GetFullPath(Path.Combine(ThisFolder(), "..", ".."));

	public static string AddInProject { get; } =
		Path.Combine(Repository, "StrideGameStudio", "src", "Stride.OpenDevelop.AddIn", "ICSharpCode.StrideGameStudio.csproj");

	/// <summary>
	/// A new folder path for temporary files. macOS names its temporary folder through a link (/var is /private/var); a build that sees
	/// a project under both names takes it for two and does not find what the other one restored.
	/// </summary>
	public static string NewWorkFolder()
	{
		string temp = Path.GetTempPath();
		if (OperatingSystem.IsMacOS() && temp.StartsWith("/var/", StringComparison.Ordinal))
			temp = "/private" + temp;
		return Path.Combine(temp, "od-it-stride-" + Guid.NewGuid().ToString("N"));
	}

	/// <summary>The folder of the .NET that runs this test (above shared/Microsoft.NETCore.App/version).</summary>
	public static string DotNetRoot { get; } = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

	/// <summary>Has the IDE build and run with the SDK these tests run on, chosen as in Options: the game is one for .NET 10, as they are.</summary>
	public static async Task SelectDotNetAsync(IsolatedIde ide)
	{
		foreach (string action in new[] { "od.sdk.add-custom-root", "od.sdk.select" }) {
			var result = await ide.InvokeAsync(action, DotNetRoot);
			Assert.True(result.GetProperty("success").GetBoolean(), action + ": " + result);
		}
	}

	/// <summary>Copies the FirstPersonShooter template and the asset packs it uses, so that no test changes the Stride sources.</summary>
	public static void CopyGame(string templates, string to)
	{
		foreach (string part in new[] { "FirstPersonShooter", "Packs" })
			CopyDirectory(Path.Combine(templates, part), Path.Combine(to, part));
	}

	static void CopyDirectory(string from, string to)
	{
		Directory.CreateDirectory(to);
		foreach (string file in Directory.GetFiles(from))
			File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
		foreach (string directory in Directory.GetDirectories(from)) {
			if (Path.GetFileName(directory) is not ("bin" or "obj" or ".od"))
				CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)));
		}
	}

	static string ThisFolder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}

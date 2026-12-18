using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using ICSharpCode.CppBinding.Clangd;
using Xunit;

public class ClangdCompileCommandsTests
{
	static readonly string ProjectDirectory = Path.Combine(Path.GetTempPath(), "CppProject");
	static readonly string Source = Path.Combine(ProjectDirectory, "main.cpp");

	[Fact]
	public void ADebugBuildGetsItsMacrosFoldersAndLanguage()
	{
		string system = Path.Combine(Path.GetTempPath(), "VC", "include");
		var arguments = ClangdCompileCommands.CreateArguments(new CompileSettings(Source, ProjectDirectory) {
			Platform = "x64",
			PreprocessorDefinitions = "_DEBUG;_CONSOLE;LEVEL=2;%(PreprocessorDefinitions)",
			UndefinePreprocessorDefinitions = "NDEBUG",
			AdditionalIncludeDirectories = "include;;include",
			SystemIncludeDirectories = system + ";",
			ForcedIncludeFiles = "pch.h",
			LanguageStandard = "stdcpp20",
			LanguageStandardC = "stdc17",
			RuntimeLibrary = "MultiThreadedDebugDLL",
		});

		Assert.Equal(new[] {
			"clang-cl", "--target=x86_64-pc-windows-msvc", "/std:c++20", "/MDd",
			"/D_DEBUG", "/D_CONSOLE", "/DLEVEL=2", "/UNDEBUG",
			"/I" + Path.Combine(ProjectDirectory, "include"), "/imsvc" + system, "/FI" + Path.Combine(ProjectDirectory, "pch.h"),
			"/c", Source,
		}, arguments);
	}

	[Theory]
	[InlineData("Win32", "--target=i686-pc-windows-msvc")]
	[InlineData("ARM64", "--target=aarch64-pc-windows-msvc")]
	[InlineData("Itanium", null)]
	public void ThePlatformPicksTheTarget(string platform, string? target)
	{
		var arguments = ClangdCompileCommands.CreateArguments(new CompileSettings(Source, ProjectDirectory) { Platform = platform });
		Assert.Equal(target, arguments.SingleOrDefault(argument => argument.StartsWith("--target=", StringComparison.Ordinal)));
	}

	[Fact]
	public void ACFileTakesTheCStandard()
	{
		var settings = new CompileSettings(Path.Combine(ProjectDirectory, "legacy.c"), ProjectDirectory) {
			LanguageStandard = "stdcpp20", LanguageStandardC = "stdc11",
		};
		var arguments = ClangdCompileCommands.CreateArguments(settings);
		Assert.Contains("/std:c11", arguments);
		Assert.DoesNotContain("/std:c++20", arguments);

		// Compiled as C++ on purpose, it is C++.
		arguments = ClangdCompileCommands.CreateArguments(settings with { CompileAs = "CompileAsCpp" });
		Assert.Equal(new[] { "/TP", "/std:c++20" }, arguments.Where(argument => argument is "/TP" or "/TC" || argument.StartsWith("/std:", StringComparison.Ordinal)));
	}

	[Theory]
	[InlineData("true", true)]
	[InlineData("NetCore", true)]
	[InlineData("false", false)]
	[InlineData("", false)]
	public void CppCliCodeSeesTheMacrosOfClr(string compileAsManaged, bool managed)
	{
		var arguments = ClangdCompileCommands.CreateArguments(new CompileSettings(Source, ProjectDirectory) { CompileAsManaged = compileAsManaged });
		Assert.Equal(managed, arguments.Contains("/D_MANAGED=1"));
		Assert.Equal(managed, arguments.Contains("/D__cplusplus_cli=200406"));
	}

	[Fact]
	public void TheDatabaseIsRewrittenOnlyWhenItChanges()
	{
		string directory = Path.Combine(Path.GetTempPath(), "clangd-db-" + Guid.NewGuid().ToString("N"));
		try {
			var files = new[] { new CompileSettings(Source, ProjectDirectory) { PreprocessorDefinitions = "A" } };
			Assert.True(ClangdCompileCommands.Write(directory, files));
			Assert.False(ClangdCompileCommands.Write(directory, files));
			Assert.Equal(new[] { ClangdCompileCommands.FileName }, Directory.GetFiles(directory).Select(Path.GetFileName));

			using (var database = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, ClangdCompileCommands.FileName)))) {
				var entry = Assert.Single(database.RootElement.EnumerateArray());
				Assert.Equal(ProjectDirectory, entry.GetProperty("directory").GetString());
				Assert.Equal(Source, entry.GetProperty("file").GetString());
				Assert.Contains("/DA", entry.GetProperty("arguments").EnumerateArray().Select(argument => argument.GetString()));
			}

			Assert.True(ClangdCompileCommands.Write(directory, Array.Empty<CompileSettings>()));
			Assert.Equal("[]", File.ReadAllText(Path.Combine(directory, ClangdCompileCommands.FileName)));
		} finally {
			Directory.Delete(directory, recursive: true);
		}
	}
}

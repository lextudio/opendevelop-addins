using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICSharpCode.GtkDesigner;
using Xunit;

namespace GtkDesigner.Tests;

/// <summary>The texts that the design host reads from the string resources of the add-in.</summary>
public sealed class GtkTextTests
{
	[Fact]
	public void ALanguageUsesTheTextsOfItsParentForWhatItLacks()
	{
		var folder = Directory.CreateTempSubdirectory("gtk-texts").FullName;
		try {
			Write(folder, "pt", """{ "a": "pt a", "b": "pt b" }""");
			Write(folder, "pt-br", """{ "a": "br a", "c": "" }""");
			var texts = GtkText.Load(folder, "pt-br");
			Assert.Equal("br a", texts["a"]);
			Assert.Equal("pt b", texts["b"]);
			Assert.DoesNotContain("c", texts.Keys);
			Assert.Empty(GtkText.Load(folder, "en"));
			Assert.Empty(GtkText.Load(folder, null));
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public void AFileThatCannotBeReadLeavesTheTextsInEnglish()
	{
		var folder = Directory.CreateTempSubdirectory("gtk-texts").FullName;
		try {
			Write(folder, "de", "{ broken");
			Assert.Empty(GtkText.Load(folder, "de"));
		} finally {
			Directory.Delete(folder, true);
		}
	}

	[Fact]
	public void EveryTextInTheCodeIsInTheStringResources()
	{
		var texts = Resources();
		var used = Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.cs", SearchOption.AllDirectories)
			.SelectMany(file => Regex.Matches(File.ReadAllText(file), "GtkText\\.Get\\(\"([^\"]+)\", \"([^\"]+)\"\\)")).ToArray();
		Assert.NotEmpty(used);
		Assert.All(used, match => Assert.Equal(match.Groups[2].Value, texts.GetValueOrDefault("GtkDesigner." + match.Groups[1].Value)));
	}

	[Fact]
	public void EveryMenuWordHasTheKeyThatTheHostLooksFor()
	{
		var words = Resources().Where(text => text.Key.StartsWith("GtkDesigner.Menu.", StringComparison.Ordinal)).ToArray();
		Assert.NotEmpty(words);
		Assert.All(words, word => Assert.Equal(word.Key, "GtkDesigner." + GtkText.MenuKey(word.Value)));
		var verbs = File.ReadAllText(Path.Combine(Root(), "src", "GtkDesigner.Host", "GtkDesignerHostVerbs.cs"));
		var paths = Regex.Matches(verbs, "new\\(\"([^\"]+)\", c =>|\\(\"((?:Grid|Model|Selection)/[^\"]+)\", \"").Select(match => match.Groups[1].Value + match.Groups[2].Value);
		// The IDE translates these, and the names of controls have no translation.
		var others = new[] { "Unwrap", "Grid", "Notebook" };
		Assert.All(paths.SelectMany(path => path.Split('/')).Distinct().Except(others), word => Assert.Contains(word, words.Select(text => text.Value)));
	}

	/// <summary>A slash in a menu text opens a submenu, so no translation may have one.</summary>
	[Fact]
	public void NoMenuWordHasASlash()
		=> Assert.DoesNotContain(Resources(), text => text.Key.StartsWith("GtkDesigner.Menu.", StringComparison.Ordinal) && text.Value.Contains('/'));

	static Dictionary<string, string> Resources() => JsonSerializer.Deserialize<Dictionary<string, string>>(
		File.ReadAllText(Path.Combine(Root(), "src", "GtkDesigner", ".vsextension", "string-resources.json")))!;

	static void Write(string folder, string language, string json)
		=> File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, language)).FullName, "string-resources.json"), json);

	static string Root([CallerFilePath] string file = "") => Path.GetDirectoryName(Path.GetDirectoryName(file))!;
}

using ICSharpCode.GtkDesigner;
using Xunit;

namespace GtkDesigner.Tests;

public sealed class GtkFileSuggestionsTests : IDisposable
{
	readonly string temporary = Directory.CreateTempSubdirectory("gtk-suggestions").FullName;
	// Deep enough that a project file someone left in the temp folder is out of reach.
	string root => Path.Combine(temporary, "a", "b", "c");
	string Ui => Path.Combine(root, "app", "Windows", "Main.ui");

	public GtkFileSuggestionsTests() => Write("app/Windows/Main.ui");
	public void Dispose() => Directory.Delete(temporary, true);

	void Write(string path, string text = "")
	{
		var file = Path.Combine(root, path);
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		File.WriteAllText(file, text);
	}

	[Theory]
	[InlineData("GtkImage", "icon-name", GtkSuggestionKind.IconName)]
	[InlineData("GtkButton", "icon-name", GtkSuggestionKind.IconName)]
	[InlineData("GtkEntry", "primary-icon-name", GtkSuggestionKind.IconName)]
	[InlineData("GtkImage", "file", GtkSuggestionKind.ImageFile)]
	[InlineData("GtkImage", "resource", GtkSuggestionKind.ImageResource)]
	[InlineData("GtkPicture", "file", GtkSuggestionKind.ImageFileOrResource)]
	[InlineData("GtkPicture", "paintable", GtkSuggestionKind.ImageFileOrResource)]
	[InlineData("GtkVideo", "file", GtkSuggestionKind.None)]            // a film, not an image
	[InlineData("GtkButton", "label", GtkSuggestionKind.None)]
	public void KnowsWhatAPropertyNames(string className, string property, GtkSuggestionKind expected)
	{
		var catalog = GirCatalogTests.LoadedCatalog();
		Assert.Equal(expected, GtkFileSuggestions.KindOf(catalog, className, catalog.FindProperty(className, property)!));
	}

	[Fact]
	public void ImageFiles_AreTheProjects_RelativeToTheDocument()
	{
		foreach (var file in new[] { "app/App.csproj", "app/assets/logo.PNG", "app/assets/notes.txt", "app/Windows/images/flag.svg",
			"app/bin/Debug/logo.png", "app/obj/logo.png", "app/.git/logo.png", "outside.png" }) Write(file);
		Assert.Equal(new[] { "../assets/logo.PNG", "images/flag.svg" }, GtkFileSuggestions.ImageFiles(Ui));
	}

	[Fact]
	public void ImageFiles_WithoutAProject_AreTheDocumentFolders()
	{
		Write("app/other.png"); Write("app/Windows/near.png");
		Assert.Equal(new[] { "near.png" }, GtkFileSuggestions.ImageFiles(Ui));
		Assert.Empty(GtkFileSuggestions.ImageFiles(""));
		Assert.Empty(GtkFileSuggestions.ImageFiles(Path.Combine(root, "missing", "Main.ui")));
	}

	[Fact]
	public void ImageResources_FollowPrefixAndAlias_AndSkipABrokenManifest()
	{
		Write("app/Windows/app.gresource.xml", """
			<gresources>
			  <gresource prefix="/org/example/"><file>images/logo.png</file><file alias="flag.svg">images/raw.svg</file><file>style.css</file></gresource>
			  <gresource><file>bare.png</file></gresource>
			</gresources>
			""");
		Write("app/Windows/broken.gresource.xml", "<gresources>");
		Assert.Equal(new[] { "/bare.png", "/org/example/flag.svg", "/org/example/images/logo.png" }, GtkFileSuggestions.ImageResources(Ui));
	}
}

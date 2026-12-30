using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ICSharpCode.WinUIXamlDesigner;
using Xunit;

namespace WinUIXamlDesigner.Tests;

public sealed class WinUIXamlContextCommandTests
{
	[Fact]
	public void EveryMenuEntryHasAHandlerAndNoCommandRepeats()
	{
		var commands = WinUIXamlContextCommands.Menu.Select(entry => entry.Command).Where(command => command.Length > 0).ToArray();
		Assert.All(commands, command => Assert.True(WinUIXamlContextCommands.IsHandled(command), "no handler for " + command));
		Assert.Equal(commands.Length, commands.Distinct().Count());
		Assert.All(WinUIXamlContextCommands.Menu.Where(entry => entry.Header != "-"), entry => Assert.NotEqual("", entry.Command));
	}

	[Fact]
	public void TheOutlineMenuIsTheSurfaceMenuWithoutThePointerCommands()
	{
		var surface = WinUIXamlContextCommands.Menu.Select(entry => entry.Command).Where(command => command.Length > 0 && !command.StartsWith("grid-"));
		Assert.Equal(surface, WinUIXamlContextCommands.OutlineMenu.Select(entry => entry.Command).Where(command => command.Length > 0));
		Assert.NotEqual("-", WinUIXamlContextCommands.OutlineMenu.Last().Header);
	}

	[Fact]
	public void TheLocalizedMenuKeepsCommandsAndSubmenus()
	{
		foreach (var menu in new[] { WinUIXamlContextCommands.Menu, WinUIXamlContextCommands.OutlineMenu }) {
			var localized = WinUIXamlContextCommands.Localized(menu);
			Assert.Equal(menu.Select(entry => entry.Command), localized.Select(entry => entry.Command));
			Assert.Equal(menu.Select(entry => entry.Header.Split('/').Length), localized.Select(entry => entry.Header.Split('/').Length));
		}
	}

	[Fact]
	public void EveryTextInTheCodeIsInTheStringResources()
	{
		var source = Path.Combine(Folder(), "..", "..", "src");
		var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(
			File.ReadAllText(Path.Combine(source, "WinUIXamlDesigner.AddIn", ".vsextension", "string-resources.json")))!;
		var used = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
			.SelectMany(file => Regex.Matches(File.ReadAllText(file), "WinUIText\\.Get\\(\"([^\"]+)\", \"([^\"]+)\"\\)")).ToArray();
		Assert.NotEmpty(used);
		Assert.All(used, match => Assert.Equal(match.Groups[2].Value, texts.GetValueOrDefault("WinUIXamlDesigner." + match.Groups[1].Value)));
		Assert.Equal(texts.Keys.Order(), used.Select(match => "WinUIXamlDesigner." + match.Groups[1].Value).Distinct().Order());
	}

	static string Folder([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

	[Fact]
	public void WrapCommandsMapToContainersAndAlignmentsAreValidated()
	{
		Assert.Equal("Viewbox", WinUIXamlContextCommands.WrapContainer("wrap-viewbox"));
		Assert.Equal("Canvas", WinUIXamlContextCommands.WrapContainer("wrap-canvas"));
		Assert.Null(WinUIXamlContextCommands.WrapContainer("wrap-bogus"));
		Assert.Equal(("VerticalAlignment", "Bottom"), WinUIXamlContextCommands.Alignment("set:VerticalAlignment:Bottom"));
		Assert.Null(WinUIXamlContextCommands.Alignment("set:VerticalAlignment:Left"));
		Assert.Null(WinUIXamlContextCommands.Alignment("set:Width:10"));
	}

	[Fact]
	public void WrapInViewboxCanBeUnwrappedInOneStepEach()
	{
		const string page = """
			<Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
			  <StackPanel x:Name="Panel"><Button x:Name="A"/></StackPanel>
			</Page>
			""";
		var editor = new WinUIXamlDocumentEditor();
		Assert.True(editor.Reset(page, out var error), error);
		var wrapper = editor.WrapInContainer(editor.FindElement("A")!, "Viewbox");
		Assert.NotNull(wrapper);
		Assert.Equal("Viewbox", wrapper!.Name.LocalName);
		Assert.True(editor.Unwrap(wrapper));
		Assert.Equal("StackPanel", editor.FindElement("A")!.Parent!.Name.LocalName);
		Assert.True(editor.Undo());
		Assert.Equal("Viewbox", editor.FindElement("A")!.Parent!.Name.LocalName);
	}
}

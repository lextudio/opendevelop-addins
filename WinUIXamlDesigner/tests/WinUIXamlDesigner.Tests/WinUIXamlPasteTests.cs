using System.Xml.Linq;
using ICSharpCode.WinUIXamlDesigner;
using Xunit;

namespace WinUIXamlDesigner.Tests;

public sealed class WinUIXamlPasteTests
{
	const string Page = """
		<Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <StackPanel x:Name="RootPanel">
		    <StackPanel x:Name="Card"><TextBlock x:Name="Title1" Text="A"/><Button x:Name="Go"/></StackPanel>
		    <Button x:Name="Last"/>
		  </StackPanel>
		</Page>
		""";

	[Fact]
	public void DuplicateRenamesNestedNamesAndLandsAfterTheOriginal()
	{
		var editor = new WinUIXamlDocumentEditor();
		Assert.True(editor.Reset(Page, out var error), error);
		var card = editor.FindElement("Card")!;
		var pasted = editor.Paste(card.ToString(SaveOptions.DisableFormatting), card.Parent!, card);

		var names = editor.ElementNames();
		Assert.Equal(names.Count, names.Distinct().Count());
		Assert.Contains("Title2", names);
		Assert.Contains("Go1", names);
		Assert.Equal(new[] { "Card", (string)pasted.Attribute(WinUIXamlDocumentEditor.NameDirective)!, "Last" },
			editor.FindElement("RootPanel")!.Elements().Select(e => (string)e.Attribute(WinUIXamlDocumentEditor.NameDirective)!));
		Assert.True(editor.CanUndo);
	}

	const string Lines = """
		<Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <Grid x:Name="Root">
		    <Grid.RowDefinitions><RowDefinition/></Grid.RowDefinitions>
		    <Button x:Name="A"/>
		    <Button x:Name="B"/>
		    <Border x:Name="C"/>
		  </Grid>
		</Page>
		""";

	static WinUIXamlDocumentEditor Open(string text)
	{
		var editor = new WinUIXamlDocumentEditor();
		Assert.True(editor.Reset(text, out var error), error);
		return editor;
	}

	static string Swapped(string first, string second)
	{
		var a = Lines.Split('\n').Single(l => l.Contains($"\"{first}\""));
		var b = Lines.Split('\n').Single(l => l.Contains($"\"{second}\""));
		return Lines.Replace(a, "@").Replace(b, a).Replace("@", b);
	}

	[Fact]
	public void AMovedElementTakesItsLineAlong()
	{
		var editor = Open(Lines);
		Assert.True(editor.MoveBefore(editor.FindElement("B")!, editor.FindElement("A")));
		Assert.Equal(Swapped("A", "B"), editor.Text);
		Assert.False(editor.MoveBefore(editor.FindElement("B")!, editor.FindElement("A")));

		editor = Open(Lines);
		Assert.True(editor.MoveBefore(editor.FindElement("B")!, null));
		Assert.Equal(Swapped("B", "C"), editor.Text);
	}

	[Fact]
	public void TheEditsOfOneGestureAreOneUndoStep()
	{
		var editor = Open(Lines);
		editor.AsOneStep(() => {
			editor.SetAttribute(editor.FindElement("A")!, "Canvas.Left", "1");
			editor.SetAttribute(editor.FindElement("A")!, "Canvas.Top", "2");
		});
		editor.SetAttribute(editor.FindElement("A")!, "Width", "3");
		Assert.True(editor.Undo());
		Assert.Contains("Canvas.Top=\"2\"", editor.Text);
		Assert.True(editor.Undo());
		Assert.Equal(Lines, editor.Text);
		Assert.False(editor.CanUndo);
	}

	[Fact]
	public void SendToBack_StaysBehindThePropertyElements()
	{
		var editor = Open(Lines);
		Assert.True(editor.MoveToEdge(editor.FindElement("B")!, front: false));
		Assert.Equal(Swapped("A", "B"), editor.Text);
	}

	[Fact]
	public void ARemovedElementLeavesNoEmptyLine()
	{
		var editor = Open(Lines);
		editor.Remove(editor.FindElement("B")!);
		Assert.Equal(Lines.Replace("    <Button x:Name=\"B\"/>\n", ""), editor.Text);
	}

	[Fact]
	public void CutAndPaste_GivesTheOriginalPageBack()
	{
		var editor = Open(Lines);
		var cut = editor.FindElement("B")!;
		var text = cut.ToString(SaveOptions.DisableFormatting);
		editor.Remove(cut);
		editor.Paste(text, editor.FindElement("Root")!, editor.FindElement("A"));
		Assert.Equal(Lines.Replace("\"B\"/>", "\"B\" />"), editor.Text);
	}

	[Theory]
	[InlineData("A", "Root", "A")]
	[InlineData("Root", "Root", null)]
	[InlineData("C", "C", null)]
	[InlineData(null, "Root", null)]
	public void APasteGoesIntoAPanelOrBesideTheSelection(string? selected, string container, string? after)
	{
		var editor = Open(Lines);
		var target = editor.PasteTarget(selected == null ? null! : editor.FindElement(selected)!);
		Assert.Same(editor.FindElement(container), target.Container);
		Assert.Same(after == null ? null : editor.FindElement(after), target.After);
	}
}

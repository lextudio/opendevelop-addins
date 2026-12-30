using LeXtudio.MewUI.Xaml;
using Xunit;

/// <summary>A change in the designer leaves the rest of the author's text alone.</summary>
public sealed class MxamlSourceTests
{
	const string Source = """
<?xml version="1.0" encoding="utf-8"?>
<!-- the main window -->
<Window xmlns="http://schemas.lextudio.com/mewui/2026"
        Class="App.MainWindow"
        Name="mainWindow"
        Title='Notes'>
  <!-- everything -->
  <StackPanel Name="rootPanel" Spacing="8">
    <Label Name="heading" Text="Notes"/>

    <!-- the buttons
         of the window -->
    <Button Name="okButton"
            Content="OK"/>
    <Button Name="cancelButton"   Content="a &amp; b&#10;c"></Button> <!-- last -->
    <ComboBox Name="colors">
      <!-- red first -->
      <Item>red</Item>
      <Item>green</Item>
    </ComboBox>
    <StackPanel Name="empty"/>
  </StackPanel>
</Window>

""";

	static MxamlDocument NewDoc(string? text = null) { var doc = new MxamlDocument(); Assert.True(doc.Reset(text ?? Source), doc.Error); return doc; }

	static void Changed(MxamlDocument doc, params (string Old, string New)[] changes)
	{
		var expected = Source;
		foreach (var (old, now) in changes) {
			Assert.Contains(old, expected);
			expected = expected.Replace(old, now);
		}
		Assert.Equal(expected, doc.ToXaml());
		Assert.False(MxamlDocument.Parse(doc.ToXaml()).HasErrors);
		Assert.True(doc.Undo());
		Assert.Equal(Source, doc.ToXaml());
		Assert.True(doc.Redo());
		Assert.Equal(expected, doc.ToXaml());
	}

	[Fact]
	public void AnUnchangedDocumentIsItsText() => Assert.Equal(Source, NewDoc().ToXaml());

	[Fact]
	public void AValueChangesInItsPlace()
	{
		var doc = NewDoc();
		Assert.True(doc.SetProperty("okButton", "Content", "Go \"on\""));
		Changed(doc, ("Content=\"OK\"", "Content=\"Go &quot;on&quot;\""));
	}

	[Fact]
	public void ANewAttributeFollowsTheOthers()
	{
		var doc = NewDoc();
		Assert.True(doc.SetProperty("okButton", "Width", "80"));
		Assert.True(doc.SetProperty("heading", "Width", "90"));
		Assert.Equal(Source.Replace("Content=\"OK\"/>", "Content=\"OK\"\n            Width=\"80\"/>").Replace("Text=\"Notes\"/>", "Text=\"Notes\" Width=\"90\"/>"), doc.ToXaml());
	}

	[Fact]
	public void AnAttributeOfTheRootChangesInItsPlace()
	{
		var doc = NewDoc();
		Assert.True(doc.SetProperty("mainWindow", "Title", "Neu"));
		Changed(doc, ("Title='Notes'", "Title=\"Neu\""));
	}

	[Fact]
	public void ARemovedAttributeLeavesNoSpace()
	{
		var doc = NewDoc();
		Assert.True(doc.ResetProperty("rootPanel", "Spacing"));
		Changed(doc, (" Spacing=\"8\"", ""));
	}

	[Fact]
	public void ARenameChangesOnlyTheName()
	{
		var doc = NewDoc();
		Assert.True(doc.Rename("cancelButton", "noButton"));
		Changed(doc, ("cancelButton", "noButton"));
	}

	[Fact]
	public void ALineBreakInAValueStaysALineBreak()
	{
		var doc = NewDoc();
		Assert.True(doc.SetProperty("heading", "Text", "a\nb\tc"));
		Assert.Equal("a\nb\tc", MxamlDocument.Parse(doc.ToXaml()).Find("heading")!.FindAttribute("Text")!.Value);
	}

	[Fact]
	public void AnAddedElementIsIndentedAsItsNeighbours()
	{
		var doc = NewDoc();
		Assert.True(doc.Add("rootPanel", "Label", 1));
		Changed(doc, ("Text=\"Notes\"/>\n", "Text=\"Notes\"/>\n    <Label Name=\"label1\" />\n"));
	}

	[Fact]
	public void TheFirstChildOpensAnEmptyElementAndItsRemovalClosesIt()
	{
		var doc = NewDoc();
		Assert.True(doc.Add("empty", "Label"));
		Changed(doc, ("<StackPanel Name=\"empty\"/>", "<StackPanel Name=\"empty\">\n      <Label Name=\"label1\" />\n    </StackPanel>"));
		Assert.True(doc.Remove("label1"));
		Assert.Equal(Source.Replace("<StackPanel Name=\"empty\"/>", "<StackPanel Name=\"empty\" />"), doc.ToXaml());
	}

	[Fact]
	public void ARemovedElementLeavesTheCommentsAroundIt()
	{
		var doc = NewDoc();
		Assert.True(doc.Remove("okButton"));
		Changed(doc, ("\n    <Button Name=\"okButton\"\n            Content=\"OK\"/>", ""));
	}

	[Fact]
	public void AMovedElementTakesItsCommentAlong()
	{
		var doc = NewDoc();
		Assert.True(doc.Reorder("okButton", -1));
		var text = doc.ToXaml();
		Assert.True(text.IndexOf("of the window") < text.IndexOf("okButton") && text.IndexOf("okButton") < text.IndexOf("heading"));
		Assert.Contains("<Button Name=\"okButton\"\n            Content=\"OK\"/>", text);
		Assert.True(doc.Reorder("okButton", 1));
		Assert.Equal(Source, doc.ToXaml());
	}

	[Fact]
	public void WrappedElementsMoveInAndOutByOneStep()
	{
		var doc = NewDoc();
		Assert.True(doc.Wrap(new[] { "colors" }, "Border", out var created));
		Changed(doc, ("""
 <!-- last -->
    <ComboBox Name="colors">
      <!-- red first -->
      <Item>red</Item>
      <Item>green</Item>
    </ComboBox>
""", """

    <Border Name="border1"> <!-- last -->
      <ComboBox Name="colors">
        <!-- red first -->
        <Item>red</Item>
        <Item>green</Item>
      </ComboBox>
    </Border>
"""));
		Assert.True(doc.Unwrap(created));
		Assert.Equal(Source, doc.ToXaml());
	}

	[Fact]
	public void ACopyIsPastedAsItWasWritten()
	{
		var doc = NewDoc();
		var snippets = doc.CopySnippets(new[] { "okButton", "colors" })!;
		Assert.True(doc.Paste("empty", snippets, out _));
		Assert.Contains("""
    <StackPanel Name="empty">
      <Button Name="okButton1"
            Content="OK"/>
      <ComboBox Name="colors1">
        <!-- red first -->
        <Item>red</Item>
        <Item>green</Item>
      </ComboBox>
    </StackPanel>
""", doc.ToXaml());
	}

	[Fact]
	public void ItemsKeepTheirCommentsAndIndentation()
	{
		var doc = NewDoc();
		Assert.True(doc.SetItems("colors", new[] { "red", "blue", "black" }));
		Changed(doc, ("<Item>green</Item>", "<Item>blue</Item>\n      <Item>black</Item>"));
		Assert.True(doc.SetItems("colors", System.Array.Empty<string>()));
		Assert.Contains("<!-- red first -->", doc.ToXaml());
		Assert.False(MxamlDocument.Parse(doc.ToXaml()).HasErrors);
	}

	[Fact]
	public void WindowsLineEndsStay()
	{
		var source = Source.Replace("\n", "\r\n");
		var doc = NewDoc(source);
		Assert.True(doc.Add("empty", "Label"));
		Assert.True(doc.SetProperty("okButton", "Width", "80"));
		Assert.DoesNotContain('\n', doc.ToXaml().Replace("\r\n", ""));
	}

	[Fact]
	public void ADocumentOnOneLineCanBeChanged()
	{
		var doc = NewDoc("<Window xmlns=\"http://schemas.lextudio.com/mewui/2026\" Class=\"A.B\" Name=\"w\"><StackPanel Name=\"p\"><Label Name=\"a\"/><!--x--><Label Name=\"b\"></Label></StackPanel></Window>");
		Assert.True(doc.SetProperty("a", "Text", "1"));
		Assert.Contains("<StackPanel Name=\"p\"><Label Name=\"a\" Text=\"1\"/><!--x--><Label Name=\"b\"></Label></StackPanel></Window>", doc.ToXaml());
		Assert.True(doc.Add("p", "Label"));
		Assert.False(MxamlDocument.Parse(doc.ToXaml()).HasErrors);
	}

	[Fact]
	public void MarkupInCommentsAndValuesIsNoElement()
	{
		var source = Source.Replace("<!-- everything -->", "<!-- <Label Name=\"no\"> --><?pi <a> ?>").Replace("Text=\"Notes\"", "Text='a > \"b\"'");
		var doc = NewDoc(source);
		Assert.True(doc.SetProperty("rootPanel", "Spacing", "9"));
		Assert.Equal(source.Replace("Spacing=\"8\"", "Spacing=\"9\""), doc.ToXaml());
	}

	[Fact]
	public void ATextThatIsNotXmlIsReturnedAndNotChanged()
	{
		var doc = NewDoc();
		var broken = Source.Replace("</StackPanel>", "</StackPane");
		Assert.False(doc.Reset(broken));
		Assert.False(doc.LastParseSucceeded);
		Assert.False(doc.SetProperty("okButton", "Content", "x"));
		Assert.Equal(broken, doc.ToXaml());
		Assert.True(doc.Reset(Source));
		Assert.True(doc.SetProperty("okButton", "Content", "x"));
	}

	const string Prefixed = "<Window xmlns=\"http://schemas.lextudio.com/mewui/2026\" xmlns:m=\"http://schemas.lextudio.com/mewui/2026\" Class=\"A.B\" Name=\"w\">\n  <m:StackPanel Name=\"p\"/>\n</Window>";

	[Fact]
	public void AnElementWithAPrefixIsClosedWithIt()
	{
		var doc = NewDoc(Prefixed);
		Assert.True(doc.Add("p", "Label"));
		Assert.Equal(Prefixed.Replace("\"p\"/>", "\"p\">\n    <Label Name=\"label1\" />\n  </m:StackPanel>"), doc.ToXaml());
		Assert.True(doc.Undo());
		Assert.Equal(Prefixed, doc.ToXaml());
	}

	[Fact]
	public void AnEmptiedElementKeepsTheCommentInIt()
	{
		var doc = NewDoc();
		Assert.True(doc.Wrap(new[] { "colors" }, "Border", out _));
		Assert.True(doc.Remove("colors"));
		Assert.Contains("<Border Name=\"border1\"> <!-- last -->", doc.ToXaml());
		Assert.False(MxamlDocument.Parse(doc.ToXaml()).HasErrors);
	}

	[Fact]
	public void ItemsBesideAWrongChildAreNotLost()
	{
		var text = Source.Replace("<Item>green</Item>", "<Label Name=\"wrong\"/>");
		var doc = new MxamlDocument();
		Assert.False(doc.Reset(text));
		doc.SetProperty("okButton", "Content", "x");
		Assert.Contains("<Item>red</Item>", doc.ToXaml());
		Assert.Contains("<Label Name=\"wrong\"/>", doc.ToXaml());
	}
}

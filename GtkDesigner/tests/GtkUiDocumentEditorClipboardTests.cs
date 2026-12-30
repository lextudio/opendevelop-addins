using ICSharpCode.GtkDesigner;
using Xunit;

public sealed class GtkUiDocumentEditorClipboardTests
{
	const string Source = """
<?xml version="1.0" encoding="UTF-8"?>
<interface>
  <requires lib="gtk" version="4.0" />
  <object class="GtkApplicationWindow" id="mainWindow">
    <child><object class="GtkBox" id="contentBox">
      <child><object class="GtkButton" id="runButton"><property name="label">Run</property><signal name="clicked" handler="OnRun" /></object></child>
      <child><object class="GtkBox" id="panel">
        <child><object class="GtkLabel" id="caption"><property name="mnemonic-widget">runButton</property></object></child>
        <child><object class="GtkEntry" id="field" /></child>
        <child><object class="GtkLabel" id="fieldLabel"><property name="mnemonic-widget">field</property></object></child>
      </object></child>
    </object></child>
  </object>
</interface>
""";

	[Fact] public void CopyTakesOuterSelectionsAndRejectsTheRoot()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		Assert.Null(editor.CopySnippets(new[] { "mainWindow" }));
		var snippets = Assert.Single(editor.CopySnippets(new[] { "panel", "field" })!);
		Assert.StartsWith("<child>", snippets);
		Assert.Contains("id=\"field\"", snippets);
	}

	[Fact] public void PasteMakesIdsUniqueAndFollowsInnerReferencesInOneUndoStep()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		var before = editor.Text;
		var snippets = editor.CopySnippets(new[] { "panel" })!;
		// Pasting onto a leaf goes to its container; after "runButton" keeps the copy beside it.
		Assert.True(editor.Paste("runButton", snippets, out var created, afterId: "runButton"), editor.Error);
		Assert.Equal(new[] { "panel1" }, created);
		Assert.Contains("id=\"caption1\"", editor.Text);
		Assert.Contains("id=\"field1\"", editor.Text);
		// A reference to an object inside the paste follows its rename; one to outside does not.
		Assert.Contains("<property name=\"mnemonic-widget\">field1</property>", editor.Text);
		Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(editor.Text, "<property name=\"mnemonic-widget\">runButton</property>").Count);
		Assert.True(editor.Text.IndexOf("id=\"runButton\"", StringComparison.Ordinal) < editor.Text.IndexOf("id=\"panel1\"", StringComparison.Ordinal));
		Assert.True(editor.Text.IndexOf("id=\"panel1\"", StringComparison.Ordinal) < editor.Text.IndexOf("id=\"panel\"", StringComparison.Ordinal));
		Assert.Equal("panel1", editor.Roots[0].Children[0].Children[1].Id);

		Assert.True(editor.Undo());
		Assert.Equal(before, editor.Text);
	}

	[Fact] public void PasteRemapsReferencesBetweenSnippetsAndNamesIdLessRoots()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		// A label and its mnemonic widget copied as two separate snippets.
		var snippets = editor.CopySnippets(new[] { "field", "fieldLabel" })!;
		Assert.Equal(2, snippets.Count);
		Assert.True(editor.Paste("contentBox", snippets.Append("<child><object class=\"GtkSeparator\" /></child>").ToArray(), out var created));
		Assert.Equal(new[] { "field1", "fieldLabel1", "$contentBox_5" }, created);
		Assert.DoesNotContain("$contentBox", editor.Text);
		Assert.Contains("<property name=\"mnemonic-widget\">field1</property>", editor.Text);
		Assert.Contains("class=\"GtkSeparator\"", editor.Text);
	}

	[Fact] public void RenameFollowsAMnemonicWidgetReference()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		Assert.True(editor.Rename("field", "nameEntry"));
		Assert.Contains("<property name=\"mnemonic-widget\">nameEntry</property>", editor.Text);
		// The caption's reference to another widget is not repointed.
		Assert.Contains("<property name=\"mnemonic-widget\">runButton</property>", editor.Text);
	}

	[Theory]
	[InlineData("<child>", "</child>")]
	[InlineData("<property name=\"child\">", "</property>")]
	public void PasteIntoAFullWindow_GoesIntoTheContainerItHolds(string open, string close)
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset($"<interface><object class=\"GtkWindow\" id=\"w\">{open}<object class=\"GtkBox\" id=\"box\" />{close}</object></interface>"), editor.Error);
		Assert.True(editor.Paste("w", new[] { "<child><object class=\"GtkButton\" id=\"b\" /></child>" }, out var created), editor.Error);
		Assert.Equal(new[] { "b" }, created);
		var pasted = System.Xml.Linq.XDocument.Parse(editor.Text).Descendants("object").Single(e => (string?)e.Attribute("id") == "b");
		Assert.Equal("box", (string?)pasted.Parent!.Parent!.Attribute("id"));
	}

	[Theory]
	[InlineData("<object class=\"GtkWindow\" id=\"w\"><child><object class=\"GtkLabel\" id=\"a\" /></child></object>", null)]
	[InlineData("<object class=\"GtkFrame\" id=\"w\"><child><object class=\"GtkBox\" id=\"a\" /></child></object>", "a")]
	[InlineData("<object class=\"GtkPaned\" id=\"w\"><child><object class=\"GtkBox\" id=\"a\" /></child><child><object class=\"GtkBox\" id=\"c\" /></child></object>", null)]
	public void PasteWithoutRoom_ChangesNothing(string root, string? afterId)
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset($"<interface>{root}</interface>"), editor.Error);
		var before = editor.Text;
		Assert.False(editor.Paste("w", new[] { "<child><object class=\"GtkButton\" id=\"b\" /></child>" }, out _, afterId));
		Assert.Equal(before, editor.Text);
		Assert.NotEqual("", editor.Refusal);
	}

	[Fact]
	public void ATitleBar_TakesNoRoomInAWindow()
	{
		const string bar = "<child type=\"titlebar\"><object class=\"GtkHeaderBar\" id=\"bar\" /></child>";
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset("<interface><object class=\"GtkWindow\" id=\"w\"><child><object class=\"GtkBox\" id=\"box\" /></child></object></interface>"), editor.Error);
		Assert.True(editor.Paste("w", new[] { bar }, out _), editor.Error);
		Assert.Equal("w", (string?)System.Xml.Linq.XDocument.Parse(editor.Text).Descendants("object").Single(e => (string?)e.Attribute("id") == "bar").Parent!.Parent!.Attribute("id"));

		// A window with nothing but a title bar still takes its content.
		Assert.True(editor.Reset("<interface><object class=\"GtkWindow\" id=\"w\">" + bar + "</object></interface>"), editor.Error);
		Assert.True(editor.Add("w", "GtkBox"), editor.Refusal);
	}

	[Theory]
	[InlineData("<object class=\"GtkWindow\" id=\"w\"><property name=\"child\"><object class=\"GtkBox\" id=\"a\" /></property></object>")]
	[InlineData("<object class=\"GtkPaned\" id=\"w\"><property name=\"start-child\"><object class=\"GtkBox\" id=\"a\" /></property><property name=\"end-child\"><object class=\"GtkBox\" id=\"c\" /></property></object>")]
	public void ContentHeldInAProperty_LeavesNoRoom(string root)
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset($"<interface>{root}</interface>"), editor.Error);
		var before = editor.Text;
		Assert.False(editor.Add("w", "GtkButton"));
		Assert.NotEqual("", editor.Refusal);
		Assert.Equal(before, editor.Text);
	}

	[Fact] public void PasteRejectsMarkupThatIsNotAGtkChild()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		Assert.False(editor.Paste("contentBox", new[] { "not xml" }, out _));
		Assert.False(editor.Paste("contentBox", new[] { "<object class=\"GtkLabel\" />" }, out _));
		Assert.False(editor.Paste("contentBox", new[] { "<child><template class=\"X\" parent=\"GtkBox\" /></child>" }, out _));
		Assert.False(editor.CanUndo);
	}

}

public sealed class GtkUiDocumentEditorWrapTests
{
	const string Source = """
<?xml version="1.0" encoding="UTF-8"?>
<interface>
  <requires lib="gtk" version="4.0" />
  <object class="GtkApplicationWindow" id="mainWindow">
    <child><object class="GtkGrid" id="grid">
      <child><object class="GtkLabel" id="caption"><layout><property name="column">0</property><property name="row">1</property></layout></object></child>
      <child><object class="GtkButton" id="ok"><layout><property name="column">1</property><property name="row">1</property></layout></object></child>
      <child><object class="GtkButton" id="cancel"><layout><property name="column">2</property><property name="row">1</property></layout></object></child>
    </object></child>
  </object>
</interface>
""";

	[Fact] public void WrapsSiblingsInABoxThatTakesTheFirstCellInOneUndoStep()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		var before = editor.Text;
		Assert.True(editor.Wrap(new[] { "cancel", "ok" }, "GtkBox", out var created), editor.Error);
		Assert.Equal("box1", created);
		var grid = editor.Roots[0].Children[0];
		Assert.Equal(new[] { "caption", "box1" }, grid.Children.Select(c => c.Id));
		var box = grid.Children[1];
		Assert.Equal(new[] { "ok", "cancel" }, box.Children.Select(c => c.Id));
		Assert.Equal("1", box.Layout!["column"]);
		Assert.Equal("1", box.Layout!["row"]);
		Assert.True(box.Children.All(c => c.Layout == null || c.Layout.Count == 0));
		Assert.Equal("vertical", box.Properties["orientation"]);
		Assert.True(editor.Undo());
		Assert.Equal(before, editor.Text);
	}

	[Fact] public void RefusesTheRootMixedParentsAndSeveralIntoAFrame()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		Assert.False(editor.Wrap(new[] { "mainWindow" }, "GtkBox", out _));
		Assert.False(editor.Wrap(new[] { "ok", "grid" }, "GtkBox", out _));
		Assert.False(editor.Wrap(new[] { "ok", "cancel" }, "GtkFrame", out _));
		Assert.False(editor.Wrap(new[] { "ok" }, "GtkButton", out _));
		Assert.True(editor.Wrap(new[] { "ok" }, "GtkFrame", out var frame));
		Assert.Equal("frame1", frame);
	}
}

public sealed class GtkUiDocumentEditorUnwrapTests
{
	const string Source = """
<?xml version="1.0" encoding="UTF-8"?>
<interface>
  <requires lib="gtk" version="4.0" />
  <object class="GtkApplicationWindow" id="mainWindow">
    <child><object class="GtkGrid" id="grid">
      <child><object class="GtkLabel" id="caption"><layout><property name="column">0</property></layout></object></child>
      <child><object class="GtkBox" id="row"><layout><property name="column">1</property><property name="row">2</property></layout>
        <child><object class="GtkButton" id="ok"/></child>
        <child><object class="GtkButton" id="cancel"/></child>
      </object></child>
      <child><object class="GtkFrame" id="frame"><layout><property name="column">3</property></layout>
        <child><object class="GtkLabel" id="framed"/></child>
      </object></child>
    </object></child>
  </object>
</interface>
""";

	[Fact] public void UnwrapPutsChildrenInPlaceInOneUndoStep()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		var before = editor.Text;
		Assert.True(editor.Unwrap("row"), editor.Error);
		Assert.Equal(new[] { "caption", "ok", "cancel", "frame" }, editor.Roots[0].Children[0].Children.Select(c => c.Id));
		Assert.True(editor.Undo());
		Assert.Equal(before, editor.Text);
	}

	[Fact] public void ALoneChildInheritsTheContainersLayout()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		Assert.True(editor.Unwrap("frame"));
		var framed = editor.Roots[0].Children[0].Children.Single(c => c.Id == "framed");
		Assert.Equal("3", framed.Layout!["column"]);
	}

	[Fact] public void RefusesRootLeavesAndSeveralChildrenIntoAWindow()
	{
		var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Source), editor.Error);
		Assert.False(editor.Unwrap("mainWindow"));
		Assert.False(editor.Unwrap("ok"));
		// The window holds one child; the grid's three children would not fit.
		Assert.False(editor.Unwrap("grid"));
		Assert.False(editor.CanUndo);
	}

}

public sealed class GtkUiDocumentEditorItemsTests
{
	const string Source = """
<?xml version="1.0" encoding="UTF-8"?>
<interface>
  <requires lib="gtk" version="4.0" />
  <object class="GtkApplicationWindow" id="mainWindow">
    <child><object class="GtkBox" id="box">
      <child><object class="GtkDropDown" id="size"><items><item translatable="yes" context="size">Small</item><item>Large</item></items></object></child>
      <child><object class="GtkDropDown" id="empty"/></child>
      <child><object class="GtkDropDown" id="modelled"><property name="model"><object class="GtkStringList" id="list"/></property></object></child>
      <child><object class="GtkListView" id="view"><property name="model"><object class="GtkStringList" id="viewModel"><items><item translatable="yes">Alpha</item><item>Beta</item></items></object></property></object></child>
      <child><object class="GtkListView" id="referenced"><property name="model">list</property></object></child>
      <child><object class="GtkButton" id="ok"/></child>
    </object></child>
  </object>
</interface>
""";

	[Fact] public void ReadsADropDownsOwnItemsOnly()
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset(Source), editor.Error);
		Assert.Equal(new[] { "Small", "Large" }, editor.GetItems("size"));
		Assert.Empty(editor.GetItems("empty")!);
		// An inline GtkStringList model is editable even when empty; a model reference is not.
		Assert.Empty(editor.GetItems("modelled")!);
		Assert.Equal(new[] { "Alpha", "Beta" }, editor.GetItems("view"));
		Assert.Null(editor.GetItems("referenced"));
		Assert.Null(editor.GetItems("ok"));
	}

	[Fact] public void EditsItemsKeepingAttributesInOneUndoStep()
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset(Source), editor.Error);
		Assert.True(editor.SetItems("size", new[] { (1, "Large"), (0, "Tiny"), (-1, "Huge") }), editor.Error);
		Assert.Equal(new[] { "Large", "Tiny", "Huge" }, editor.GetItems("size"));
		Assert.Contains("<item translatable=\"yes\" context=\"size\">Tiny</item>", editor.Text);
		Assert.Contains("<item translatable=\"yes\">Huge</item>", editor.Text);
		// GTK refuses <items> in the drop-down itself, so the edit moves the list into a model.
		Assert.Contains("id=\"size\"><property name=\"model\"><object class=\"GtkStringList\" id=\"listModel1\"><items>", editor.Text);
		Assert.True(editor.Undo());
		Assert.Equal(new[] { "Small", "Large" }, editor.GetItems("size"));

		// First items on an empty drop-down create its model; clearing empties the model.
		Assert.True(editor.SetItems("empty", new[] { (-1, "One") }));
		Assert.Equal(new[] { "One" }, editor.GetItems("empty"));
		Assert.Contains("id=\"empty\"><property name=\"model\"><object class=\"GtkStringList\" id=\"listModel1\"><items>", editor.Text);
		Assert.True(editor.SetItems("empty", Array.Empty<(int, string)>()));
		Assert.Empty(editor.GetItems("empty")!);
		Assert.Contains("<object class=\"GtkStringList\" id=\"listModel1\"", editor.Text);
		// Clearing the refused form leaves nothing of it.
		Assert.True(editor.SetItems("size", Array.Empty<(int, string)>()));
		Assert.Matches("<object class=\"GtkDropDown\" id=\"size\"\\s*(/>|></object>)", editor.Text);
	}

	[Fact] public void RefusesModelReferencesAndBadSourceIndexes()
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset(Source), editor.Error);
		Assert.False(editor.SetItems("referenced", new[] { (-1, "x") }));
		Assert.False(editor.SetItems("ok", new[] { (-1, "x") }));
		Assert.False(editor.SetItems("size", new[] { (5, "x") }));
		Assert.False(editor.SetItems("size", new[] { (0, "a"), (0, "b") }));
		Assert.False(editor.CanUndo);
	}

	[Fact] public void EditsAListViewsInlineStringListModel()
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset(Source), editor.Error);
		Assert.True(editor.SetItems("view", new[] { (1, "Beta"), (0, "Alfa"), (-1, "Gamma") }), editor.Error);
		Assert.Equal(new[] { "Beta", "Alfa", "Gamma" }, editor.GetItems("view"));
		Assert.Contains("<object class=\"GtkStringList\" id=\"viewModel\"><items>", editor.Text);
		Assert.Contains("<item translatable=\"yes\">Alfa</item>", editor.Text);
		Assert.True(editor.Undo());
		Assert.Equal(new[] { "Alpha", "Beta" }, editor.GetItems("view"));

		// The empty inline model on the drop-down becomes editable the same way.
		Assert.True(editor.SetItems("modelled", new[] { (-1, "One") }), editor.Error);
		Assert.Equal(new[] { "One" }, editor.GetItems("modelled"));
	}
}

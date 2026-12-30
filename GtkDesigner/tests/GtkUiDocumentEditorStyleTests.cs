using ICSharpCode.GtkDesigner;
using Xunit;

public class GtkUiDocumentEditorStyleTests
{
	const string Source = """
		<interface>
		  <requires lib="gtk" version="4.0"/>
		  <object class="GtkBox" id="box">
		    <child>
		      <object class="GtkButton" id="ok">
		        <style>
		          <!-- look -->
		          <class name="flat"/>
		          <class name="pill"/>
		        </style>
		      </object>
		    </child>
		  </object>
		</interface>
		""";

	static GtkUiDocumentEditor Open()
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset(Source), editor.Error);
		return editor;
	}

	[Fact] public void AddsRenamesAndMovesClassesInOneUndoStep()
	{
		var editor = Open();
		Assert.True(editor.SetStyleClasses("ok", new[] { (1, "circular"), (0, "flat"), (-1, "suggested-action") }), editor.Refusal);
		Assert.Equal(new[] { "circular", "flat", "suggested-action" }, editor.GetStyleClasses("ok"));
		// The comment stays and the new entry gets a line of its own.
		Assert.Contains("<!-- look -->\n          <class name=\"circular\"/>\n          <class name=\"flat\"/>\n          <class name=\"suggested-action\"/>\n        </style>", editor.Text.Replace("\r", ""));
		Assert.True(editor.Undo());
		Assert.Equal(new[] { "flat", "pill" }, editor.GetStyleClasses("ok"));
		Assert.False(editor.CanUndo);
	}

	[Fact] public void FirstClassCreatesTheStyleElementAndTheLastTakesItAway()
	{
		var editor = Open();
		Assert.Empty(editor.GetStyleClasses("box"));
		Assert.True(editor.SetStyleClasses("box", new[] { (-1, "card") }), editor.Refusal);
		Assert.Matches("<style>\\s*<class name=\"card\"/>\\s*</style>", editor.Text);
		Assert.Equal(new[] { "flat", "pill" }, editor.GetStyleClasses("ok")); // only the object's own
		Assert.True(editor.SetStyleClasses("box", System.Array.Empty<(int, string)>()), editor.Refusal);
		Assert.DoesNotContain("card", editor.Text);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(editor.Text, "<style>"));
		// A comment is somebody's text: it keeps its element.
		Assert.True(editor.SetStyleClasses("ok", System.Array.Empty<(int, string)>()), editor.Refusal);
		Assert.Contains("<!-- look -->", editor.Text);
	}

	[Theory]
	[InlineData(".card")]
	[InlineData("a b")]
	[InlineData(" ")]
	[InlineData("flat")]
	public void RefusesWhatIsNoClassNameOrIsThereAlready(string name)
	{
		var editor = Open();
		Assert.False(editor.SetStyleClasses("ok", new[] { (0, "flat"), (1, "pill"), (-1, name) }));
		Assert.False(string.IsNullOrEmpty(editor.Refusal));
		Assert.False(editor.CanUndo);
	}

	[Fact] public void RefusesBadSourceIndexesAndKeepsAnUnchangedListWithoutAnUndoStep()
	{
		var editor = Open();
		Assert.False(editor.SetStyleClasses("ok", new[] { (7, "flat") }));
		Assert.False(editor.SetStyleClasses("ok", new[] { (0, "a"), (0, "b") }));
		Assert.False(editor.SetStyleClasses("missing", new[] { (-1, "a") }));
		Assert.True(editor.SetStyleClasses("ok", new[] { (0, "flat"), (1, "pill") }));
		Assert.False(editor.CanUndo);
	}
}

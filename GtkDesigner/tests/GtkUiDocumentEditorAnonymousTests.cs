using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.GtkDesigner;
using Xunit;

/// <summary>Objects without an id (what Blueprint writes): they are edited by the designer's own names, which stay in memory.</summary>
public class GtkUiDocumentEditorAnonymousTests
{
	const string Document = """
		<interface>
		  <object class="GtkBox">
		    <child><object class="GtkLabel"><property name="label">A</property></object></child>
		    <child><object class="GtkLabel"><property name="label">B</property></object></child>
		    <child><object class="GtkBox"><child><object class="GtkLabel"><property name="label">C</property></object></child></object></child>
		  </object>
		</interface>
		""";

	static GtkUiDocumentEditor Load(string text = Document) { var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(text), editor.Error); return editor; }
	static IEnumerable<GtkUiNode> All(GtkUiNode node) => node.Children.SelectMany(All).Prepend(node);
	static string Label(GtkUiDocumentEditor editor, string id) => editor.Roots.SelectMany(All).Single(n => n.Id == id).Properties["label"];
	static string Order(GtkUiDocumentEditor editor) => string.Concat(XDocument.Parse(editor.Text).Descendants("property").Where(p => (string?)p.Attribute("name") == "label").Select(p => p.Value));
	static void NothingWritten(GtkUiDocumentEditor editor) { Assert.DoesNotContain("id=", editor.Text); Assert.DoesNotContain("$", editor.Text); }

	[Fact]
	public void AnEditOfAProperty_GoesToTheObject_AndWritesNoId()
	{
		var editor = Load();
		Assert.True(editor.SetProperty("$root1_2", "label", "X"));
		Assert.True(editor.SetProperty("$root1_3_1", "label", "Y"));
		Assert.True(editor.SetLayoutProperty("$root1_1", "column", "1"));
		Assert.True(editor.SetSignal("$root1_1", "notify", "on_notify"));
		Assert.Equal("AXY", Order(editor));
		NothingWritten(editor);
	}

	[Fact]
	public void ANameStaysWithItsObject_WhenOthersMoveOrGo()
	{
		var editor = Load();
		Assert.True(editor.Reorder("$root1_1", 1));
		Assert.Equal("BAC", Order(editor));
		Assert.Equal("A", Label(editor, "$root1_1"));
		Assert.True(editor.Remove("$root1_2"));
		Assert.True(editor.SetProperty("$root1_1", "label", "X"));
		Assert.Equal("XC", Order(editor));
		NothingWritten(editor);

		Assert.True(editor.Undo()); Assert.True(editor.Undo());
		Assert.Equal("BAC", Order(editor));
		Assert.Equal("B", Label(editor, "$root1_2"));
		Assert.True(editor.Redo());
		Assert.Equal("A", Label(editor, "$root1_1"));
		// The source editor hands the same text back.
		Assert.True(editor.Reset(editor.Text));
		Assert.Equal("A", Label(editor, "$root1_1"));
	}

	[Fact]
	public void SeveralObjectsAreRemoved_NotTheirNeighbours()
	{
		var editor = Load();
		Assert.True(editor.Remove(new[] { "$root1_1", "$root1_2" }, out _));
		Assert.Equal("C", Order(editor));
		// One undo step.
		Assert.True(editor.Undo());
		Assert.Equal(Document.ReplaceLineEndings("\n"), editor.Text.ReplaceLineEndings("\n"));
		Assert.False(editor.CanUndo);

		// An object inside another one of the list goes with it.
		Assert.True(editor.Remove(new[] { "$root1_3", "$root1_3_1" }, out _));
		Assert.Equal("AB", Order(editor));
		// The root cannot go, and then nothing goes.
		Assert.False(editor.Remove(new[] { "$root1_1", "$root1" }, out var failed));
		Assert.Equal("$root1", failed);
		Assert.Equal("AB", Order(editor));
	}

	[Fact]
	public void APasteIntoAnotherDepth_IsIndentedForIt()
	{
		const string text = """
			<interface>
			  <object class="GtkBox">
			    <child>
			      <object class="GtkBox">
			        <child>
			          <object class="GtkLabel">
			            <property name="label">A</property>
			          </object>
			        </child>
			      </object>
			    </child>
			    <child>
			      <object class="GtkLabel">
			        <property name="label">B</property>
			      </object>
			    </child>
			  </object>
			</interface>
			""";
		static string[] Pasted(string target, string source, string label, bool first = false)
		{
			var editor = Load(text);
			Assert.True(editor.Paste(target, editor.CopySnippets(new[] { source })!, out _));
			var lines = editor.Text.ReplaceLineEndings("\n").Split('\n');
			bool Has(string line) => line.Contains(">" + label + "<");
			var at = first ? Array.FindIndex(lines, Has) : Array.FindLastIndex(lines, Has);
			return lines[(at - 2)..(at + 3)];
		}
		static string[] At(string indent, string label) => new[] { "<child>", "  <object class=\"GtkLabel\">", "    <property name=\"label\">" + label + "</property>", "  </object>", "</child>" }.Select(line => indent + line).ToArray();
		Assert.Equal(At("        ", "B"), Pasted("$root1_1", "$root1_2", "B", first: true));
		Assert.Equal(At("    ", "A"), Pasted("$root1", "$root1_1_1", "A"));
	}

	[Fact]
	public void AFailedBatch_LeavesTheNames()
	{
		var editor = Load();
		Assert.False(editor.Batch(() => editor.Remove("$root1_1") && editor.Remove("none")));
		Assert.Equal("ABC", Order(editor));
		Assert.Equal("B", Label(editor, "$root1_2"));
	}

	[Fact]
	public void CopyAndPaste_NamesTheCopy()
	{
		var editor = Load();
		var snippets = editor.CopySnippets(new[] { "$root1_1" });
		Assert.True(editor.Paste("$root1", snippets!, out var created, "$root1_1"));
		Assert.Equal("AABC", Order(editor));
		var copy = Assert.Single(created);
		Assert.NotEqual("$root1_1", copy);
		Assert.True(editor.SetProperty(copy, "label", "X"));
		Assert.Equal("AXBC", Order(editor));
		Assert.Equal("B", Label(editor, "$root1_2"));
		NothingWritten(editor);
	}

	[Fact]
	public void WrapAndUnwrap_KeepTheNames()
	{
		var editor = Load();
		Assert.True(editor.Wrap(new[] { "$root1_1", "$root1_2" }, "GtkBox", out var box));
		Assert.Equal("B", Label(editor, "$root1_2"));
		Assert.True(editor.Unwrap(box));
		Assert.True(editor.Unwrap("$root1_3"));
		Assert.Equal("C", Label(editor, "$root1_3_1"));
		NothingWritten(editor);
	}

	[Fact]
	public void MovedElements_KeepTheLayoutOfTheFile()
	{
		const string text = """
			<interface>
			  <object class="GtkBox">
			    <child>
			      <object class="GtkLabel">
			        <property name="label">A</property>
			      </object>
			    </child>
			    <child><object class="GtkLabel"><property name="label">B</property></object></child>
			    <child>
			      <object class="GtkButton"/>
			    </child>
			  </object>
			</interface>
			""";
		static string[] Lines(string t) => t.ReplaceLineEndings("\n").Split('\n');
		foreach (var delta in new[] { 1, 2 }) {
			var editor = Load(text);
			Assert.True(editor.Reorder("$root1_1", delta));
			// The same lines in another order.
			Assert.Equal(Lines(text).Order(StringComparer.Ordinal), Lines(editor.Text).Order(StringComparer.Ordinal));
			Assert.True(editor.Reorder("$root1_1", -delta));
			Assert.Equal(Lines(text), Lines(editor.Text));
		}
		var wrapped = Load(text);
		Assert.True(wrapped.Wrap(new[] { "$root1_1", "$root1_2" }, "GtkBox", out var box));
		Assert.Contains("            <property name=\"label\">A</property>", Lines(wrapped.Text));
		Assert.Contains("        <child><object class=\"GtkLabel\"><property name=\"label\">B</property></object></child>", Lines(wrapped.Text));
		// A later edit elsewhere, and a second move of the same elements to another depth.
		var before = Lines(wrapped.Text);
		Assert.True(wrapped.SetProperty("$root1_3", "label", "X")); Assert.True(wrapped.SetProperty("$root1_3", "label", null));
		Assert.Equal(before.Where(line => line.Contains("label")), Lines(wrapped.Text).Where(line => line.Contains("label")));
		Assert.True(wrapped.Wrap(new[] { "$root1_1", "$root1_2" }, "GtkBox", out var inner));
		Assert.True(wrapped.Unwrap(inner));
		Assert.Equal(before.Where(line => line.Contains("label")), Lines(wrapped.Text).Where(line => line.Contains("label")));
		Assert.True(wrapped.Undo()); Assert.True(wrapped.Undo()); Assert.True(wrapped.Undo()); Assert.True(wrapped.Undo());
		Assert.True(wrapped.Unwrap(box));
		Assert.Equal(Lines(text), Lines(wrapped.Text));
	}

	[Fact]
	public void AddsToAContainerWithoutId_FromTheToolboxAndTheSource()
	{
		var editor = Load();
		Assert.True(editor.Add("$root1_3", "GtkButton", 0));
		Assert.Equal("$root1_3", editor.Roots.SelectMany(All).Single(n => n.Children.Any(c => c.Id == "button1")).Id);
		var source = Load();
		Assert.True(source.AddAt(Document.IndexOf(">C<", StringComparison.Ordinal), "GtkButton"));
		Assert.Equal("$root1_3", source.Roots.SelectMany(All).Single(n => n.Children.Any(c => c.Id == "button1")).Id);
	}

	[Fact]
	public void OnlyRename_GivesAnObjectItsFirstId()
	{
		var editor = Load();
		Assert.True(editor.Rename("$root1_2", "title"));
		Assert.Equal("B", Label(editor, "title"));
		Assert.Single(XDocument.Parse(editor.Text).Descendants("object"), e => (string?)e.Attribute("id") == "title");
		Assert.True(editor.Undo());
		Assert.Equal("B", Label(editor, "$root1_2"));
	}

	[Fact]
	public void NamesAreUnique_BesideIdsThatLookAlike()
	{
		var editor = Load("""<interface><object class="GtkBox"><child><object class="GtkLabel"/></child></object><object class="GtkBox" id="root1"><child><object class="GtkLabel"/></child></object></interface>""");
		var ids = editor.Roots.SelectMany(All).Select(n => n.Id).ToList();
		Assert.Equal(ids.Count, ids.Distinct().Count());
		var preview = XDocument.Parse(editor.Text); editor.NameAnonymousObjects(preview);
		Assert.Equal(ids, preview.Descendants("object").Select(e => (string?)e.Attribute("id")));
	}

	[Fact]
	public void TheSortModelOfAColumnView_NeedsItsId()
	{
		var editor = Load("""<interface><object class="GtkColumnView"><property name="model"><object class="GtkSingleSelection"><property name="model"><object class="GtkStringList"/></property></object></property></object></interface>""");
		var before = editor.Text;
		Assert.False(editor.AddModelWrapper("$root1", "sort"));
		Assert.Contains("no ID", editor.Refusal);
		Assert.Equal(before, editor.Text);
		Assert.True(editor.SetModelData("$root1", "GListStore"));
		NothingWritten(editor);
	}
}

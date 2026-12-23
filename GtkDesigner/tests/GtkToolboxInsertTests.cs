using System;
using System.Linq;
using System.Xml.Linq;
using ICSharpCode.GtkDesigner;
using Xunit;

/// <summary>What a toolbox insert writes: the starter content of a new widget and the slot it takes in its container.</summary>
public sealed class GtkToolboxInsertTests
{
	static GtkUiDocumentEditor With(string container)
	{
		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset($"""<interface><requires lib="gtk" version="4.0" /><object class="{container}" id="host"></object></interface>"""), editor.Error);
		return editor;
	}

	static XElement Host(GtkUiDocumentEditor editor) => XDocument.Parse(editor.Text).Descendants("object").First(o => (string?)o.Attribute("id") == "host");
	static string?[] Slots(GtkUiDocumentEditor editor) => Host(editor).Elements("child").Select(c => (string?)c.Attribute("type")).ToArray();

	[Fact]
	public void EveryTool_GoesIntoABox_AndEachToolIsListedOnce()
	{
		Assert.Equal(GtkToolbox.ToolNames.Length, GtkToolbox.ToolNames.Distinct().Count());
		var editor = With("GtkBox");
		foreach (var tool in GtkToolbox.ToolNames)
			Assert.True(editor.Add("host", tool), tool + ": " + editor.Refusal);
		Assert.Equal(GtkToolbox.ToolNames, Host(editor).Elements("child").Select(c => (string?)c.Element("object")!.Attribute("class")));
	}

	[Theory]
	[InlineData("GtkAspectFrame")]
	[InlineData("GtkExpander")]
	[InlineData("GtkRevealer")]
	[InlineData("GtkSearchBar")]
	public void SingleChildContainer_RefusesASecondChild(string container)
	{
		var editor = With(container);
		Assert.True(editor.Add("host", "GtkLabel"));
		Assert.False(editor.Add("host", "GtkLabel"));
		Assert.Contains("single child", editor.Refusal);
	}

	[Theory]
	[InlineData("GtkFlowBox")]
	[InlineData("GtkListBox")]
	public void ListContainer_TakesSeveralPlainChildren(string container)
	{
		var editor = With(container);
		Assert.True(editor.Add("host", "GtkLabel"));
		Assert.True(editor.Add("host", "GtkButton", 0));
		Assert.Equal(new[] { "GtkButton", "GtkLabel" }, Host(editor).Elements("child").Select(c => (string?)c.Element("object")!.Attribute("class")));
		Assert.Equal(new string?[] { null, null }, Slots(editor));
	}

	[Fact]
	public void ActionBar_PacksAtItsEndsAndHoldsOneCenterWidget()
	{
		var editor = With("GtkActionBar");
		Assert.True(editor.Add("host", "GtkButton"));
		Assert.True(editor.Add("host", "GtkButton", 0));
		Assert.True(editor.Add("host", "GtkButton", 1));
		Assert.True(editor.Add("host", "GtkLabel", 2));
		Assert.False(editor.Add("host", "GtkLabel", 2));
		Assert.Contains("one center widget", editor.Refusal);
		Assert.Equal(new[] { "start", "start", "end", "center" }, Slots(editor));
	}

	[Fact]
	public void CenterBox_FillsItsThreeSlotsOnceEach()
	{
		var editor = With("GtkCenterBox");
		Assert.True(editor.Add("host", "GtkButton", 1));
		Assert.False(editor.Add("host", "GtkButton", 1));
		Assert.Contains("end of a GtkCenterBox", editor.Refusal);
		Assert.True(editor.Add("host", "GtkLabel"));
		Assert.True(editor.Add("host", "GtkLabel"));
		Assert.False(editor.Add("host", "GtkLabel"));
		Assert.Equal(new[] { "end", "start", "center" }, Slots(editor));
	}

	[Fact]
	public void Overlay_KeepsItsMainChild_AndPutsTheOthersOverIt()
	{
		var editor = With("GtkOverlay");
		Assert.True(editor.Add("host", "GtkPicture"));
		Assert.True(editor.Add("host", "GtkLabel"));
		Assert.True(editor.Add("host", "GtkButton"));
		Assert.Equal(new[] { null, "overlay", "overlay" }, Slots(editor));
	}

	[Theory]
	[InlineData("GtkStackSwitcher")]
	[InlineData("GtkStackSidebar")]
	public void StackSwitcher_BelongsToTheStackOfTheDocument(string switcher)
	{
		var editor = With("GtkBox");
		Assert.True(editor.Add("host", switcher));
		Assert.Empty(Host(editor).Descendants("property"));
		Assert.True(editor.Add("host", "GtkStack"));
		Assert.True(editor.Add("host", switcher));
		var linked = Assert.Single(Host(editor).Descendants("property"), p => (string?)p.Attribute("name") == "stack");
		Assert.Equal("stack1", linked.Value);
		Assert.True(editor.Rename("stack1", "pages"));
		Assert.Equal("pages", Host(editor).Descendants("property").Single(p => (string?)p.Attribute("name") == "stack").Value);
	}

	[Fact]
	public void Scale_StartsWithARangeToMoveIn()
	{
		var editor = With("GtkBox");
		Assert.True(editor.Add("host", "GtkScale"));
		var adjustment = Host(editor).Descendants("object").Single(o => (string?)o.Attribute("class") == "GtkAdjustment");
		Assert.Equal("100", adjustment.Elements("property").Single(p => (string?)p.Attribute("name") == "upper").Value);
	}
}

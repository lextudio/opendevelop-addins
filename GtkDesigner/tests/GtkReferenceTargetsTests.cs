using ICSharpCode.GtkDesigner;
using Xunit;

namespace GtkDesigner.Tests;

public sealed class GtkReferenceTargetsTests
{
	const string Document = """
		<?xml version="1.0" encoding="UTF-8"?>
		<interface>
		  <requires lib="gtk" version="4.0"/>
		  <object class="GtkAdjustment" id="amount"/>
		  <menu id="mainMenu"><section id="section"/></menu>
		  <object class="GtkPopover" id="tip"/>
		  <object class="GtkLabel" id="loose"/>
		  <object class="GtkWindow" id="other"><child><object class="GtkEntry" id="otherEntry"/></child></object>
		  <object class="GtkWindow" id="window">
		    <child><object class="GtkBox" id="box">
		      <child><object class="GtkSpinButton" id="spin"/></child>
		      <child><object class="GtkSpinButton" id="inline"><property name="adjustment"><object class="GtkAdjustment" id="own"/></property></object></child>
		      <child><object class="GtkLabel" id="caption"/></child>
		      <child><object class="GtkCheckButton" id="first"/></child>
		      <child><object class="GtkCheckButton" id="second"><property name="group">first</property></object></child>
		      <child><object class="GtkMenuButton" id="menu"/></child>
		      <child><object class="GtkFrame" id="frame"/></child>
		      <child><object class="GtkLabel"/></child>
		    </object></child>
		  </object>
		</interface>
		""";

	static GtkUiDocumentEditor Load() { var editor = new GtkUiDocumentEditor(); Assert.True(editor.Reset(Document), editor.Error); return editor; }

	[Theory]
	[InlineData("spin", "GtkSpinButton", "adjustment", "amount,own")]
	[InlineData("inline", "GtkSpinButton", "adjustment", "")]          // it holds its own object, which a pick would discard
	[InlineData("second", "GtkCheckButton", "group", "first")]
	[InlineData("menu", "GtkMenuButton", "menu-model", "mainMenu")]    // an interface type, and not the section inside
	[InlineData("menu", "GtkMenuButton", "popover", "tip")]
	[InlineData("caption", "GtkLabel", "mnemonic-widget", "box,spin,inline,first,second,menu,frame,window")]
	[InlineData("frame", "GtkFrame", "child", "tip,loose")]            // only widgets without a parent
	[InlineData("window", "GtkWindow", "transient-for", "other")]
	[InlineData("$box_8", "GtkLabel", "mnemonic-widget", "box,caption,spin,inline,first,second,menu,frame,window")] // no id of its own
	public void OffersTheIdsThatFitTheProperty(string owner, string className, string property, string expected)
	{
		var catalog = GirCatalogTests.LoadedCatalog();
		var offered = Load().ReferenceTargets(catalog).For(owner, catalog.FindProperty(className, property)!);
		Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal), offered.Order(StringComparer.Ordinal));
	}

	[Fact]
	public void KnowsAnObjectHeldInline_AndATemplateAsOwner()
	{
		var catalog = GirCatalogTests.LoadedCatalog();
		var adjustment = catalog.FindProperty("GtkSpinButton", "adjustment")!;
		var targets = Load().ReferenceTargets(catalog);
		Assert.True(targets.HoldsObject("inline", adjustment));
		Assert.False(targets.HoldsObject("spin", adjustment));

		var editor = new GtkUiDocumentEditor();
		Assert.True(editor.Reset("""
			<interface><requires lib="gtk" version="4.0"/>
			  <template class="MyWindow" parent="GtkWindow"><child><object class="GtkButton" id="ok"/></child></template>
			  <object class="GtkLabel" id="loose"/>
			</interface>
			"""), editor.Error);
		Assert.Equal(new[] { "ok" }, editor.ReferenceTargets(catalog).For("MyWindow", catalog.FindProperty("GtkWindow", "default-widget")!));
		Assert.Equal(new[] { "loose" }, editor.ReferenceTargets(catalog).For("MyWindow", catalog.FindProperty("GtkWindow", "titlebar")!));
	}

	[Fact]
	public void Rename_FollowsEveryObjectValuedProperty_ButNoTextInsideAnInlineObject()
	{
		GirCatalogTests.LoadedCatalog();
		Assert.SkipWhen(GtkGirCatalog.Catalog == null, "GTK 4 introspection data is not installed.");
		var editor = Load();
		Assert.True(editor.SetProperty("spin", "adjustment", "amount"));
		Assert.True(editor.Rename("amount", "quantity"), editor.Error);
		Assert.Contains("<property name=\"adjustment\">quantity</property>", editor.Text);
		Assert.True(editor.Rename("first", "primary"), editor.Error);
		Assert.Contains("<property name=\"group\">primary</property>", editor.Text);
		Assert.Contains("<property name=\"adjustment\"><object class=\"GtkAdjustment\" id=\"own\"", editor.Text);
	}
}

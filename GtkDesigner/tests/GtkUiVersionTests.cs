using ICSharpCode.GtkDesigner;
using Xunit;

namespace GtkDesigner.Tests;

public class GtkUiVersionTests
{
	[Theory]
	[InlineData("<interface><requires lib=\"gtk\" version=\"4.0\"/></interface>", true)]
	[InlineData("<interface><object class=\"GtkWindow\"/></interface>", true)]
	[InlineData("<?xml version='1.0'?>\n<!-- <ui/> -->\n<interface><requires lib='libadwaita' version='1.4'/></interface>", true)]
	[InlineData("<interface><object class=\"GtkWindow\"><</interface>", true)]
	[InlineData("<interface><requires lib=\"gtk+\" version=\"3.20\"/></interface>", false)]
	[InlineData("<interface><requires version='3.0' lib='gtk'/></interface>", false)]
	[InlineData("<interface><object class=\"GtkBox\"><child><packing><property name=\"expand\">1</property></packing></child></object></interface>", false)]
	[InlineData("<ui version=\"4.0\"><class>MainWindow</class></ui>", false)]
	[InlineData("", false)]
	public void Gtk4FilesAreTakenWithOrWithoutRequires(string text, bool expected) => Assert.Equal(expected, GtkUiVersion.IsGtk4(text));

	[Theory]
	[InlineData("<interface><requires lib=\"gtk\" version=\"4.0\"/><object class=\"GtkWindow\"/></interface>", false)]
	[InlineData("<interface><requires lib=\"libadwaita\" version=\"1.4\"/></interface>", true)]
	[InlineData("<interface><requires version='1.4' lib='libadwaita'/></interface>", true)]
	[InlineData("<interface><object class=\"AdwHeaderBar\"/></interface>", true)]
	[InlineData("<interface><template class=\"Main\" parent=\"AdwApplicationWindow\"/></interface>", true)]
	[InlineData("<interface><!-- <object class=\"AdwHeaderBar\"/> --><object class=\"GtkWindow\"/></interface>", false)]
	[InlineData("<interface><object class=\"GtkLabel\"><property name=\"label\">libadwaita</property></object></interface>", false)]
	[InlineData("", false)]
	public void LibadwaitaIsFoundByItsDeclarationAndItsClasses(string text, bool expected) => Assert.Equal(expected, GtkUiVersion.UsesLibadwaita(text));
}

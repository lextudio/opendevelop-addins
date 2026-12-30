using ICSharpCode.SharpDevelop.Designer.Presentation;

namespace ICSharpCode.GtkDesigner;

/// <summary>The texts of the add-in in the user's language, from .vsextension/string-resources.json. The files that are also
/// compiled into the design host use the class of the same name there.</summary>
static class GtkText
{
	/// <summary>The environment variable that tells the design host the language of the IDE.</summary>
	public const string LanguageVariable = "OPENDEVELOP_UI_LANGUAGE";

	public static string Get(string key, string english) => DesignerText.Get("GtkDesigner." + key, english);
}

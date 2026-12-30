using ICSharpCode.SharpDevelop.Designer.Presentation;

namespace ICSharpCode.WinUIXamlDesigner;

/// <summary>The texts of the add-in in the user's language, from .vsextension/string-resources.json. Public because the
/// runtime hosts are in an assembly of their own.</summary>
public static class WinUIText
{
	public static string Get(string key, string english) => DesignerText.Get("WinUIXamlDesigner." + key, english);
}

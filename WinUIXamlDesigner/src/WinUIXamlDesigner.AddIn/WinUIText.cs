#if !DESIGNER_STANDALONE_CLIENT
using ICSharpCode.SharpDevelop.Designer.Presentation;
#endif

namespace ICSharpCode.WinUIXamlDesigner;

/// <summary>The texts of the add-in in the user's language, from .vsextension/string-resources.json. Public because the
/// runtime hosts are in an assembly of their own.</summary>
public static class WinUIText
{
#if DESIGNER_STANDALONE_CLIENT
	// The test client runs outside the IDE, which holds the translations.
	public static string Get(string key, string english) => english;
#else
	public static string Get(string key, string english) => DesignerText.Get("WinUIXamlDesigner." + key, english);
#endif
}

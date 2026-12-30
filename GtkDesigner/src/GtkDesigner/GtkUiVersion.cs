using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.GtkDesigner;

/// <summary>
/// Whether a .ui file is a GTK 4 one. GtkBuilder does not ask for &lt;requires&gt;, and none of GTK's own demos has it, so
/// only a file that names another version, or uses &lt;packing&gt; (gone in GTK 4), is left alone. Qt's .ui files have
/// the root &lt;ui&gt;. Reads the tags only, so a file with a mistake in it gets its design tab too.
/// </summary>
public static partial class GtkUiVersion
{
	public static bool IsGtk4(string? text)
	{
		var tags = Ignored().Replace(text ?? "", "");
		var root = FirstTag().Match(tags);
		if (!root.Success || root.Groups[1].Value != "interface" || tags.Contains("<packing>", System.StringComparison.Ordinal))
			return false;
		return Requires().Matches(tags).All(requires => Attribute(requires.Value, "lib") switch {
			"gtk+" => false,
			"gtk" => Attribute(requires.Value, "version").StartsWith('4'),
			_ => true,
		});
	}

	static string Attribute(string tag, string name)
		=> Regex.Match(tag, @"\s" + name + @"\s*=\s*(?:""([^""]*)""|'([^']*)')") is { Success: true } match ? match.Groups[1].Value + match.Groups[2].Value : "";

	[GeneratedRegex(@"<!--.*?-->|<!\[CDATA\[.*?\]\]>|<\?.*?\?>", RegexOptions.Singleline)]
	private static partial Regex Ignored();

	[GeneratedRegex(@"<([A-Za-z_][\w.:-]*)")]
	private static partial Regex FirstTag();

	[GeneratedRegex(@"<requires\b[^>]*>")]
	private static partial Regex Requires();
}

using System.Globalization;

namespace LeXtudio.MewUI.Xaml;

/// <summary>
/// MXAML colour text to and from the CSS text the designer protocol's Color rows carry. MXAML writes "#RRGGBB",
/// "#AARRGGBB" (alpha first) or a MewUI colour name; CSS puts alpha last, so eight digits never cross the boundary: a
/// colour with alpha travels as "rgba(r,g,b,a)".
/// </summary>
public static class MxamlColorText
{
	/// <summary>CSS text for an MXAML colour, or null when it is not one.</summary>
	/// <param name="named">The ARGB value of a MewUI colour name: the runtime's own, since other frameworks know other names.</param>
	public static string? ToCss(string value, Func<string, uint?> named)
	{
		if ((MewUIControlCatalog.ParseHexColor(value) ?? (MewUIControlCatalog.ColorNames.Contains(value) ? named(value) : null)) is not { } argb) return null;
		var alpha = argb >> 24;
		return alpha == 255
			? "#" + (argb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture)
			: string.Create(CultureInfo.InvariantCulture, $"rgba({argb >> 16 & 255},{argb >> 8 & 255},{argb & 255},{Math.Round(alpha / 255.0, 3)})");
	}

	/// <summary>The MXAML form of "rgb(r,g,b)" or "rgba(r,g,b,a)". Any other text is returned as it is: "#RRGGBB" is the
	/// same in both, and "#AARRGGBB" or a name is already MXAML. The document rejects what is not a colour.</summary>
	public static string FromCss(string value)
	{
		var text = (value ?? "").Trim();
		var open = text.IndexOf('(');
		if (open < 0 || !text.EndsWith(')') || text[..open].ToLowerInvariant() is not ("rgb" or "rgba")) return value ?? "";
		var parts = text[(open + 1)..^1].Split(',');
		if (parts.Length is not (3 or 4)) return value!;
		uint argb = 0;
		for (var i = 0; i < 3; i++) {
			if (!byte.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var channel)) return value!;
			argb = argb << 8 | channel;
		}
		var alpha = 1.0;
		if (parts.Length == 4 && (!double.TryParse(parts[3].Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out alpha) || alpha > 1)) return value!;
		var a = (uint)Math.Round(alpha * 255);
		return "#" + (a == 255 ? argb.ToString("X6", CultureInfo.InvariantCulture) : (a << 24 | argb).ToString("X8", CultureInfo.InvariantCulture));
	}
}

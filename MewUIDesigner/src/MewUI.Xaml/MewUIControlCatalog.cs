namespace LeXtudio.MewUI.Xaml;

/// <summary>
/// The verified Aprillz.MewUI 0.22.0 control surface, mirrored as the MXAML property registry.
/// Values here decide how the C# generator emits each attribute (see MxamlPropertyKind) and
/// whether an element accepts children. Properties not listed for a known type round-trip but
/// generate a comment instead of code (compile-safe); unknown TYPES are retained with a
/// Warning diagnostic.
/// </summary>
public static class MewUIControlCatalog
{
	static readonly Dictionary<string, Dictionary<string, MxamlPropertyKind>> propertiesByType = new(StringComparer.Ordinal)
	{
		["Window"] = new(StringComparer.Ordinal)
		{
			["Title"] = MxamlPropertyKind.String,
			["Width"] = MxamlPropertyKind.Double,
			["Height"] = MxamlPropertyKind.Double,
			["MinWidth"] = MxamlPropertyKind.Double,
			["MinHeight"] = MxamlPropertyKind.Double,
			["MaxWidth"] = MxamlPropertyKind.Double,
			["MaxHeight"] = MxamlPropertyKind.Double,
			["Opacity"] = MxamlPropertyKind.Double,
		},
		["StackPanel"] = new(StringComparer.Ordinal)
		{
			["Orientation"] = MxamlPropertyKind.Enum,
			["Spacing"] = MxamlPropertyKind.Double,
		},
		["WrapPanel"] = new(StringComparer.Ordinal)
		{
			["Orientation"] = MxamlPropertyKind.Enum,
			["Spacing"] = MxamlPropertyKind.Double,
			["ItemWidth"] = MxamlPropertyKind.Double,
			["ItemHeight"] = MxamlPropertyKind.Double,
		},
		["Grid"] = new(StringComparer.Ordinal)
		{
			["Rows"] = MxamlPropertyKind.GridLengths,
			["Columns"] = MxamlPropertyKind.GridLengths,
			["Spacing"] = MxamlPropertyKind.Double,
			["ShowGridLine"] = MxamlPropertyKind.Boolean,
			["AutoIndexing"] = MxamlPropertyKind.Boolean,
			["ShareStarSize"] = MxamlPropertyKind.Boolean,
		},
		["DockPanel"] = new(StringComparer.Ordinal)
		{
			["LastChildFill"] = MxamlPropertyKind.Boolean,
			["Spacing"] = MxamlPropertyKind.Double,
		},
		["Label"] = new(StringComparer.Ordinal)
		{
			["Text"] = MxamlPropertyKind.String,
			["TextAlignment"] = MxamlPropertyKind.Enum,
			["VerticalTextAlignment"] = MxamlPropertyKind.Enum,
			["TextWrapping"] = MxamlPropertyKind.Enum,
			["TextTrimming"] = MxamlPropertyKind.Enum,
		},
		["Button"] = new(StringComparer.Ordinal) { ["Content"] = MxamlPropertyKind.ContentText },
		["TextBox"] = new(StringComparer.Ordinal)
		{
			["Text"] = MxamlPropertyKind.String,
			["Placeholder"] = MxamlPropertyKind.String,
			["IsReadOnly"] = MxamlPropertyKind.Boolean,
			["MaxLength"] = MxamlPropertyKind.Int32,
		},
		// 0.22: CheckBox/RadioButton are content controls; "Text" (the attribute existing documents
		// use) and "Content" both mean the caption.
		["CheckBox"] = new(StringComparer.Ordinal)
		{
			["Text"] = MxamlPropertyKind.ContentText,
			["Content"] = MxamlPropertyKind.ContentText,
			["IsThreeState"] = MxamlPropertyKind.Boolean,
			["IsChecked"] = MxamlPropertyKind.Boolean,
		},
		["RadioButton"] = new(StringComparer.Ordinal)
		{
			["Text"] = MxamlPropertyKind.ContentText,
			["Content"] = MxamlPropertyKind.ContentText,
			["GroupName"] = MxamlPropertyKind.String,
			["IsChecked"] = MxamlPropertyKind.Boolean,
		},
		["ComboBox"] = new(StringComparer.Ordinal)
		{
			["SelectedIndex"] = MxamlPropertyKind.Int32,
			["Placeholder"] = MxamlPropertyKind.String,
			["ZebraStriping"] = MxamlPropertyKind.Boolean,
			["ChangeOnWheel"] = MxamlPropertyKind.Boolean,
		},
		// Writable public properties of Aprillz.MewUI 0.23.0 (the version the designer host and the
		// fixture use), checked by reflection.
		["ListBox"] = new(StringComparer.Ordinal)
		{
			["SelectedIndex"] = MxamlPropertyKind.Int32,
			["ZebraStriping"] = MxamlPropertyKind.Boolean,
		},
		// Not a FrameworkElement (a plain MewObject): its own properties only.
		["TabItem"] = new(StringComparer.Ordinal) { ["IsEnabled"] = MxamlPropertyKind.Boolean, ["HeaderText"] = MxamlPropertyKind.String },
		["Slider"] = new(StringComparer.Ordinal)
		{
			["Orientation"] = MxamlPropertyKind.Enum,
			["Minimum"] = MxamlPropertyKind.Double,
			["Maximum"] = MxamlPropertyKind.Double,
			["Value"] = MxamlPropertyKind.Double,
			["SmallChange"] = MxamlPropertyKind.Double,
			["LargeChange"] = MxamlPropertyKind.Double,
			["ChangeOnWheel"] = MxamlPropertyKind.Boolean,
		},
		["ProgressBar"] = new(StringComparer.Ordinal)
		{
			["Minimum"] = MxamlPropertyKind.Double,
			["Maximum"] = MxamlPropertyKind.Double,
			["Value"] = MxamlPropertyKind.Double,
			["IsIndeterminate"] = MxamlPropertyKind.Boolean,
		},
		["NumericUpDown"] = new(StringComparer.Ordinal)
		{
			["Minimum"] = MxamlPropertyKind.Double,
			["Maximum"] = MxamlPropertyKind.Double,
			["Value"] = MxamlPropertyKind.Double,
			["Step"] = MxamlPropertyKind.Double,
			["Format"] = MxamlPropertyKind.String,
			["IsInteger"] = MxamlPropertyKind.Boolean,
			["ChangeOnWheel"] = MxamlPropertyKind.Boolean,
		},
		// No Password: it would put a password into the source.
		["PasswordBox"] = new(StringComparer.Ordinal)
		{
			["Placeholder"] = MxamlPropertyKind.String,
			["IsReadOnly"] = MxamlPropertyKind.Boolean,
			["MaxLength"] = MxamlPropertyKind.Int32,
		},
		["MultiLineTextBox"] = new(StringComparer.Ordinal)
		{
			["Text"] = MxamlPropertyKind.String,
			["Placeholder"] = MxamlPropertyKind.String,
			["IsReadOnly"] = MxamlPropertyKind.Boolean,
			["MaxLength"] = MxamlPropertyKind.Int32,
			["Wrap"] = MxamlPropertyKind.Boolean,
			["AcceptTab"] = MxamlPropertyKind.Boolean,
			["TabSize"] = MxamlPropertyKind.Int32,
		},
		["ToggleSwitch"] = new(StringComparer.Ordinal)
		{
			["Content"] = MxamlPropertyKind.ContentText,
			["IsChecked"] = MxamlPropertyKind.Boolean,
		},
		["Expander"] = new(StringComparer.Ordinal)
		{
			["Header"] = MxamlPropertyKind.HeaderText,
			["IsExpanded"] = MxamlPropertyKind.Boolean,
		},
		["GroupBox"] = new(StringComparer.Ordinal) { ["Header"] = MxamlPropertyKind.HeaderText },
		["DatePicker"] = new(StringComparer.Ordinal)
		{
			["FirstDayOfWeek"] = MxamlPropertyKind.Enum,
			["Placeholder"] = MxamlPropertyKind.String,
			["DateFormat"] = MxamlPropertyKind.String,
		},
		["Calendar"] = new(StringComparer.Ordinal) { ["FirstDayOfWeek"] = MxamlPropertyKind.Enum, ["IsTodayHighlighted"] = MxamlPropertyKind.Boolean },
		["ProgressRing"] = new(StringComparer.Ordinal)
		{
			["Minimum"] = MxamlPropertyKind.Double,
			["Maximum"] = MxamlPropertyKind.Double,
			["Value"] = MxamlPropertyKind.Double,
			["IsIndeterminate"] = MxamlPropertyKind.Boolean,
		},
		["TextBlock"] = new(StringComparer.Ordinal)
		{
			["Text"] = MxamlPropertyKind.String,
			["TextAlignment"] = MxamlPropertyKind.Enum,
			["VerticalTextAlignment"] = MxamlPropertyKind.Enum,
			["TextWrapping"] = MxamlPropertyKind.Enum,
			["TextTrimming"] = MxamlPropertyKind.Enum,
		},
		["Separator"] = new(StringComparer.Ordinal) { ["Orientation"] = MxamlPropertyKind.Enum },
		["Image"] = new(StringComparer.Ordinal) { ["StretchMode"] = MxamlPropertyKind.Enum },
		["TabControl"] = new(StringComparer.Ordinal) { ["TabPlacement"] = MxamlPropertyKind.Enum },
		["ScrollViewer"] = new(StringComparer.Ordinal)
		{
			["VerticalScroll"] = MxamlPropertyKind.Enum,
			["HorizontalScroll"] = MxamlPropertyKind.Enum,
			["AutoHideScrollBars"] = MxamlPropertyKind.Boolean,
		},
	};

	/// <summary>Catalogued types that take none of <see cref="commonProperties"/>: Window keeps its own
	/// list (it IS a FrameworkElement, but sizes through WindowSize); TabItem is a plain MewObject.</summary>
	static readonly HashSet<string> excludedFromCommon = new(StringComparer.Ordinal) { "Window", "TabItem" };

	/// <summary>FrameworkElement/UIElement properties every catalogued control inherits in 0.22.0.
	/// Margin/Padding (Thickness) and colours are not scalar kinds yet.</summary>
	static readonly Dictionary<string, MxamlPropertyKind> commonProperties = new(StringComparer.Ordinal)
	{
		["MinWidth"] = MxamlPropertyKind.Double,
		["MinHeight"] = MxamlPropertyKind.Double,
		["MaxWidth"] = MxamlPropertyKind.Double,
		["MaxHeight"] = MxamlPropertyKind.Double,
		["Opacity"] = MxamlPropertyKind.Double,
		["IsEnabled"] = MxamlPropertyKind.Boolean,
		["IsVisible"] = MxamlPropertyKind.Boolean,
		["IsHitTestVisible"] = MxamlPropertyKind.Boolean,
		["HorizontalAlignment"] = MxamlPropertyKind.Enum,
		["VerticalAlignment"] = MxamlPropertyKind.Enum,
	};

	static readonly HashSet<string> panelTypes = new(StringComparer.Ordinal)
	{
		"StackPanel", "DockPanel", "WrapPanel", "Grid", "Canvas",
	};
	static readonly HashSet<string> contentTypes = new(StringComparer.Ordinal)
	{
		"Window", "GroupBox", "TabControl", "TabItem", "ContentControl", "ScrollViewer",
		// 0.22: content controls whose Content is an Element (a caption attribute sets it too).
		"Button", "CheckBox", "RadioButton", "ToggleSwitch", "Expander",
	};
	static readonly HashSet<string> borderTypes = new(StringComparer.Ordinal) { "Border" };
	static readonly HashSet<string> containerTypes =
		panelTypes.Concat(contentTypes).Concat(borderTypes).ToHashSet(StringComparer.Ordinal);

	static readonly HashSet<string> types = new(StringComparer.Ordinal)
	{
		// containers (below) plus leaf controls
		"Label", "TextBlock", "TextBox", "PasswordBox", "MultiLineTextBox", "NumericUpDown", "DatePicker", "Calendar",
		"Slider", "ProgressBar", "ProgressRing",
		"Image", "ComboBox", "ListBox", "Separator",
	};
	static HashSet<string> allTypes => new(types.Concat(containerTypes), StringComparer.Ordinal);

	public static IReadOnlyCollection<string> Types => allTypes;

	public static bool IsKnownType(string type) => allTypes.Contains(type);
	public static bool IsContainer(string type) => containerTypes.Contains(type);
	/// <summary>"Children()" extension target (real Panel subclass).</summary>
	public static bool IsPanel(string type) => panelTypes.Contains(type);
	/// <summary>Single-child Content assignment (ContentControl family).</summary>
	public static bool IsContentHost(string type) => contentTypes.Contains(type) || type == "Border";
	/// <summary>A single-child host (Content or Child): a second child would have no source form.</summary>
	public static bool IsSingleChildHost(string type) => IsContainer(type) && !IsPanel(type);
	/// <summary>How a parent accepts children: Children / Content / Child.</summary>
	public static string ContainmentMode(string parentType)
	{
		if (panelTypes.Contains(parentType)) return "Children";
		if (contentTypes.Contains(parentType)) return "Content";
		if (borderTypes.Contains(parentType)) return "Child";
		return "";
	}
	/// <summary>Whether the attribute binds an event of the control. On a control outside the catalogue any event name does.</summary>
	public static bool IsEvent(string type, string name)
		=> IsKnownType(type) ? MewUIEventCatalog.ParameterList(type, name) != null : MewUIEventCatalog.IsAnyEvent(name);
	static readonly HashSet<string> stringItemTypes = new(StringComparer.Ordinal) { "ComboBox", "ListBox" };
	/// <summary>Types that take a plain string list as <c>&lt;Item&gt;</c> children, generated as the
	/// runtime's <c>.Items(params string[])</c> extension.</summary>
	public static bool HasStringItems(string type) => stringItemTypes.Contains(type);

	/// <summary>Registry kind for a property on a type. Unlisted combinations return
	/// <see cref="MxamlPropertyKind.Unsupported"/>: the generator emits a comment instead of
	/// guessing a literal kind (the M-2 failure mode), keeping generated code compilable while
	/// surfacing an actionable diagnostic.</summary>
	public static MxamlPropertyKind KindOf(string type, string property)
		// Attached placement belongs to a parent's layout; the root Window has no parent.
		=> type == "Window" && AttachedOwner(property) != null
			? MxamlPropertyKind.Unsupported
			: property is "Grid.Row" or "Grid.Column" or "Grid.RowSpan" or "Grid.ColumnSpan"
			? MxamlPropertyKind.Int32
			: property is "DockPanel.Dock"
			? MxamlPropertyKind.Enum
			: property is "Canvas.Left" or "Canvas.Top" or "Canvas.Right" or "Canvas.Bottom"
			|| property is "Width" or "Height" && (type == "Window" || IsKnownType(type) && !excludedFromCommon.Contains(type))
			? MxamlPropertyKind.Double
			: propertiesByType.TryGetValue(type, out var props) && props.TryGetValue(property, out var kind)
			? kind
			: VisualKind(type, property) is { } visual
			? visual
			: !excludedFromCommon.Contains(type) && IsKnownType(type) && commonProperties.TryGetValue(property, out var common)
			? common
			: MxamlPropertyKind.Unsupported;

	/// <summary>Margin on every FrameworkElement; Padding on everything but Image and Separator; the
	/// Control-level visuals on every control except the panels, Image and Separator; of these a TextBlock has only the
	/// Foreground. The font on everything that draws text, or holds what does.</summary>
	static MxamlPropertyKind? VisualKind(string type, string property)
	{
		var isControl = type == "Window" || IsKnownType(type) && !excludedFromCommon.Contains(type);
		if (!isControl) return null;
		var bare = type is "Image" or "Separator" or "TextBlock";
		var hasFont = type is not ("Image" or "Separator") && !panelTypes.Contains(type);
		return property switch {
			"Margin" when type != "Window" => MxamlPropertyKind.Thickness,
			"Padding" when !bare => MxamlPropertyKind.Thickness,
			"Foreground" when type == "TextBlock" => MxamlPropertyKind.Color,
			"FontFamily" when hasFont => MxamlPropertyKind.String,
			"FontSize" when hasFont => MxamlPropertyKind.Double,
			"FontWeight" or "FontStyle" when hasFont => MxamlPropertyKind.Enum,
			"Background" or "Foreground" or "BorderBrush" when !bare && !panelTypes.Contains(type) => MxamlPropertyKind.Color,
			"CornerRadius" or "BorderThickness" when !bare && !panelTypes.Contains(type) => MxamlPropertyKind.Double,
			_ => null
		};
	}

	/// <summary>The named colours of Aprillz.MewUI 0.22.0's <c>Color</c> (static properties, by
	/// reflection); any other name has no source form.</summary>
	public static readonly IReadOnlySet<string> ColorNames = new HashSet<string>(StringComparer.Ordinal) {
		"Transparent", "Black", "Blue", "Cyan", "DarkGray", "Fuchsia", "Gray", "Green", "LightGray", "Magenta", "Maroon", "Orange", "Purple", "Red", "White", "Yellow", "AliceBlue", "AntiqueWhite", "Aqua", "Aquamarine", "Azure", "Beige", "Bisque", "BlanchedAlmond", "BlueViolet", "Brown", "BurlyWood", "CadetBlue", "Chartreuse", "Chocolate", "Coral", "CornflowerBlue", "Cornsilk", "Crimson", "DarkBlue", "DarkCyan", "DarkGoldenrod", "DarkGreen", "DarkKhaki", "DarkMagenta", "DarkOliveGreen", "DarkOrange", "DarkOrchid", "DarkRed", "DarkSalmon", "DarkSeaGreen", "DarkSlateBlue", "DarkSlateGray", "DarkTurquoise", "DarkViolet", "DeepPink", "DeepSkyBlue", "DimGray", "DodgerBlue", "Firebrick", "FloralWhite", "ForestGreen", "Gainsboro", "GhostWhite", "Gold", "Goldenrod", "GreenYellow", "Honeydew", "HotPink", "IndianRed", "Indigo", "Ivory", "Khaki", "Lavender", "LavenderBlush", "LawnGreen", "LemonChiffon", "LightBlue", "LightCoral", "LightCyan", "LightGoldenrodYellow", "LightGreen", "LightPink", "LightSalmon", "LightSeaGreen", "LightSkyBlue", "LightSlateGray", "LightSteelBlue", "LightYellow", "Lime", "LimeGreen", "Linen", "MediumAquamarine", "MediumBlue", "MediumOrchid", "MediumPurple", "MediumSeaGreen", "MediumSlateBlue", "MediumSpringGreen", "MediumTurquoise", "MediumVioletRed", "MidnightBlue", "MintCream", "MistyRose", "Moccasin", "NavajoWhite", "Navy", "OldLace", "Olive", "OliveDrab", "OrangeRed", "Orchid", "PaleGoldenrod", "PaleGreen", "PaleTurquoise", "PaleVioletRed", "PapayaWhip", "PeachPuff", "Peru", "Pink", "Plum", "PowderBlue", "RebeccaPurple", "RosyBrown", "RoyalBlue", "SaddleBrown", "Salmon", "SandyBrown", "SeaGreen", "SeaShell", "Sienna", "Silver", "SkyBlue", "SlateBlue", "SlateGray", "Snow", "SpringGreen", "SteelBlue", "Tan", "Teal", "Thistle", "Tomato", "Turquoise", "Violet", "Wheat", "WhiteSmoke", "YellowGreen", "Grey", "DarkGrey", "LightGrey" };

	/// <summary>The four Thickness components for "4", "4,8" (horizontal, vertical) or "1,2,3,4", or null.</summary>
	public static double[]? ParseThickness(string value)
	{
		var parts = (value ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
		if (parts.Length is not (1 or 2 or 4)) return null;
		var numbers = new double[parts.Length];
		for (var i = 0; i < parts.Length; i++)
			if (!double.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out numbers[i]))
				return null;
		return numbers;
	}

	/// <summary>A colour value's ARGB for "#RRGGBB"/"#AARRGGBB", or null (a name is checked separately).</summary>
	public static uint? ParseHexColor(string value)
	{
		if (value is not { Length: 7 or 9 } || value[0] != '#'
			|| !uint.TryParse(value.AsSpan(1), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var argb))
			return null;
		return value.Length == 7 ? 0xFF000000u | argb : argb;
	}

	/// <summary>One parsed Grid track: "Auto", "*" or "n*" (stars), or pixels.</summary>
	public readonly record struct GridTrack(string Kind, double Value);

	/// <summary>"Auto,*,2*,100" (comma or space separated) as tracks, or null when any token is not
	/// Auto, *, a positive n* or a non-negative pixel number.</summary>
	public static IReadOnlyList<GridTrack>? ParseGridLengths(string value)
	{
		var tokens = (value ?? "").Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
		if (tokens.Length == 0) return null;
		var tracks = new List<GridTrack>();
		foreach (var token in tokens) {
			if (string.Equals(token, "Auto", StringComparison.OrdinalIgnoreCase)) tracks.Add(new("Auto", 0));
			else if (token == "*") tracks.Add(new("Star", 1));
			else if (token.EndsWith('*') && double.TryParse(token[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var stars) && stars > 0)
				tracks.Add(new("Star", stars));
			else if (double.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pixels) && pixels >= 0)
				tracks.Add(new("Pixel", pixels));
			else return null;
		}
		return tracks;
	}

	/// <summary>The owner of an attached property ("Grid" for "Grid.Row"), or null.</summary>
	public static string? AttachedOwner(string property) => property.IndexOf('.') is > 0 and var dot ? property[..dot] : null;

	public static bool IsValidColor(string value) => ParseHexColor(value) != null || ColorNames.Contains(value ?? "");

	public static bool IsSupported(string type, string property)
		=> KindOf(type, property) != MxamlPropertyKind.Unsupported;

	static readonly string[] visualProperties = { "Margin", "Padding", "Background", "Foreground", "BorderBrush", "BorderThickness", "CornerRadius", "FontFamily", "FontSize", "FontWeight", "FontStyle" };
	static readonly Dictionary<string, string[]> attachedProperties = new(StringComparer.Ordinal)
	{
		["Grid"] = new[] { "Grid.Row", "Grid.Column", "Grid.RowSpan", "Grid.ColumnSpan" },
		["DockPanel"] = new[] { "DockPanel.Dock" },
		["Canvas"] = new[] { "Canvas.Left", "Canvas.Top", "Canvas.Right", "Canvas.Bottom" },
	};

	/// <summary>Every property an element of <paramref name="type"/> can be given: its own, the inherited ones, and the
	/// placement its parent's layout reads.</summary>
	public static IReadOnlyList<string> PropertiesOf(string type, string? parentType)
		=> (propertiesByType.TryGetValue(type, out var own) ? own.Keys : Enumerable.Empty<string>())
			.Concat(new[] { "Width", "Height" }).Concat(commonProperties.Keys).Concat(visualProperties)
			.Concat(parentType != null && attachedProperties.TryGetValue(parentType, out var attached) ? attached : Array.Empty<string>())
			.Distinct(StringComparer.Ordinal).Where(name => IsSupported(type, name)).ToArray();

	/// <summary>The value a property has while the source does not set it (0.23.0, by reflection on new controls), or null
	/// when that is no fixed value: an automatic size or position, or a visual the theme decides.</summary>
	public static string? DefaultOf(string type, string property) => property switch {
		"Orientation" => type == "StackPanel" ? "Vertical" : "Horizontal",
		"TextAlignment" => "Left",
		"VerticalTextAlignment" => "Center",
		"TextWrapping" => "NoWrap",
		"TextTrimming" => "None",
		"FontWeight" or "FontStyle" => "Normal",
		"StretchMode" => "Uniform",
		"TabPlacement" => "Top",
		"VerticalScroll" => "Auto",
		"HorizontalScroll" => "Disabled",
		"FirstDayOfWeek" => "Sunday",
		"HorizontalAlignment" when type == "ToggleSwitch" => "Left",
		"HorizontalAlignment" or "VerticalAlignment" => "Stretch",
		"DockPanel.Dock" => "Left",
		"IsEnabled" or "IsVisible" or "IsHitTestVisible" or "AutoIndexing" or "LastChildFill" or "ChangeOnWheel" or "ZebraStriping" or "Wrap" or "IsExpanded" or "IsTodayHighlighted" => "true",
		"IsChecked" or "IsThreeState" or "ShareStarSize" or "ShowGridLine" or "IsIndeterminate" or "IsInteger" or "IsReadOnly" or "AcceptTab" or "AutoHideScrollBars" => "false",
		"Format" => "0.##",
		"DateFormat" => "yyyy-MM-dd",
		"TabSize" => "4",
		"Opacity" or "SmallChange" or "Step" or "Grid.RowSpan" or "Grid.ColumnSpan" => "1",
		"LargeChange" => "10",
		"Maximum" => "100",
		"SelectedIndex" => "-1",
		"MinWidth" or "MinHeight" or "Minimum" or "Value" or "MaxLength" or "Spacing" or "Grid.Row" or "Grid.Column" => "0",
		_ => null
	};

	/// <summary>Finite source tokens for a catalogued enum. This is deliberately source-facing:
	/// MXAML emits <c>EnumType.Value</c>, so the designer must not expose CLR display names or
	/// fabricate a value it cannot round-trip.</summary>
	public static IReadOnlyList<string> EnumValuesOf(string type, string property)
		=> KindOf(type, property) != MxamlPropertyKind.Enum ? Array.Empty<string>()
			: property switch {
				"Orientation" => new[] { "Horizontal", "Vertical" },
				"DockPanel.Dock" => new[] { "Left", "Top", "Right", "Bottom" },
				"HorizontalAlignment" => new[] { "Left", "Center", "Right", "Stretch" },
				"VerticalAlignment" => new[] { "Top", "Center", "Bottom", "Stretch" },
				"TextAlignment" => new[] { "Left", "Center", "Right" },
				"VerticalTextAlignment" => new[] { "Top", "Center", "Bottom" },
				"TextWrapping" => new[] { "NoWrap", "Wrap", "WrapWithOverflow" },
				"TextTrimming" => new[] { "None", "CharacterEllipsis" },
				"FontWeight" => new[] { "Thin", "ExtraLight", "Light", "Normal", "Medium", "SemiBold", "Bold", "ExtraBold", "Black" },
				"FontStyle" => new[] { "Normal", "Italic" },
				"StretchMode" => new[] { "None", "Fill", "Uniform", "UniformToFill" },
				"TabPlacement" => new[] { "Top", "Bottom", "Left", "Right" },
				"VerticalScroll" or "HorizontalScroll" => new[] { "Disabled", "Auto", "Visible", "Hidden" },
				"FirstDayOfWeek" => new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday" },
				_ => Array.Empty<string>()
			};

	/// <summary>The enum type of an Enum property in generated code; most properties are named after theirs.</summary>
	public static string EnumTypeOf(string property) => property switch {
		"VerticalTextAlignment" => "TextAlignment",
		"StretchMode" => "Stretch",
		"VerticalScroll" or "HorizontalScroll" => "ScrollMode",
		"FirstDayOfWeek" => "System.DayOfWeek",
		_ => property
	};
}

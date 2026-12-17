#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

using ICSharpCode.SharpDevelop.Designer.Surface;

namespace ICSharpCode.MewUIDesigner;

/// <summary>
/// The MewUI designer's code behind, for the generic design view: the host writes the event attribute into the .mxaml;
/// this creates (or finds) the handler in <c>X.mxaml.cs</c> and opens it, as double-clicking an event does in the WPF
/// designer. The attribute the handler was bound through names the control and the event, which set its signature.
/// </summary>
public sealed class MewUICodeBehindProvider : DesignerCodeBehindProvider
{
	/// <summary>The events MXAML binds by attribute (the host's MewUIControlCatalog.Events).</summary>
	static readonly System.Collections.Generic.HashSet<string> Events = new(StringComparer.OrdinalIgnoreCase) {
		"Click", "CheckedChanged", "SelectionChanged", "ItemActivated", "Loaded", "Closed", "Activated", "Deactivated",
	};

	/// <summary>Whether the last bound event's handler was created or opened (for the od.mewui-designer.* actions).</summary>
	public static bool LastHandlerNavigated { get; private set; }

	public override void DocumentChanged(DesignerCodeBehindContext context, DesignerCodeBehindChange change)
	{
		if (change != DesignerCodeBehindChange.EventBound || string.IsNullOrEmpty(context.BoundHandler))
			return;
		LastHandlerNavigated = false;
		var handler = context.BoundHandler!;
		if (FindBinding(context.Text, handler) is not { } binding)
			return;
		if (LastHandlerNavigated = MewUICodeBehindHandlers.EnsureAndNavigate(context.FileName, context.Text, binding.ControlType, binding.EventName, handler))
			return;
		if (File.Exists(context.FileName + ".cs") && MewUICodeBehindHandlers.ParameterList(binding.ControlType, binding.EventName) == null)
			context.Report($"No method was generated for {handler}: the signature of {binding.ControlType}.{binding.EventName} is not known.");
	}

	/// <summary>The element type and event attribute that name <paramref name="handler"/> in the MXAML text.</summary>
	static (string ControlType, string EventName)? FindBinding(string text, string handler)
	{
		XDocument document;
		try {
			document = XDocument.Parse(text);
		} catch (XmlException) {
			return null;
		}
		return document.Root?.DescendantsAndSelf()
			.SelectMany(element => element.Attributes().Select(attribute => (Element: element, Attribute: attribute)))
			.Where(pair => pair.Attribute.Value == handler && Events.Contains(pair.Attribute.Name.LocalName))
			.Select(pair => ((string ControlType, string EventName)?)(pair.Element.Name.LocalName, pair.Attribute.Name.LocalName))
			.FirstOrDefault();
	}
}

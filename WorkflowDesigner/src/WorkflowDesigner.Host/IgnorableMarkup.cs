using System.Xaml;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.WorkflowDesigner.Host;

/// <summary>Keeps what Visual Studio's designer writes into a workflow for itself: annotations and the layout of the
/// activities. Its namespaces are marked as ones that a reader may ignore, and the XAML reader here, which does not know
/// them, does so: with the next save they would be gone. This class takes them out before the engine reads the text. An
/// activity carries its own part in an attached property, so that the part follows it through edits, undo and copying.</summary>
public sealed class IgnorableMarkup
{
	static readonly XNamespace compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";
	static readonly XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
	static readonly XNamespace own = $"clr-namespace:{typeof(IgnorableMarkup).Namespace};assembly={typeof(IgnorableMarkup).Assembly.GetName().Name}";
	/// <summary>The engine reads and writes these itself.</summary>
	const string debugger = "http://schemas.microsoft.com/netfx/2010/xaml/activities/debugger";
	const string keptName = nameof(IgnorableMarkup) + ".Kept";
	static readonly AttachableMemberIdentifier keptMember = new(typeof(IgnorableMarkup), "Kept");

	public static string? GetKept(object target) => AttachablePropertyServices.TryGetProperty(target, keptMember, out string value) ? value : null;
	public static void SetKept(object target, string? value) => AttachablePropertyServices.SetProperty(target, keptMember, value);

	/// <summary>The namespaces that the file declares as ignorable, by prefix.</summary>
	readonly List<(string Prefix, string Namespace)> ignorable = new();
	string compatibilityPrefix = "mc";
	XElement? keptOfRoot;
	/// <summary>The arguments of the workflow, by name. They are no objects that could carry their part.</summary>
	readonly Dictionary<string, XElement> keptOfArguments = new(StringComparer.Ordinal);
	/// <summary>Ids are unique in one text only; the clipboard can hold activities of another one.</summary>
	readonly string source = Guid.NewGuid().ToString("N");

	internal static readonly IgnorableMarkup None = new();

	IgnorableMarkup() { }

	/// <param name="text">The text without the ignorable parts, for the engine.</param>
	public static IgnorableMarkup TakeOut(ref string text)
	{
		var result = new IgnorableMarkup();
		XDocument document;
		try { document = XDocument.Parse(text, LoadOptions.PreserveWhitespace); }
		catch (XmlException) { return result; } // the engine reports it
		var root = document.Root!;
		foreach (var prefix in ((string?)root.Attribute(compatibility + "Ignorable") ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
			if (root.GetNamespaceOfPrefix(prefix) is { } ns) result.ignorable.Add((prefix, ns.NamespaceName));
		var namespaces = result.ignorable.Select(item => item.Namespace).Where(ns => ns != debugger).ToHashSet(StringComparer.Ordinal);
		if (namespaces.Count == 0) return result;
		result.compatibilityPrefix = root.GetPrefixOfNamespace(compatibility) ?? "mc";

		result.keptOfRoot = Take(root, namespaces);
		foreach (var argument in Arguments(root))
			if (Take(argument, namespaces) is { } kept) result.keptOfArguments[(string?)argument.Attribute("Name") ?? ""] = kept;
		foreach (var element in root.Descendants().Where(IsObject).ToList())
			if (Take(element, namespaces) is { } kept) {
				kept.SetAttributeValue("Source", result.source);
				element.SetAttributeValue(own + keptName, kept.ToString(SaveOptions.DisableFormatting));
			}
		text = document.ToString(SaveOptions.DisableFormatting);
		return result;
	}

	/// <summary>An argument is written as plain text where it can be, and the writer then fails on an attached property.</summary>
	static bool IsObject(XElement element) => !element.Name.LocalName.Contains('.') && element.Name.Namespace != xaml
		&& element.Name.LocalName is not ("InArgument" or "OutArgument" or "InOutArgument");

	static List<XElement> Arguments(XElement root) => root.Elements(xaml + "Members").Elements(xaml + "Property").ToList();

	static XElement? Take(XElement element, HashSet<string> namespaces)
	{
		var attributes = element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration && namespaces.Contains(attribute.Name.NamespaceName)).ToList();
		var children = element.Elements().Where(child => namespaces.Contains(child.Name.NamespaceName)).ToList();
		if (attributes.Count == 0 && children.Count == 0) return null;
		var kept = new XElement("Kept");
		// Values can name types with a prefix, such as x:TypeArguments="x:String".
		if (children.Count > 0)
			foreach (var declaration in element.AncestorsAndSelf().SelectMany(item => item.Attributes()).Where(attribute => attribute.IsNamespaceDeclaration && attribute.Name.Namespace == XNamespace.Xmlns))
				if (kept.Attribute(declaration.Name) == null) kept.Add(new XAttribute(declaration));
		kept.Add(attributes.Select(attribute => new XAttribute(attribute)));
		kept.Add(children.Select(child => new XElement(child)));
		foreach (var attribute in attributes) attribute.Remove();
		foreach (var child in children) RemoveWithIndent(child);
		return kept;
	}

	static void RemoveWithIndent(XElement element)
	{
		if (element.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value)) text.Remove();
		element.Remove();
	}

	/// <summary>Puts the parts back into the text that the engine has written.</summary>
	public string PutBack(string text)
	{
		if (ignorable.Count == 0 && !text.Contains(keptName, StringComparison.Ordinal)) return text;
		var document = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
		var root = document.Root!;
		var prefixes = ignorable.Select(item => Declare(root, item.Prefix, item.Namespace)).Distinct().ToList();
		if (ignorable.Count > 0) Declare(root, compatibilityPrefix, compatibility.NamespaceName);

		var ids = new HashSet<string>(StringComparer.Ordinal);
		Add(root, keptOfRoot, ids);
		foreach (var argument in Arguments(root))
			Add(argument, keptOfArguments.GetValueOrDefault((string?)argument.Attribute("Name") ?? ""), ids);
		foreach (var element in root.Descendants().ToList()) {
			// The writer takes the long form for some values.
			var longForm = element.Element(own + keptName);
			var kept = (string?)element.Attribute(own + keptName) ?? longForm?.Value;
			if (kept == null) continue;
			element.Attribute(own + keptName)?.Remove();
			if (longForm != null) RemoveWithIndent(longForm);
			var part = XElement.Parse(kept, LoadOptions.PreserveWhitespace);
			Add(element, part, (string?)part.Attribute("Source") == source ? ids : null);
		}
		foreach (var data in root.Descendants().Where(element => element.Name.LocalName == "ViewStateData").ToList())
			if ((string?)data.Attribute("Id") is { } id && !ids.Contains(id)) RemoveWithIndent(data); // of a deleted activity
		root.DescendantsAndSelf().Attributes().Where(attribute => attribute.IsNamespaceDeclaration && attribute.Value == own.NamespaceName).Remove();

		if (prefixes.Count > 0) root.SetAttributeValue(compatibility + "Ignorable", string.Join(" ", prefixes));
		return document.ToString(SaveOptions.DisableFormatting);
	}

	/// <returns>The prefix of the namespace, another one than asked for where that is taken.</returns>
	static string Declare(XElement root, string prefix, string ns)
	{
		var free = prefix;
		for (var number = 1; root.GetNamespaceOfPrefix(free) is { } present; free = prefix + number++)
			if (present.NamespaceName == ns) return free;
		root.Add(new XAttribute(XNamespace.Xmlns + free, ns));
		return free;
	}

	/// <param name="ids">The ids in use, or null for a part of another text, whose ids mean nothing here.</param>
	void Add(XElement element, XElement? kept, HashSet<string>? ids)
	{
		if (kept == null) return;
		// A reader fails on a namespace that it neither knows nor may ignore.
		bool IsKnown(XName name) => ignorable.Any(item => item.Namespace == name.NamespaceName);
		// A copied activity has the id of the first one, which keeps it.
		bool IsForeignId(XName name, string value) => name.LocalName == "WorkflowViewState.IdRef" && ids?.Add(value.Trim()) != true;

		foreach (var attribute in kept.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration && IsKnown(attribute.Name)))
			if (!IsForeignId(attribute.Name, attribute.Value)) element.SetAttributeValue(attribute.Name, attribute.Value);
		foreach (var child in kept.Elements().Where(child => IsKnown(child.Name)).Select(item => new XElement(item))) {
			if (IsForeignId(child.Name, child.Value)) continue;
			foreach (var declaration in kept.Attributes().Where(attribute => attribute.IsNamespaceDeclaration))
				if (child.Attribute(declaration.Name) == null && Uses(child, declaration) && Declare(element.Document!.Root!, declaration.Name.LocalName, declaration.Value) != declaration.Name.LocalName)
					child.Add(new XAttribute(declaration));
			var indent = "\n" + string.Concat(Enumerable.Repeat("  ", element.Ancestors().Count()));
			if (element.LastNode is XText last && string.IsNullOrWhiteSpace(last.Value)) last.Remove();
			element.Add(indent + "  ", child, indent);
		}
	}

	static bool Uses(XElement element, XAttribute declaration) =>
		element.DescendantsAndSelf().Any(item => item.Name.NamespaceName == declaration.Value
			|| item.Attributes().Any(attribute => attribute.Name.NamespaceName == declaration.Value || attribute.Value.Contains(declaration.Name.LocalName + ":", StringComparison.Ordinal)));
}

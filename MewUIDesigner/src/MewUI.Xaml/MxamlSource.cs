using System.Text;
using System.Xml.Linq;

namespace LeXtudio.MewUI.Xaml;

/// <summary>
/// What an element was read from. The writer repeats it for everything a change does not touch, so that comments, line
/// breaks between attributes and the indentation of the author stay. An element made in the designer has none.
/// </summary>
sealed class MxamlSource
{
	/// <summary>The start tag, with its brackets.</summary>
	public required string StartTag { get; set; }
	/// <summary>The attribute values of the start tag as XML reads them, in its order.</summary>
	public required string[] Values { get; init; }
	public string? EndTag { get; set; }
	/// <summary>The name as written, with its prefix.</summary>
	public string TagName { get { Attributes(StartTag, out var element, out _); return element[1..].TrimEnd('/', '>'); } }
	/// <summary>Whether it had children or items.</summary>
	public bool HadContent { get; set; }
	public List<(string Before, string Text, string Value)> Items { get; } = new();

	/// <summary>One element of the text while it is read.</summary>
	sealed class Element
	{
		public required string Before;
		public required string StartTag;
		public required int Start;
		public int End;
		public string? After;
		public string? EndTag;
	}

	/// <summary>Gives the objects of a document their source. The text is known to be well-formed.</summary>
	public static string Attach(string text, XElement root, IReadOnlyDictionary<XElement, MxamlObject> objects)
	{
		var elements = Scan(text, out var rest);
		var index = 0;
		foreach (var xml in root.DescendantsAndSelf()) {
			var element = elements[index++];
			if (objects.TryGetValue(xml, out var obj)) {
				obj.Before = element.Before;
				obj.After = element.After;
				obj.Source = new MxamlSource { StartTag = element.StartTag, EndTag = element.EndTag, Values = xml.Attributes().Select(a => a.Value).ToArray(), HadContent = xml.HasElements };
			} else if (xml.Parent != null && objects.TryGetValue(xml.Parent, out var owner) && xml.Name.LocalName == "Item") {
				owner.Source!.Items.Add((element.Before, text[element.Start..element.End], xml.Value));
			}
		}
		return rest;
	}

	/// <summary>The elements in the order of their start tags, and the text after the root.</summary>
	static List<Element> Scan(string text, out string rest)
	{
		var elements = new List<Element>();
		var open = new Stack<Element>();
		var last = 0;
		var i = 0;
		while ((i = text.IndexOf('<', i)) >= 0) {
			if (At(text, i, "<!--")) { i = After(text, "-->", i + 4); continue; }
			if (At(text, i, "<![CDATA[")) { i = After(text, "]]>", i); continue; }
			if (At(text, i, "<?")) { i = After(text, "?>", i); continue; }
			if (At(text, i, "<!")) {
				var end = text.IndexOf('>', i);
				var subset = text.IndexOf('[', i, end - i);
				i = subset < 0 ? end + 1 : After(text, ">", After(text, "]", subset));
				continue;
			}
			if (At(text, i, "</")) {
				var element = open.Pop();
				element.After = text[last..i];
				last = After(text, ">", i);
				element.EndTag = text[i..last];
				element.End = i = last;
				continue;
			}
			var close = i + 1;
			for (var quote = '\0'; quote != '\0' || text[close] != '>'; close++)
				if (quote != '\0') { if (text[close] == quote) quote = '\0'; }
				else if (text[close] is '"' or '\'') quote = text[close];
			var started = new Element { Before = text[last..i], StartTag = text[i..(close + 1)], Start = i, End = close + 1 };
			elements.Add(started);
			if (text[close - 1] != '/') open.Push(started);
			i = last = close + 1;
		}
		rest = text[last..];
		return elements;
	}

	static bool At(string text, int index, string value) => string.CompareOrdinal(text, index, value, 0, value.Length) == 0;
	static int After(string text, string value, int index) => text.IndexOf(value, index, StringComparison.Ordinal) + value.Length;

	/// <summary>The attributes of a start tag: the white space before each, its name, and where it ends.</summary>
	internal static List<(string Space, string Name, string Text)> Attributes(string tag, out string element, out string end)
	{
		var attributes = new List<(string, string, string)>();
		var stop = tag.Length - (tag.EndsWith("/>", StringComparison.Ordinal) ? 2 : 1);
		var i = 1;
		while (i < stop && !char.IsWhiteSpace(tag[i])) i++;
		element = tag[..i];
		while (true) {
			var space = i;
			while (i < stop && char.IsWhiteSpace(tag[i])) i++;
			if (i >= stop) { end = tag[space..stop]; return attributes; }
			var name = i;
			while (tag[i] != '=' && !char.IsWhiteSpace(tag[i])) i++;
			var nameEnd = i;
			while (tag[i] is not ('"' or '\'')) i++;
			i = tag.IndexOf(tag[i], i + 1) + 1;
			attributes.Add((tag[space..name], tag[name..nameEnd], tag[name..i]));
		}
	}

	/// <summary>The indentation of the last line of white space or comments before a tag, null when the tag follows on the same line.</summary>
	internal static string? IndentOf(string? before)
	{
		if (before == null || before.LastIndexOf('\n') is var line && line < 0) return null;
		var end = line + 1;
		while (end < before.Length && before[end] is ' ' or '\t') end++;
		return before[(line + 1)..end];
	}

	/// <summary>The comments of a piece of text between tags, with the space before each; null when it has none.</summary>
	internal static string? Comments(string? between)
		=> between?.LastIndexOf("-->", StringComparison.Ordinal) is >= 0 and var end ? between[..(end + 3)] : null;

	/// <summary>Moves an element and what is in it to another indentation.</summary>
	internal static void Shift(MxamlObject obj, string from, string to)
	{
		if (from == to) return;
		obj.Before = Shifted(obj.Before, from, to);
		obj.After = Shifted(obj.After, from, to);
		if (obj.Source is { } source) {
			if (!Attributes(source.StartTag, out _, out _).Any(a => a.Text.Contains('\n'))) source.StartTag = Shifted(source.StartTag, from, to)!;
			for (var i = 0; i < source.Items.Count; i++) source.Items[i] = source.Items[i] with { Before = Shifted(source.Items[i].Before, from, to)! };
		}
		foreach (var child in obj.Children) Shift(child, from, to);
	}

	static string? Shifted(string? text, string from, string to)
	{
		if (text == null || !text.Contains('\n')) return text;
		var lines = text.Split('\n');
		for (var i = 1; i < lines.Length; i++)
			// An empty line has no indentation, unless it is the last one: there the tag follows.
			if (lines[i].StartsWith(from, StringComparison.Ordinal) && (i == lines.Length - 1 || lines[i].Trim().Length > 0)) lines[i] = to + lines[i][from.Length..];
		return string.Join('\n', lines);
	}
}

/// <summary>Writes the tree: elements with a source as they were, except for what has changed in them.</summary>
sealed class MxamlWriter
{
	readonly StringBuilder text = new();
	readonly string newLine;
	readonly string unit;

	public MxamlWriter(string newLine, string unit) => (this.newLine, this.unit) = (newLine, unit);

	public override string ToString() => text.ToString();

	/// <summary>The indentation a new child of <paramref name="parent"/> gets: that of its siblings.</summary>
	public static string ChildIndent(MxamlObject parent, string indent, string unit)
		=> parent.Children.Select(c => MxamlSource.IndentOf(c.Before)).FirstOrDefault(i => i != null)
			?? parent.Source?.Items.Select(i => MxamlSource.IndentOf(i.Before)).FirstOrDefault(i => i != null) ?? indent + unit;

	/// <summary>Writes an element from its start tag to its end tag. <paramref name="extra"/> are attributes only the document knows.</summary>
	public MxamlWriter Element(MxamlObject obj, string indent, string extra = "", bool collapse = true)
	{
		var source = obj.Source;
		var hasContent = obj.Children.Count > 0 || obj.Items.Count > 0;
		var isEmpty = !hasContent && MxamlSource.Comments(obj.After) == null && (source == null ? collapse
			: source.EndTag == null || source.HadContent && string.IsNullOrWhiteSpace(obj.After) && source.Items.All(i => MxamlSource.Comments(i.Before) == null));
		StartTag(obj, extra, isEmpty);
		if (isEmpty) return this;
		var childIndent = ChildIndent(obj, indent, unit);
		// A control has items or children; a text that gives it both is an error, but keeps both.
		Items(obj, childIndent);
		foreach (var child in obj.Children) {
			text.Append(child.Before ?? newLine + childIndent);
			Element(child, MxamlSource.IndentOf(child.Before) ?? (child.Before == null ? childIndent : indent));
		}
		var after = obj.After;
		// The first child of an element that had none goes on a line of its own, and so does the end tag.
		if (after == null || hasContent && source is { HadContent: false } && !after.Contains('\n') && string.IsNullOrWhiteSpace(after)) after = newLine + indent;
		text.Append(after).Append(source?.EndTag ?? "</" + (source?.TagName ?? obj.Type) + ">");
		return this;
	}

	void Items(MxamlObject obj, string indent)
	{
		for (var i = 0; i < obj.Items.Count; i++) {
			var old = obj.Source != null && i < obj.Source.Items.Count ? obj.Source.Items[i] : default;
			text.Append(old.Before ?? newLine + indent);
			text.Append(old.Text != null && old.Value == obj.Items[i] ? old.Text : "<Item>" + EscapeText(obj.Items[i]) + "</Item>");
		}
		if (obj.Source != null)
			foreach (var old in obj.Source.Items.Skip(obj.Items.Count)) text.Append(MxamlSource.Comments(old.Before));
	}

	void StartTag(MxamlObject obj, string extra, bool isEmpty)
	{
		if (obj.Source is not { } source) {
			text.Append('<').Append(obj.Type).Append(extra);
			if (extra.Length == 0 && !string.IsNullOrEmpty(obj.Name)) Attribute(" ", "Name", obj.Name);
			foreach (var a in obj.Attributes) Attribute(" ", a.Name, a.Value);
			text.Append(isEmpty ? " />" : ">");
			return;
		}
		var written = MxamlSource.Attributes(source.StartTag, out var element, out var end);
		text.Append(element);
		var left = obj.Attributes.ToList();
		for (var i = 0; i < written.Count; i++) {
			var (space, name, attribute) = written[i];
			var local = name[(name.IndexOf(':') + 1)..];
			string? value;
			if (name == "xmlns" || name.StartsWith("xmlns:", StringComparison.Ordinal) || local == "Class" || local == "Name" && name != local) value = source.Values[i];
			else if (local == "Name") value = obj.Name;
			else {
				var index = left.FindIndex(a => a.Name == local);
				value = index < 0 ? null : left[index].Value;
				if (index >= 0) left.RemoveAt(index);
			}
			if (value == source.Values[i]) text.Append(space).Append(attribute);
			else if (value != null) Attribute(space, name, value);
		}
		var separator = written.Count > 1 && written[^1].Space.Contains('\n') ? written[^1].Space : " ";
		foreach (var a in left) Attribute(separator, a.Name, a.Value);
		var wasEmpty = source.StartTag.EndsWith("/>", StringComparison.Ordinal);
		text.Append(wasEmpty == isEmpty ? end + (isEmpty ? "/>" : ">") : isEmpty ? " />" : ">");
	}

	void Attribute(string space, string name, string value) => text.Append(space).Append(name).Append("=\"").Append(Escape(value)).Append('"');

	/// <summary>A line break or tab written as such would be read as a space.</summary>
	public static string Escape(string value) => EscapeText(value).Replace("\"", "&quot;").Replace("\n", "&#10;").Replace("\t", "&#9;");

	static string EscapeText(string value) => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\r", "&#13;");
}

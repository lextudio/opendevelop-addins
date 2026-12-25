using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop.Designer;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace ICSharpCode.GtkDesigner;

/// <summary>
/// Renames the id of a .ui object in C# sources. The code names an object by a string: <c>[Gtk.Connect("id")]</c> on a field
/// of a composite template's class, <c>GetObject("id")</c> on the builder of any other .ui file. A field named after the id
/// is renamed with it. The designer's own companion files (X.ui.cs) are left out: they are written again.
/// </summary>
public static class GtkCodeRename
{
	/// <summary>The new texts of the files that change, by path.</summary>
	/// <param name="templateClass">The class of a composite template, or null.</param>
	/// <exception cref="ArgumentException">The class has another member with the field's new name.</exception>
	public static IReadOnlyDictionary<string, string> Rename(IReadOnlyDictionary<string, string> sources, string uiPath, string? templateClass, string oldId, string newId)
	{
		var own = sources.Where(source => !source.Key.EndsWith(".ui.cs", StringComparison.OrdinalIgnoreCase)).ToDictionary(source => source.Key, source => source.Value);
		return templateClass != null ? RenameConnected(own, templateClass, oldId, newId) : RenameLookedUp(own, uiPath, oldId, newId);
	}

	static IReadOnlyDictionary<string, string> RenameConnected(Dictionary<string, string> sources, string className, string oldId, string newId)
	{
		var result = new Dictionary<string, string>();
		var fields = new HashSet<(string Class, string Field)>();
		foreach (var (path, text) in sources) {
			if (!text.Contains(className, StringComparison.Ordinal)) continue;
			var changes = new List<TextChange>();
			foreach (var type in CSharpSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Where(type => type.Identifier.ValueText == className))
				foreach (var field in type.Members.OfType<FieldDeclarationSyntax>())
					foreach (var attribute in field.AttributeLists.SelectMany(list => list.Attributes).Where(IsConnect)) {
						var name = field.Declaration.Variables[0].Identifier.ValueText;
						var argument = attribute.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
						// Without an argument, the name of the field is the id.
						if (argument == null ? name != oldId : !IsText(argument, oldId)) continue;
						if (argument != null) changes.Add(new TextChange(argument.Span, Literal(newId)));
						if (name == oldId || name == TemplateField(oldId)) fields.Add((FullName(type), name));
					}
			if (changes.Count > 0) result[path] = Apply(text, changes);
		}
		foreach (var (type, name) in fields) {
			var current = sources.ToDictionary(source => source.Key, source => result.GetValueOrDefault(source.Key, source.Value));
			foreach (var (path, text) in MemberRename.Rename(current, visualBasic: false, type, name, name == oldId ? newId : TemplateField(newId), generated: false))
				result[path] = text;
		}
		return result;
	}

	/// <summary>Ids are only unique within one .ui file, so a file counts when it is the behavior class of this one or names
	/// it, and no other .ui file, in a string.</summary>
	static IReadOnlyDictionary<string, string> RenameLookedUp(Dictionary<string, string> sources, string uiPath, string oldId, string newId)
	{
		var result = new Dictionary<string, string>();
		var uiName = Path.GetFileName(uiPath);
		foreach (var (path, text) in sources) {
			if (!text.Contains(Literal(oldId), StringComparison.Ordinal)) continue;
			var root = CSharpSyntaxTree.ParseText(text).GetRoot();
			if (!string.Equals(path, Path.ChangeExtension(uiPath, ".cs"), StringComparison.OrdinalIgnoreCase)) {
				var named = root.DescendantTokens().Where(token => token.IsKind(SyntaxKind.StringLiteralToken) || token.IsKind(SyntaxKind.InterpolatedStringTextToken))
					.Select(token => token.ValueText).Where(value => value.EndsWith(".ui", StringComparison.OrdinalIgnoreCase)).ToList();
				if (named.Count == 0 || !named.All(value => IsFile(value, uiName))) continue;
			}
			var changes = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
				.Where(call => MethodName(call.Expression) == "GetObject" && call.ArgumentList.Arguments.Count == 1 && IsText(call.ArgumentList.Arguments[0].Expression, oldId))
				.Select(call => new TextChange(call.ArgumentList.Arguments[0].Expression.Span, Literal(newId))).ToList();
			if (changes.Count > 0) result.Add(path, Apply(text, changes));
		}
		return result;
	}

	/// <summary>A path ("Windows/Main.ui") or a resource name ("App.Windows.Main.ui") of the file.</summary>
	static bool IsFile(string value, string uiName)
		=> value.EndsWith(uiName, StringComparison.OrdinalIgnoreCase) && (value.Length == uiName.Length || value[value.Length - uiName.Length - 1] is '/' or '\\' or '.');

	static string? MethodName(ExpressionSyntax called) => called switch {
		MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
		MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
		_ => null,
	};

	static bool IsConnect(AttributeSyntax attribute)
		=> attribute.Name.ToString().Split('.', ':').Last() is "Connect" or "ConnectAttribute";

	static bool IsText(ExpressionSyntax expression, string value)
		=> expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) && literal.Token.ValueText == value;

	static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

	static string Apply(string text, IEnumerable<TextChange> changes)
		=> SourceText.From(text).WithChanges(changes.OrderBy(change => change.Span.Start)).ToString();

	/// <summary>The field the designer writes for an id: "runButton" -&gt; "_runButton"; never starts with a digit.</summary>
	internal static string TemplateField(string objectId)
	{
		var name = new string(objectId.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
		if (name.Length == 0 || char.IsDigit(name[0])) name = "_" + name;
		return "_" + name;
	}

	/// <summary>The name in metadata: "Space.Outer+Inner".</summary>
	static string FullName(ClassDeclarationSyntax type)
	{
		var name = string.Join("+", type.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().Reverse().Select(part => part.Identifier.ValueText));
		var space = string.Join(".", type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(part => part.Name.ToString()));
		return space.Length == 0 ? name : space + "." + name;
	}
}

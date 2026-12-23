using System.Reflection;
using Xunit;

namespace LeXtudio.MewUI.Xaml.Tests;

public sealed class MewUIEventCatalogTests
{
	static readonly Assembly runtime = typeof(Aprillz.MewUI.Window).Assembly;

	[Fact]
	public void EveryEvent_IsTheRuntimesWithItsHandlerParameters()
	{
		foreach (var type in MewUIControlCatalog.Types) {
			var control = runtime.GetType("Aprillz.MewUI.Controls." + type) ?? runtime.GetType("Aprillz.MewUI." + type);
			Assert.True(control != null, type);
			foreach (var (name, parameters) in MewUIEventCatalog.EventsOf(type)) {
				var declared = control.GetEvent(name);
				Assert.True(declared != null, type + "." + name);
				var expected = declared.EventHandlerType!.GetMethod("Invoke")!.GetParameters().Select(p => CSharpName(p.ParameterType)).ToArray();
				var actual = parameters.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(p => p[..p.LastIndexOf(' ')].Replace("object?", "object")).ToArray();
				Assert.True(expected.SequenceEqual(actual), $"{type}.{name}: {string.Join(", ", expected)} / {parameters}");
			}
		}
	}

	/// <summary>Every offered property exists on the runtime's control with a type its kind can set, and its default is the
	/// one a new control has.</summary>
	[Fact]
	public void EveryProperty_IsTheRuntimesWithItsDefault()
	{
		var problems = new List<string>();
		foreach (var type in MewUIControlCatalog.Types.Where(type => type is not ("Window" or "TabItem"))) {
			var control = runtime.GetType("Aprillz.MewUI.Controls." + type)!;
			var instance = Activator.CreateInstance(control);
			foreach (var name in MewUIControlCatalog.PropertiesOf(type, null)) {
				var kind = MewUIControlCatalog.KindOf(type, name);
				// Grid tracks are set through extensions, and Text is the older name of these controls' caption.
				if (kind is MxamlPropertyKind.GridLengths || kind is MxamlPropertyKind.ContentText && name == "Text") continue;
				if (control.GetProperty(name) is not { CanWrite: true } property) { problems.Add(type + "." + name + " does not exist"); continue; }
				var target = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
				var fits = kind switch {
					MxamlPropertyKind.String => target == typeof(string), MxamlPropertyKind.Double => target == typeof(double),
					MxamlPropertyKind.Int32 => target == typeof(int), MxamlPropertyKind.Boolean => target == typeof(bool),
					MxamlPropertyKind.Enum => target.IsEnum && MewUIControlCatalog.EnumTypeOf(name).Split('.')[^1] == target.Name
						&& MewUIControlCatalog.EnumValuesOf(type, name) is { Count: > 0 } values && values.All(value => Enum.IsDefined(target, value)), MxamlPropertyKind.Thickness => target.Name == "Thickness",
					MxamlPropertyKind.Color => target.Name == "Color", _ => target.Name == "Element"
				};
				if (!fits) problems.Add($"{type}.{name} is a {target.Name}, not a {kind}");
				if (MewUIControlCatalog.DefaultOf(type, name) is { } value
					&& !string.Equals(Convert.ToString(property.GetValue(instance), System.Globalization.CultureInfo.InvariantCulture), value, StringComparison.OrdinalIgnoreCase))
					problems.Add($"{type}.{name} is {property.GetValue(instance)} by default, not {value}");
			}
		}
		Assert.True(problems.Count == 0, string.Join("\n", problems));
	}

	[Fact]
	public void AnEnum_IsGeneratedWithItsOwnType()
	{
		var code = MewUICSharpGenerator.Generate(Document("<Image Name=\"logo\" StretchMode=\"Fill\"/><Label Name=\"text\" VerticalTextAlignment=\"Top\" FontWeight=\"Bold\"/>", " FontStyle=\"Italic\""));
		Assert.Contains("logo.StretchMode = Stretch.Fill;", code);
		Assert.Contains("text.VerticalTextAlignment = TextAlignment.Top;", code);
		Assert.Contains("text.FontWeight = FontWeight.Bold;", code);
		Assert.Contains("\n        FontStyle = FontStyle.Italic;", code);
	}

	[Fact]
	public void AHeader_LeavesTheContentToAChild()
	{
		var document = Document("<Expander Name=\"more\" Header=\"More\"><TextBlock Name=\"text\" Text=\"Hidden\"/></Expander><GroupBox Name=\"group\" Header=\"Group\"/>");
		Assert.Empty(document.Diagnostics);
		var code = MewUICSharpGenerator.Generate(document);
		Assert.Contains("more.Header(\"More\");", code);
		Assert.Contains("more.Content = text;", code);
		Assert.Contains("group.Header(\"Group\");", code);
	}

	static string CSharpName(Type type) => Nullable.GetUnderlyingType(type) is { } value ? CSharpName(value) + "?" : type.Name switch {
		"Boolean" => "bool", "Double" => "double", "String" => "string", "Object" => "object", "DateTime" => "System.DateTime", _ => type.FullName!
	};

	static MxamlDocument Document(string content, string window = "") => MxamlDocument.Parse(
		"<Window xmlns=\"http://schemas.lextudio.com/mewui/2026\" Class=\"Demo.MainWindow\" Name=\"MainWindow\"" + window + "><StackPanel Name=\"panel\">" + content + "</StackPanel></Window>");

	[Fact]
	public void AnEventTheControlDoesNotHave_IsKeptReportedAndGeneratedAsAComment()
	{
		var document = Document("<Label Name=\"caption\" Click=\"OnClick\"/>");
		Assert.Contains(document.Diagnostics, d => d.Severity == MxamlDiagnosticSeverity.Warning && d.Message.Contains("'Label' has no event 'Click'"));
		var code = MewUICSharpGenerator.Generate(document);
		Assert.DoesNotContain("+=", code);
		Assert.Contains("// unsupported: caption.Click", code);
		Assert.Contains("Click=\"OnClick\"", document.ToXaml());
		Assert.False(document.SetEvent("caption", "Click", "Other"));
		Assert.True(document.ResetProperty("caption", "Click"));
		Assert.DoesNotContain("OnClick", document.ToXaml());
	}

	[Fact]
	public void AnEdit_KeepsTheWindowsHandlers()
	{
		var document = Document("<Label Name=\"caption\"/>", " Loaded=\"OnLoaded\"");
		Assert.True(document.SetProperty("caption", "Text", "Hello"));
		Assert.True(document.SetEvent("MainWindow", "Closing", "OnClosing"));
		var saved = document.ToXaml();
		Assert.Contains("Loaded=\"OnLoaded\"", saved);
		Assert.Contains("Closing=\"OnClosing\"", saved);
		Assert.True(document.Undo() && document.Undo());
		Assert.Contains("Loaded=\"OnLoaded\"", document.ToXaml());
	}

	[Fact]
	public void Handlers_AreAttachedAfterTheValuesAndOnTheWindowToo()
	{
		var code = MewUICSharpGenerator.Generate(Document("<Slider Name=\"volume\" ValueChanged=\"OnVolume\" Value=\"5\"/>", " Loaded=\"OnLoaded\" Title=\"Demo\""));
		Assert.True(code.IndexOf("volume.Value = 5.0;") is var value and > 0 && code.IndexOf("volume.ValueChanged += OnVolume;") > value, code);
		Assert.Contains("\n        Loaded += OnLoaded;\n", code);
	}
}

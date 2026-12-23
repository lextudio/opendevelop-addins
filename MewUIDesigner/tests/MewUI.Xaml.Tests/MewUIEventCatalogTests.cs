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

	static string CSharpName(Type type) => Nullable.GetUnderlyingType(type) is { } value ? CSharpName(value) + "?" : type.Name switch {
		"Boolean" => "bool", "Double" => "double", "String" => "string", "Object" => "object", _ => type.FullName!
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

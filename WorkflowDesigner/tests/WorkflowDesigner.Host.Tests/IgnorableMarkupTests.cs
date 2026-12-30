using System.Activities;
using System.Activities.XamlIntegration;
using System.Xml.Linq;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Xunit;

namespace ICSharpCode.WorkflowDesigner.Host;

/// <summary>Files as Visual Studio's designer writes them.</summary>
public sealed class IgnorableMarkupTests
{
	static readonly XNamespace sap2010 = "http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation";
	static readonly XName idRef = sap2010 + "WorkflowViewState.IdRef";
	static readonly XName annotation = sap2010 + "Annotation.AnnotationText";

	const string flowchart = """
		<Activity mc:Ignorable="sap sap2010 sads" x:Class="Demo.Vs" sap2010:WorkflowViewState.IdRef="Demo.Vs_1"
		 xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
		 xmlns:av="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
		 xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006"
		 xmlns:sads="http://schemas.microsoft.com/netfx/2010/xaml/activities/debugger"
		 xmlns:sap="http://schemas.microsoft.com/netfx/2009/xaml/activities/presentation"
		 xmlns:sap2010="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation"
		 xmlns:scg="clr-namespace:System.Collections.Generic;assembly=mscorlib"
		 xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <Flowchart sap2010:Annotation.AnnotationText="Main &quot;flow&quot;&#xA;second line" sap2010:WorkflowViewState.IdRef="Flowchart_1">
		    <Flowchart.StartNode>
		      <x:Reference>__ReferenceID0</x:Reference>
		    </Flowchart.StartNode>
		    <FlowStep x:Name="__ReferenceID0" sap2010:WorkflowViewState.IdRef="FlowStep_1">
		      <WriteLine Text="Hello" sap2010:Annotation.AnnotationText="{greeting}" sap2010:WorkflowViewState.IdRef="WriteLine_1" />
		    </FlowStep>
		    <sads:DebugSymbol.Symbol>dzVDOlxEZW1vXFZzLnhhbWwCAwE=</sads:DebugSymbol.Symbol>
		  </Flowchart>
		  <sap2010:WorkflowViewState.ViewStateManager>
		    <sap2010:ViewStateManager>
		      <sap2010:ViewStateData Id="WriteLine_1" sap:VirtualizedContainerService.HintSize="211,62" />
		      <sap2010:ViewStateData Id="FlowStep_1">
		        <sap:WorkflowViewStateService.ViewState>
		          <scg:Dictionary x:TypeArguments="x:String, x:Object">
		            <av:Point x:Key="ShapeLocation">194.5,127.5</av:Point>
		          </scg:Dictionary>
		        </sap:WorkflowViewStateService.ViewState>
		      </sap2010:ViewStateData>
		      <sap2010:ViewStateData Id="Flowchart_1" sap:VirtualizedContainerService.HintSize="614,636" />
		      <sap2010:ViewStateData Id="Demo.Vs_1" sap:VirtualizedContainerService.HintSize="654,716" />
		    </sap2010:ViewStateManager>
		  </sap2010:WorkflowViewState.ViewStateManager>
		</Activity>
		""";

	const string sequence = """
		<Activity mc:Ignorable="sap2010" x:Class="Demo.Vs" xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities" xmlns:mc="http://schemas.openxmlformats.org/markup-compatibility/2006" xmlns:sap2010="http://schemas.microsoft.com/netfx/2010/xaml/activities/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
		  <Sequence sap2010:WorkflowViewState.IdRef="Sequence_1">
		    <WriteLine Text="One" sap2010:Annotation.AnnotationText="first" sap2010:WorkflowViewState.IdRef="WriteLine_1" />
		    <WriteLine Text="Two" sap2010:Annotation.AnnotationText="second" sap2010:WorkflowViewState.IdRef="WriteLine_2" />
		  </Sequence>
		  <sap2010:WorkflowViewState.ViewStateManager>
		    <sap2010:ViewStateManager>
		      <sap2010:ViewStateData Id="WriteLine_1" />
		      <sap2010:ViewStateData Id="WriteLine_2" />
		      <sap2010:ViewStateData Id="Sequence_1" />
		    </sap2010:ViewStateManager>
		  </sap2010:WorkflowViewState.ViewStateManager>
		</Activity>
		""";

	readonly WorkflowDesignerHostService service = new("aa");
	DesignerSessionState state = new();

	void Open(string text)
	{
		service.Initialize("aa", DesignerProtocol.Version, "session");
		state = service.Open(new DesignerDocumentSnapshot {
			SessionId = "session", DocumentId = "document", Version = 1,
			Files = { new DesignerSourceFileSnapshot { Kind = "Designer", FileName = "workflow.xaml", Text = text } }
		});
		Assert.True(state.Accepted, state.Error);
	}

	XElement Saved() => XElement.Parse(service.Flush("session", "document", state.Version).Files[0].Text);
	XElement WriteLine(string text) => Saved().Descendants().Single(element => element.Name.LocalName == "WriteLine" && (string?)element.Attribute("Text") == text);
	string Id(string text) => Find(state.Tree!, text)!;

	static string? Find(DesignerElementNode node, string text) =>
		node.Type.EndsWith("WriteLine", StringComparison.Ordinal) && node.Properties.Any(property => property.Name == "Text" && property.Value == text)
			? node.Id : node.Children.Select(child => Find(child, text)).FirstOrDefault(id => id != null);

	[Fact]
	public void Annotations_and_layout_survive_an_edit()
	{
		Open(flowchart);
		state = service.SetProperty("session", "document", state.Version, Id("Hello"), "Text", "Bye");
		var saved = Saved();
		var original = XElement.Parse(flowchart);
		foreach (var name in new[] { idRef, annotation })
			Assert.Equal(original.DescendantsAndSelf().Attributes(name).Select(attribute => attribute.Value), saved.DescendantsAndSelf().Attributes(name).Select(attribute => attribute.Value));
		XName manager = sap2010 + "WorkflowViewState.ViewStateManager";
		Assert.True(XNode.DeepEquals(Plain(original.Element(manager)!), Plain(saved.Element(manager)!)), saved.ToString());
		var ignorable = (string?)saved.Attribute(XName.Get("Ignorable", "http://schemas.openxmlformats.org/markup-compatibility/2006"));
		Assert.Equal("sap sap2010 sads", ignorable);
		Assert.All(ignorable!.Split(' '), prefix => Assert.NotNull(saved.GetNamespaceOfPrefix(prefix)));
		Assert.DoesNotContain("Kept", saved.ToString());

		static XElement Plain(XElement element) => new(element.Name, element.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration), element.Nodes().Select(node => node is XElement child ? Plain(child) : node));
	}

	[Fact]
	public void Saved_workflow_loads_without_the_designer()
	{
		Open(flowchart);
		state = service.SetProperty("session", "document", state.Version, Id("Hello"), "Text", "Bye");
		using var reader = new StringReader(service.Flush("session", "document", state.Version).Files[0].Text);
		Assert.IsType<DynamicActivity>(ActivityXamlServices.Load(reader));
	}

	[Fact]
	public void Workflow_with_annotations_runs()
	{
		Open(flowchart);
		var result = service.Run("session", "document", state.Version);
		Assert.True(result.Succeeded, result.Message);
	}

	[Fact]
	public void Annotation_follows_its_activity()
	{
		Open(sequence);
		state = service.MoveElement("session", "document", state.Version, Id("Two"), -1);
		Assert.Equal("second", (string?)WriteLine("Two").Attribute(annotation));
		Assert.Equal("first", (string?)WriteLine("One").Attribute(annotation));

		state = service.DeleteElements("session", "document", state.Version, [Id("One")]);
		Assert.Equal(["WriteLine_2", "Sequence_1"], Saved().Descendants(sap2010 + "ViewStateData").Select(data => (string?)data.Attribute("Id")));
		state = service.Undo("session", "document", state.Version);
		Assert.Equal("first", (string?)WriteLine("One").Attribute(annotation));
		Assert.Equal(3, Saved().Descendants(sap2010 + "ViewStateData").Count());
	}

	[Fact]
	public void Copied_activity_gets_no_second_use_of_an_id()
	{
		Open(sequence);
		Assert.True(service.CopyElements("session", "document", [Id("One")]));
		state = service.PasteElements("session", "document", state.Version, state.Tree!.Id);
		var ids = Saved().DescendantsAndSelf().Attributes(idRef).Select(attribute => attribute.Value).ToList();
		Assert.Equal(3, ids.Count);
		Assert.Equal(ids.Count, ids.Distinct().Count());
	}

	/// <summary>Visual Studio writes the id as an element where the activity has other elements of the designer.</summary>
	[Fact]
	public void Id_written_as_an_element_keeps_its_layout()
	{
		Open(sequence.Replace("""<Sequence sap2010:WorkflowViewState.IdRef="Sequence_1">""", "<Sequence><sap2010:WorkflowViewState.IdRef>Sequence_1</sap2010:WorkflowViewState.IdRef>"));
		state = service.SetProperty("session", "document", state.Version, Id("One"), "Text", "1");
		Assert.Equal(3, Saved().Descendants(sap2010 + "ViewStateData").Count());
		Assert.Equal("Sequence_1", Saved().Descendants(idRef).Single().Value);
	}

	[Fact]
	public void Annotation_of_an_argument_stays()
	{
		Open(sequence.Replace("  <Sequence ", """  <x:Members><x:Property Name="customer" Type="InArgument(x:String)" sap2010:Annotation.AnnotationText="who pays" /></x:Members>""" + "\n  <Sequence "));
		state = service.SetProperty("session", "document", state.Version, Id("One"), "Text", "1");
		Assert.Equal("who pays", (string?)Saved().Descendants(XName.Get("Property", "http://schemas.microsoft.com/winfx/2006/xaml")).Single().Attribute(annotation));
	}

	DesignerSessionState OpenOther(string text)
	{
		var other = service.Open(new DesignerDocumentSnapshot {
			SessionId = "session", DocumentId = "other", Version = 1,
			Files = { new DesignerSourceFileSnapshot { Kind = "Designer", FileName = "other.xaml", Text = text } }
		});
		Assert.True(other.Accepted, other.Error);
		return other;
	}

	string PasteIntoOther(string text)
	{
		Open(sequence);
		Assert.True(service.CopyElements("session", "document", [Id("Two")]));
		var other = OpenOther(text);
		other = service.PasteElements("session", "other", other.Version, other.Tree!.Id);
		Assert.True(other.Accepted, other.Error);
		return service.Flush("session", "other", other.Version).Files[0].Text;
	}

	[Fact]
	public void Paste_into_a_file_without_the_namespaces_writes_nothing_of_them()
	{
		var saved = PasteIntoOther("<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><Sequence><Delay Duration=\"00:00:01\" /></Sequence></Activity>");
		Assert.Contains("Two", saved);
		Assert.DoesNotContain("Kept", saved);
		Assert.DoesNotContain("ICSharpCode", saved);
		Assert.DoesNotContain("presentation", saved);
		Assert.DoesNotContain("Ignorable", saved);
	}

	[Fact]
	public void Paste_from_another_file_brings_the_annotation_and_not_the_id()
	{
		// The pasted activity comes before the one that has the id here.
		var saved = XElement.Parse(PasteIntoOther(sequence.Replace("WriteLine_2", "WriteLine_9").Replace("Sequence_1", "WriteLine_2").Replace("\"Two\"", "\"Nine\"")));
		var pasted = saved.Descendants().Single(element => (string?)element.Attribute("Text") == "Two");
		Assert.Equal("second", (string?)pasted.Attribute(annotation));
		Assert.Null(pasted.Attribute(idRef));
		Assert.Equal(3, saved.Descendants(sap2010 + "ViewStateData").Count());
	}

	/// <summary>The engine's own output decides which prefixes are free.</summary>
	[Fact]
	public void Prefix_that_is_taken_gets_another_name()
	{
		var text = sequence;
		var kept = IgnorableMarkup.TakeOut(ref text);
		var saved = XElement.Parse(kept.PutBack(text.Replace("xmlns:sap2010=\"" + sap2010.NamespaceName + "\"", "xmlns:sap2010=\"urn:other\"")));
		Assert.Equal("urn:other", saved.GetNamespaceOfPrefix("sap2010")!.NamespaceName);
		var ignorable = (string)saved.Attribute(XName.Get("Ignorable", "http://schemas.openxmlformats.org/markup-compatibility/2006"))!;
		Assert.Equal(sap2010, saved.GetNamespaceOfPrefix(ignorable));
		Assert.Equal(2, saved.Descendants().Attributes(annotation).Count());
	}

	[Fact]
	public void Text_without_ignorable_parts_is_written_as_before()
	{
		var plain = new RehostedWorkflowDesigner.Engine.WorkflowSession("<Activity xmlns=\"http://schemas.microsoft.com/netfx/2009/xaml/activities\"><Sequence><Delay Duration=\"00:00:01\" /></Sequence></Activity>").ToXaml();
		Open(plain);
		Assert.Equal(plain, service.Flush("session", "document", state.Version).Files[0].Text);
	}
}

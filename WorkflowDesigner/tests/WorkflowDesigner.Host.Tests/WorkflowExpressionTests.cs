using System.Activities;
using System.Activities.Statements;
using System.Activities.Validation;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CSharp.Activities;
using Microsoft.VisualBasic.Activities;
using Xunit;

namespace ICSharpCode.WorkflowDesigner.Host;

/// <summary>Text expressions: what the editor accepts, what validation reports and what a run computes.</summary>
public sealed class WorkflowExpressionTests
{
	// Enumerable.CountBy is new in .NET 9.
	const string Net9Expression = "System.Linq.Enumerable.Count(System.Linq.Enumerable.CountBy(new int[] { 1 }, i => i))";

	static WorkflowDocument Workflow(Activity root)
	{
		var document = new WorkflowDocument();
		using var writer = new StringWriter();
		using (var xml = System.Xml.XmlWriter.Create(writer))
			System.Xaml.XamlServices.Save(System.Activities.XamlIntegration.ActivityXamlServices.CreateBuilderWriter(new System.Xaml.XamlXmlWriter(xml, new System.Xaml.XamlSchemaContext())), new ActivityBuilder { Name = "TestWorkflow", Implementation = root });
		document.Reset(writer.ToString());
		Assert.True(document.LastParseSucceeded, document.Error);
		return document;
	}

	static WorkflowDesignerHostService Open(WorkflowDocument workflow, string framework = "", string assembly = "", string codeMode = "")
	{
		var service = new WorkflowDesignerHostService("aa");
		service.Initialize("aa", DesignerProtocol.Version, "session");
		service.Open(new DesignerDocumentSnapshot {
			SessionId = "session", DocumentId = "document", Version = 1, TargetFramework = framework, ProjectAssemblyPath = assembly, ProjectCodeMode = codeMode,
			Files = { new DesignerSourceFileSnapshot { Kind = "Designer", FileName = "workflow.xaml", Text = workflow.ToXaml() } }
		});
		return service;
	}

	static string BuildProjectAssembly(string typeName)
	{
		var name = "ExpressionProject" + Guid.NewGuid().ToString("N");
		var path = Path.Combine(Directory.CreateTempSubdirectory("workflow-expression").FullName, name + ".dll");
		var source = "public static class " + typeName + " { public static int Value => 42; }";
		var framework = ProjectReferences.For(new DesignerDocumentSnapshot { TargetFramework = "net8.0" }).Metadata;
		Assert.True(CSharpCompilation.Create(name, new[] { CSharpSyntaxTree.ParseText(source) }, framework, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)).Emit(path).Success);
		return path;
	}

	[Theory]
	[InlineData("=left + right.Length", "10")]
	[InlineData("=vb:left + right.Length", "10")]
	[InlineData("=left > 5 ? left : 0", "7")]
	public void Run_computes_csharp_and_visual_basic_expressions(string expression, string expected)
	{
		var workflow = Workflow(new Sequence { Activities = { new Assign<int>() } });
		Assert.True(workflow.AddArgument("left", "Int32", ""));
		Assert.True(workflow.AddArgument("result", "Int32", "", "Out"));
		var assign = (Assign<int>)workflow.Find("0")!;
		assign.To = new OutArgument<int>(new System.Activities.Expressions.ArgumentReference<int>("result"));
		Assert.True(workflow.SetProperty("0", "Value", expression));
		Assert.True(workflow.AddVariable("right", "String", "=" + (expression.StartsWith("=vb:") ? "vb:" : "") + "\"abc\""));
		var service = Open(workflow);
		Assert.DoesNotContain(service.ValidateWorkflow("session", "document", 1).Diagnostics, diagnostic => diagnostic.PropertyName == "Value");
		// A second run compiles again and must not see anything left over from the first.
		for (var run = 0; run < 2; run++) {
			var result = service.Run("session", "document", 1, new Dictionary<string, string> { ["left"] = "7" });
			Assert.True(result.Succeeded, result.Message);
			Assert.Equal(expected, result.Outputs["result"]);
		}
	}

	[Fact]
	public void Run_uses_imports_and_types_of_the_project()
	{
		var assembly = BuildProjectAssembly("RunProjectType");
		var workflow = Workflow(new If());
		Assert.True(workflow.AddImport("System.Text"));
		Assert.True(workflow.SetProperty("", "Condition", "=new StringBuilder(\"a\").Length + RunProjectType.Value == 43"));
		var result = Open(workflow, "net8.0", assembly, "Enabled").Run("session", "document", 1);
		Assert.True(result.Succeeded, result.Message);
	}

	[Fact]
	public async Task Validating_during_a_paused_run_does_not_disturb_it()
	{
		var workflow = Workflow(new Sequence { Activities = { new WriteLine(), new If { Then = new Sequence() } } });
		Assert.True(workflow.SetProperty("1", "Condition", "=1 < 2"));
		var service = Open(workflow);
		service.ToggleBreakpoint("session", "document", "0");
		var run = service.RunRpc("session", "document", 1);
		for (var i = 0; i < 300 && !service.GetDebugState("session", "document").IsPaused; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
		Assert.True(service.GetDebugState("session", "document").IsPaused);
		Assert.True(service.ValidateWorkflow("session", "document", 1).IsValid);
		Assert.True(service.ContinueRun("session", "document"));
		var result = await run.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
		Assert.True(result.Succeeded, result.Message);
	}

	[Fact]
	public void Run_reports_an_expression_that_does_not_compile()
	{
		var workflow = Workflow(new If());
		Assert.True(workflow.SetProperty("", "Condition", "=missing"));
		var result = Open(workflow).Run("session", "document", 1);
		Assert.False(result.Succeeded);
		Assert.Contains("missing", result.Message);
	}

	[Theory]
	[InlineData("number + 1")]
	[InlineData("text?.Length ?? 0")]
	[InlineData("number switch { 1 => 2, _ => 3 }")]
	[InlineData("int.TryParse(text, out var n) ? n : 0")]
	[InlineData("text")]
	[InlineData("number = 5")]
	[InlineData("missing")]
	[InlineData("(number, 1).Item1")]
	[InlineData("text.Length > 1 ? 1 : 0")]
	[InlineData("vb:number + 1")]
	[InlineData("vb:text")]
	[InlineData("vb:text.Lenth")]
	[InlineData("vb:If(number > 1, 2, 3)")]
	public void The_editor_agrees_with_corewf(string expression)
	{
		var visualBasic = expression.StartsWith("vb:");
		var text = visualBasic ? expression[3..] : expression;
		var number = new Variable<int>("number"); var target = new Variable<int>("target");
		var expected = ActivityValidationServices.Validate(
			new Sequence { Variables = { number, new Variable<string>("text"), target }, Activities = { new Assign<int> { To = target, Value = new InArgument<int>(visualBasic ? new VisualBasicValue<int>(text) : new CSharpValue<int>(text)) } } },
			new ValidationSettings { ForceExpressionCache = false });

		var workflow = Workflow(new Sequence { Activities = { new Assign<int>() } });
		Assert.True(workflow.AddVariable("number", "Int32", "")); Assert.True(workflow.AddVariable("text", "String", ""));
		var actual = Open(workflow).ValidateExpression("session", "document", "=" + expression, "0", "Value");
		Assert.True(expected.Errors.Count == 0 == actual.IsValid, "CoreWF: " + string.Join(" | ", expected.Errors.Select(error => error.Message)) + "\nEditor: " + string.Join(" | ", actual.Diagnostics));
	}

	[Fact]
	public void An_activity_with_missing_expressions_can_be_filled_in()
	{
		var service = Open(Workflow(new Sequence { Variables = { new Variable<int>("total") }, Activities = { new Assign<int>() } }));
		var state = service.SetProperty("session", "document", 1, "0", "Value", "=total + 1");
		Assert.Equal("=total + 1", Assert.Single(state.Tree!.Children).Properties.Single(property => property.Name == "Value").Value);
	}

	[Fact]
	public void The_editor_knows_generic_variable_types()
	{
		var workflow = Workflow(new Sequence());
		Assert.True(workflow.AddVariable("values", typeof(List<int>).AssemblyQualifiedName!, ""));
		var service = Open(workflow);
		Assert.True(service.ValidateExpression("session", "document", "=values.Count + values[0]").IsValid);
		Assert.True(service.ValidateExpression("session", "document", "=vb:values.Count + values(0)").IsValid);
	}

	[Theory]
	[InlineData("=text?.Length > 1")]
	[InlineData("=text")]
	[InlineData("=vb:text.Lenth > 1")]
	public void Workflow_validation_names_the_activity_and_property_of_a_wrong_expression(string expression)
	{
		var workflow = Workflow(new Sequence { Activities = { new WriteLine(), new If { Then = new Sequence() } } });
		Assert.True(workflow.AddArgument("text", "String", ""));
		Assert.True(workflow.SetProperty("1", "Condition", expression));
		var service = Open(workflow);
		var result = service.ValidateWorkflow("session", "document", 1);
		Assert.False(result.IsValid);
		Assert.All(result.Diagnostics, diagnostic => Assert.Equal(("1", "Condition"), (diagnostic.ElementId, diagnostic.PropertyName)));
	}

	[Fact]
	public void Workflow_validation_reports_two_expression_languages()
	{
		var workflow = Workflow(new Sequence { Activities = { new If { Then = new Sequence() }, new If { Then = new Sequence() } } });
		Assert.True(workflow.SetProperty("0", "Condition", "=1 < 2"));
		Assert.True(workflow.SetProperty("1", "Condition", "=vb:1 < 2"));
		var service = Open(workflow);
		Assert.False(service.ValidateWorkflow("session", "document", 1).IsValid);
		Assert.False(service.Run("session", "document", 1).Succeeded);
	}

	[Theory]
	[InlineData("net8.0", false)]
	[InlineData("net10.0", true)]
	[InlineData("", true)]
	public void Expressions_are_checked_against_the_projects_framework(string framework, bool valid)
	{
		if (framework.Length != 0) Assert.SkipWhen(ProjectReferences.FindReferencePack("Microsoft.NETCore.App.Ref", framework) == null, "No reference pack for " + framework);
		var workflow = Workflow(new If { Then = new Sequence() });
		Assert.True(workflow.SetProperty("", "Condition", "=" + Net9Expression + " == 1"));
		var service = Open(workflow, framework);
		Assert.Equal(valid, service.ValidateWorkflow("session", "document", 1).IsValid);
		Assert.Equal(valid, service.ValidateExpression("session", "document", "=" + Net9Expression).IsValid);
	}

	[Fact]
	public void Checking_an_expression_does_not_load_the_project()
	{
		var assembly = BuildProjectAssembly("CheckedProjectType");
		var workflow = Workflow(new If { Then = new Sequence() });
		Assert.True(workflow.SetProperty("", "Condition", "=CheckedProjectType.Value == 42"));
		var service = Open(workflow, "net8.0", assembly);
		Assert.True(service.ValidateWorkflow("session", "document", 1).IsValid);
		Assert.True(service.ValidateExpression("session", "document", "=CheckedProjectType.Value").IsValid);
		Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), loaded => loaded.GetName().Name == Path.GetFileNameWithoutExtension(assembly));
	}
}

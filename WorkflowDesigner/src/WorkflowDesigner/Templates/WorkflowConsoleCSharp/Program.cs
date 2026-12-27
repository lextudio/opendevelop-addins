using System.Activities;
using System.Activities.XamlIntegration;

using var xaml = typeof(Program).Assembly.GetManifestResourceStream("Workflow1.xaml")!;
var workflow = ActivityXamlServices.Load(xaml, new ActivityXamlServicesSettings { CompileExpressions = true });
WorkflowInvoker.Invoke(workflow);

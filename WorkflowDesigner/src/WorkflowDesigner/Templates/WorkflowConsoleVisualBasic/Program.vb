Imports System.Activities
Imports System.Activities.XamlIntegration

Module Program
    Sub Main()
        Using xaml = GetType(Program).Assembly.GetManifestResourceStream("Workflow1.xaml")
            Dim workflow = ActivityXamlServices.Load(xaml, New ActivityXamlServicesSettings With {.CompileExpressions = True})
            WorkflowInvoker.Invoke(workflow)
        End Using
    End Sub
End Module

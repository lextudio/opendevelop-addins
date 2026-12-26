using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using ICSharpCode.Reporting.Addin.ReportWizard;
using ICSharpCode.Reporting.Interfaces;
using Xunit;

namespace ICSharpCode.Reporting.Addin.Tests;

public sealed class ReportTemplateTests
{
    /// <summary>The Report template of the New File dialog is the empty form sheet the report wizard made.</summary>
    [Fact]
    public void Template_IsTheEmptyFormSheet() => MainThread.Run(() =>
    {
        var report = new ReportGenerator().ReportModel;
        report.ReportSettings.ReportName = "Report1";
        var written = typeof(ReportGenerator).Assembly.GetType("ICSharpCode.Reporting.Addin.Factory.CreateFormSheetFromModel")!
            .GetMethod("ToXml", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [report])!.ToString()!;
        Assert.Equal(Lines(written), Lines(File.ReadAllText(Path.Combine(Folder(), "..", "src", "ICSharpCode.Reporting.Addin", "Templates", "Report", "Report1.srd"))));
    });

    /// <summary>The lines without the report's full path, which the template leaves out.</summary>
    static string[] Lines(string text) => text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Trim().Split('\n')
        .Where(line => !line.Contains("<FileName>")).ToArray();

    static string Folder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}

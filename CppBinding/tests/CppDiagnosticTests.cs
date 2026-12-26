using ICSharpCode.CppBinding.Project;
using Xunit;

public class CppDiagnosticTests
{
	[Theory]
	[InlineData(@"C:\a b\main.cpp(5,10): error C2065: 'x': undeclared identifier [C:\a b\trial.vcxproj]", @"C:\a b\main.cpp", 5, 10, false, "C2065", "'x': undeclared identifier")]
	[InlineData(@"main.cpp(7): warning C4996: 'strcpy': unsafe", "main.cpp", 7, 0, true, "C4996", "'strcpy': unsafe")]
	[InlineData(@"main.cpp(1,10): fatal error C1083: Cannot open include file: 'a.h' [C:\t.vcxproj]", "main.cpp", 1, 10, false, "C1083", "Cannot open include file: 'a.h'")]
	[InlineData(@"main.obj : error LNK2019: unresolved external symbol f [C:\t.vcxproj]", "main.obj", 0, 0, false, "LNK2019", "unresolved external symbol f")]
	[InlineData(@"LINK : fatal error LNK1104: cannot open file 'a.lib' [C:\t.vcxproj]", null, 0, 0, false, "LNK1104", "cannot open file 'a.lib'")]
	[InlineData(@"cl : command line  error D8016: '/ZI' and '/O2' are incompatible [C:\t.vcxproj]", null, 0, 0, false, "D8016", "'/ZI' and '/O2' are incompatible")]
	public void ReadsADiagnostic(string line, string? file, int row, int column, bool isWarning, string code, string text)
		=> Assert.Equal(new CppDiagnostic(file, row, column, isWarning, code, text), CppDiagnostic.Read(line));

	[Theory]
	[InlineData("  main.cpp")]
	[InlineData(@"  trial.vcxproj -> C:\t\x64\Debug\trial.exe")]
	[InlineData("    0 Error(s)")]
	public void OtherLinesAreNone(string line) => Assert.Null(CppDiagnostic.Read(line));
}

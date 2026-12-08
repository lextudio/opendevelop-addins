using System.Runtime.CompilerServices;

// The unit tests (WinUIXamlDesigner.Tests) exercise internal editors and adapters. A source attribute, because this
// repository builds with GenerateAssemblyInfo=false, which drops AssemblyAttribute items.
[assembly: InternalsVisibleTo("WinUIXamlDesigner.Tests")]

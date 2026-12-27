using System;
using ICSharpCode.CppBinding.Project;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.Projects;

namespace ICSharpCode.CppBinding
{
	/// <summary>
	/// The C++ backend binding, written against OpenDevelop.Extensibility: .vcxproj projects with their options tabs and
	/// templates, and the editor's language binding for C++ sources.
	/// </summary>
	[Contribution]
	public sealed class CppBindingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.CppBinding", new Version(1, 0), "Tomasz Tretkowski", "Cpp Binding",
				"C++ projects and C and C++ files, for Windows only") {
				// .vcxproj projects import $(VCTargetsPath)\Microsoft.Cpp.*, which only Visual Studio's C++ build tools provide.
				InstallationTargetOperatingSystems = OperatingSystems.Windows,
			},
			RequiresInProcessHosting = true,
		};

		internal static readonly string[] SourceExtensions = { ".cpp", ".c", ".hpp", ".h" };

		[Contribution]
		public static ProjectLanguage Cpp { get; } = new("C++", "C++ project files", new Guid("{0E96FCFA-9DAC-4534-AC18-01A90C368873}"),
			".vcxproj", typeof(CppProjectBinding), SourceExtensions) {
			// Makes the IDE show "Compiling ProjectName..." while the task runs.
			CompileTaskNames = new[] { "cl" },
			TemplatesResourceNamespace = "ICSharpCode.CppBinding.Templates",
			OptionsTabs = new[] {
				new ProjectOptionsTab(typeof(ApplicationOptions), "${res:Dialog.ProjectOptions.ApplicationSettings}"),
				new ProjectOptionsTab(typeof(PreprocessorOptions), "${res:ICSharpCode.CppBinding.ProjectOptions.Preprocessor}"),
				new ProjectOptionsTab(typeof(LinkerOptions), "${res:ICSharpCode.CppBinding.ProjectOptions.Linker}"),
			},
		};

		/// <summary>The project templates of the New Project dialog, which does not read the .xpt above.</summary>
		[Contribution]
		public static Templates ProjectTemplates { get; } = new("ICSharpCode.CppBinding", "Templates");

		[Contribution]
		public static FileType CppFiles { get; } = new("CppBinding.C++", "C++ files", SourceExtensions) {
			MimeType = "text/plain", TextMateLanguage = "cpp",
		};

		[Contribution]
		public static HostContribution LanguageBinding { get; } = HostContribution.LanguageBinding(typeof(CppLanguageBinding), SourceExtensions);

		/// <summary>Run by the C++/CLI project templates (their RunCommand path).</summary>
		[Contribution]
		public static HostContribution SpecifyCliRuntimeLibrary { get; } = HostContribution.ProjectTemplateCommand(typeof(SpecifyCliRuntimeLibraryCommand),
			"/SharpDevelop/BackendBindings/TemplateCommands/SpecifyCppCliRuntimeLibrary");
	}
}

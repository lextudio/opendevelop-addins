using System;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.Reporting.Addin.ReportWizard;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.Reporting.Addin
{
	/// <summary>
	/// The report designer, written against OpenDevelop.Extensibility: .srd files, their designer view with its context menu,
	/// and the report template with its wizard.
	/// </summary>
	[Contribution]
	public sealed class ReportingExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.Reporting.Addin", new Version(1, 0), "Forstmeier Peter", "SharpDevelop Reports",
				"Reporting Tool For SharpDevelop"),
			RequiresInProcessHosting = true,
		};

		/// <summary>The right-click menu of a selected report item; <see cref="Services.MenuCommandService"/> shows it and adds the item's verbs.</summary>
		internal static CommandPlacement SelectionMenu { get; } = CommandPlacement.ContextMenu("Reporting.SelectionMenu");

		[Contribution]
		public static FileType Reports { get; } = new("ICSharpCode.Reporting.Report", "SharpDevelop Reports", ".srd") { MimeType = "text/xml" };

		[Contribution]
		public static HostContribution Templates { get; } = HostContribution.EmbeddedTemplates(typeof(ReportingExtension), "ICSharpCode.Reporting.Addin.Templates");

		/// <summary>The empty report of the New File dialog, which does not read the .xft above and so does not start its wizard.</summary>
		[Contribution]
		public static Templates FileTemplates { get; } = new("ICSharpCode.Reporting.Addin", "Templates");

		/// <summary>Run by the report template (its RunCommand path).</summary>
		[Contribution]
		public static HostContribution ReportWizard { get; } = HostContribution.ProjectTemplateCommand(typeof(ReportWizardCommand),
			"/SharpDevelopReports/TemplateCommands/ShowReportWizard");

		[Contribution]
		public static HostContribution SelectionCut { get; } = HostContribution.HostCommandItem(HostCommand.Cut, SelectionMenu, separatorBefore: true, order: 20);
		[Contribution]
		public static HostContribution SelectionCopy { get; } = HostContribution.HostCommandItem(HostCommand.Copy, SelectionMenu, order: 30);
		[Contribution]
		public static HostContribution SelectionPaste { get; } = HostContribution.HostCommandItem(HostCommand.Paste, SelectionMenu, order: 40);
		[Contribution]
		public static HostContribution SelectionDelete { get; } = HostContribution.HostCommandItem(HostCommand.Delete, SelectionMenu, order: 50);
	}

	/// <summary>The report designer: the design surface, the report's XML and its preview.</summary>
	[Contribution]
	public sealed class ReportDocumentEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Report Designer", ".srd") { UsesStreams = true };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync<RemoteUserControl>(() => {
				var view = new Views.DesignerView(new DesignerBinding.DesignerGenerator());
				return new WpfControlWrapper(view) { InitiallyFocusedControl = view.Surface };
			});
	}
}

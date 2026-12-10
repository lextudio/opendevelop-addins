using System;
using ICSharpCode.Reporting.Addin.DesignerBinding;
using ICSharpCode.Reporting.Addin.ReportWizard;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Documents;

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
		public static HostContribution Designer { get; } = HostContribution.DisplayBinding(typeof(ReportDesignerBinding), @"\.srd$", secondary: false,
			insertBefore: "Text");

		[Contribution]
		public static HostContribution Templates { get; } = HostContribution.EmbeddedTemplates(typeof(ReportingExtension), "ICSharpCode.Reporting.Addin.Templates");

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
}

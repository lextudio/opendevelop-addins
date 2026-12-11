using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.CodeCoverage
{
	/// <summary>The Code Coverage pad, which shows <see cref="CodeCoveragePadViewModel"/>'s control.</summary>
	[Contribution]
	public sealed class CodeCoveragePad : ToolWindow
	{
		public override ToolWindowConfiguration ToolWindowConfiguration => new(CodeCoverageExtension.CoverageTitle) {
			Placement = ToolWindowPlacement.Bottom,
			Icon = "CodeCoverage.Icons.16x16.Pad",
			Category = "Tools",
			AllowAutoCreation = false,
		};

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> WpfControlWrapper.CreateAsync(() => CodeCoveragePadViewModel.Instance.Control, cancellationToken);
	}
}

// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Languages;

namespace OpenDevelop.PythonBinding
{
	/// <summary>
	/// Runs Astral's Ruff beside ty when it is installed: its lint diagnostics and quick fixes join ty's, and Format
	/// Document uses Ruff's formatter. Without Ruff, ty alone serves Python files and nothing is reported.
	/// </summary>
	[Contribution]
	public sealed class RegisterRuffCommand : Command
	{
		public const string OverrideVariable = "OD_PYTHON_RUFF_BIN";

		public override CommandConfiguration CommandConfiguration => new("Register Ruff for Python files") {
			RunAtStartup = true,
		};

		public override async Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
		{
			string? ruff = ToolLocator.Locate("ruff", OverrideVariable);
			if (ruff == null)
				return;
			await Extensibility.Languages().RegisterLanguageServerAsync(
				new LanguageServerRegistration("ruff", PythonLanguage.Extensions, ruff, ["server"]) {
					CompanionFeatures = LanguageServerCompanionFeatures.All,
				}, cancellationToken);
		}
	}
}

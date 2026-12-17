using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.CloudTools;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.Aspire
{
	/// <summary>Tools &gt; Options &gt; Tools &gt; Aspire: where the Aspire CLI is, for an installation the add-in does not find on its own.</summary>
	[Contribution]
	public sealed class AspireOptionsPage : OptionsPage
	{
		internal static readonly Setting<string> PathSetting = Setting.FormattedString(
			"Aspire.CliPath", "aspire location", SettingStringFormat.Path(SettingPathKind.File), string.Empty);

		public override OptionsPageConfiguration OptionsPageConfiguration => new("Aspire") {
			ParentCategory = KnownSettingCategories.Tools,
		};

		public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			var settings = Extensibility.Settings();
			var model = new AspireOptionsModel(Extensibility, await settings.ReadEffectiveValueAsync(PathSetting, cancellationToken));
			model.Saved += (_, _) => _ = settings.WriteValueAsync(PathSetting, model.CliPath.Trim(), CancellationToken.None);
			return new RemoteUserControl(model, AspireXaml.Load("OptionsView.xaml"));
		}
	}

	public sealed class AspireOptionsModel : OptionsPageModel
	{
		string cliPath;

		internal AspireOptionsModel(OpenDevelopExtensibility extensibility, string cliPath)
		{
			this.cliPath = cliPath;
			Browse = new AsyncCommand(async (_, ct) => {
				if (await extensibility.Shell().ShowOpenFileDialogAsync(new FileDialogOptions { Title = "Choose aspire" }, ct).ConfigureAwait(false) is { } chosen)
					CliPath = chosen;
			}) { CanExecute = true };
		}

		public AsyncCommand Browse { get; }
		public string CliPath {
			get => cliPath;
			set { if (SetProperty(ref cliPath, value ?? "")) RaiseNotifyPropertyChangedEvent(nameof(Detected)); }
		}
		public string Detected => ToolPathHint.Describe(CliPath, AspireLocator.Locate());
	}
}

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.GoogleCloud
{
	/// <summary>
	/// Tools &gt; Options &gt; Tools &gt; Google Cloud: where the Google Cloud CLI is, for an installation the add-in does not find on its own
	/// (the user's PATH, then the usual install locations). Empty means "find it".
	/// </summary>
	[Contribution]
	public sealed class GoogleCloudOptionsPage : OptionsPage
	{
		internal static readonly Setting<string> GcloudPathSetting = Setting.FormattedString(
			"GoogleCloud.GcloudPath", "gcloud location", SettingStringFormat.Path(SettingPathKind.File), string.Empty);

		public override OptionsPageConfiguration OptionsPageConfiguration => new("Google Cloud") {
			ParentCategory = KnownSettingCategories.Tools,
		};

		/// <summary>Reads the chosen path into <paramref name="service"/>; call it before a refresh so a change in the dialog takes effect.</summary>
		internal static async Task ApplyAsync(OpenDevelopExtensibility extensibility, GcloudService service, CancellationToken cancellationToken)
			=> service.ConfiguredPath = await extensibility.Settings().ReadEffectiveValueAsync(GcloudPathSetting, cancellationToken).ConfigureAwait(false);

		public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			var settings = Extensibility.Settings();
			var model = new GoogleCloudOptionsModel(Extensibility, await settings.ReadEffectiveValueAsync(GcloudPathSetting, cancellationToken));
			model.Saved += (_, _) => _ = settings.WriteValueAsync(GcloudPathSetting, model.Path.Trim(), CancellationToken.None);
			return new RemoteUserControl(model, Xaml);
		}

		internal const string Xaml = """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="8">
				<TextBlock Text="gcloud (Google Cloud CLI):" Margin="0,0,0,4" />
				<DockPanel>
					<Button x:Name="BrowseButton" DockPanel.Dock="Right" Content="Browse..." Command="{Binding Browse}" Margin="6,0,0,0" Padding="10,1" />
					<TextBox x:Name="PathBox" Text="{Binding Path, UpdateSourceTrigger=PropertyChanged}" />
				</DockPanel>
				<TextBlock x:Name="DetectedText" Text="{Binding Detected}" Margin="0,6,0,0" TextWrapping="Wrap" Opacity="0.7" />
				<TextBlock Text="Leave it empty to look in PATH and the usual install locations. Signing in is always done with gcloud itself." Margin="0,10,0,0" TextWrapping="Wrap" Opacity="0.7" />
			</StackPanel>
			""";
	}

	public sealed class GoogleCloudOptionsModel : OptionsPageModel
	{
		string path;

		internal GoogleCloudOptionsModel(OpenDevelopExtensibility extensibility, string path)
		{
			this.path = path;
			Browse = new AsyncCommand(async (_, ct) => {
				var chosen = await extensibility.Shell().ShowOpenFileDialogAsync(new FileDialogOptions { Title = "Choose gcloud" }, ct).ConfigureAwait(false);
				if (chosen != null)
					Path = chosen;
			});
			Browse.CanExecute = true;
		}

		public AsyncCommand Browse { get; }

		public string Path {
			get => path;
			set { if (SetProperty(ref path, value ?? "")) RaiseNotifyPropertyChangedEvent(nameof(Detected)); }
		}

		public string Detected => ICSharpCode.CloudTools.ToolPathHint.Describe(Path, GcloudLocator.Locate());
	}
}

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.AzureFunctions
{
	/// <summary>
	/// Tools &gt; Options &gt; Tools &gt; Azure Functions: where Core Tools (func) and Azurite are, for an installation the add-in does not
	/// find on its own (the user's PATH, then the usual install locations). Empty means "find it".
	/// </summary>
	[Contribution]
	public sealed class AzureFunctionsOptionsPage : OptionsPage
	{
		internal static readonly Setting<string> FuncPathSetting = Setting.FormattedString(
			"AzureFunctions.FuncPath", "func location", SettingStringFormat.Path(SettingPathKind.File), string.Empty);
		internal static readonly Setting<string> AzuritePathSetting = Setting.FormattedString(
			"AzureFunctions.AzuritePath", "Azurite location", SettingStringFormat.Path(SettingPathKind.File), string.Empty);

		public override OptionsPageConfiguration OptionsPageConfiguration => new("Azure Functions") {
			ParentCategory = KnownSettingCategories.Tools,
		};

		/// <summary>Reads the chosen paths into <paramref name="service"/>; call it before a refresh so a change in the dialog takes effect.</summary>
		internal static async Task ApplyAsync(OpenDevelopExtensibility extensibility, FuncService service, CancellationToken cancellationToken)
		{
			var settings = extensibility.Settings();
			service.ConfiguredFuncPath = await settings.ReadEffectiveValueAsync(FuncPathSetting, cancellationToken).ConfigureAwait(false);
			service.ConfiguredAzuritePath = await settings.ReadEffectiveValueAsync(AzuritePathSetting, cancellationToken).ConfigureAwait(false);
		}

		public override async Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
		{
			var settings = Extensibility.Settings();
			var model = new AzureFunctionsOptionsModel(Extensibility,
				await settings.ReadEffectiveValueAsync(FuncPathSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(AzuritePathSetting, cancellationToken));
			model.Saved += (_, _) => {
				_ = settings.WriteValueAsync(FuncPathSetting, model.FuncPath.Trim(), CancellationToken.None);
				_ = settings.WriteValueAsync(AzuritePathSetting, model.AzuritePath.Trim(), CancellationToken.None);
			};
			return new RemoteUserControl(model, Xaml);
		}

		internal const string Xaml = """
			<StackPanel xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="8">
				<TextBlock Text="func (Azure Functions Core Tools):" Margin="0,0,0,4" />
				<DockPanel>
					<Button x:Name="BrowseFuncButton" DockPanel.Dock="Right" Content="Browse..." Command="{Binding BrowseFunc}" Margin="6,0,0,0" Padding="10,1" />
					<TextBox x:Name="FuncPathBox" Text="{Binding FuncPath, UpdateSourceTrigger=PropertyChanged}" />
				</DockPanel>
				<TextBlock x:Name="FuncDetectedText" Text="{Binding FuncDetected}" Margin="0,6,0,0" TextWrapping="Wrap" Opacity="0.7" />
				<TextBlock Text="Azurite (storage emulator):" Margin="0,14,0,4" />
				<DockPanel>
					<Button x:Name="BrowseAzuriteButton" DockPanel.Dock="Right" Content="Browse..." Command="{Binding BrowseAzurite}" Margin="6,0,0,0" Padding="10,1" />
					<TextBox x:Name="AzuritePathBox" Text="{Binding AzuritePath, UpdateSourceTrigger=PropertyChanged}" />
				</DockPanel>
				<TextBlock x:Name="AzuriteDetectedText" Text="{Binding AzuriteDetected}" Margin="0,6,0,0" TextWrapping="Wrap" Opacity="0.7" />
				<TextBlock Text="Leave a field empty to look in PATH and the usual install locations." Margin="0,10,0,0" TextWrapping="Wrap" Opacity="0.7" />
			</StackPanel>
			""";
	}

	public sealed class AzureFunctionsOptionsModel : OptionsPageModel
	{
		string funcPath, azuritePath;

		internal AzureFunctionsOptionsModel(OpenDevelopExtensibility extensibility, string funcPath, string azuritePath)
		{
			this.funcPath = funcPath;
			this.azuritePath = azuritePath;
			async Task BrowseAsync(string title, Action<string> set, CancellationToken ct)
			{
				var chosen = await extensibility.Shell().ShowOpenFileDialogAsync(new FileDialogOptions { Title = title }, ct).ConfigureAwait(false);
				if (chosen != null)
					set(chosen);
			}
			BrowseFunc = new AsyncCommand((_, ct) => BrowseAsync("Choose func", p => FuncPath = p, ct)) { CanExecute = true };
			BrowseAzurite = new AsyncCommand((_, ct) => BrowseAsync("Choose azurite", p => AzuritePath = p, ct)) { CanExecute = true };
		}

		public AsyncCommand BrowseFunc { get; }
		public AsyncCommand BrowseAzurite { get; }

		public string FuncPath {
			get => funcPath;
			set { if (SetProperty(ref funcPath, value ?? "")) RaiseNotifyPropertyChangedEvent(nameof(FuncDetected)); }
		}

		public string AzuritePath {
			get => azuritePath;
			set { if (SetProperty(ref azuritePath, value ?? "")) RaiseNotifyPropertyChangedEvent(nameof(AzuriteDetected)); }
		}

		public string FuncDetected => ICSharpCode.CloudTools.ToolPathHint.Describe(FuncPath, ToolLocator.Func());
		public string AzuriteDetected => ICSharpCode.CloudTools.ToolPathHint.Describe(AzuritePath, ToolLocator.Azurite());
	}
}

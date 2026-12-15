using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.AzureFunctions
{
	/// <summary>The New Azure Functions Project dialog: one form instead of four questions. Checked by <see cref="FuncRequests"/> after OK.</summary>
	public sealed class NewProjectForm : NotifyPropertyChangedObject
	{
		string folder, projectName = "FunctionApp", framework = FuncCommands.TargetFrameworks[0], template = FuncCommands.Templates[0];

		internal NewProjectForm(OpenDevelopExtensibility extensibility, string folder)
		{
			this.folder = folder;
			Browse = new AsyncCommand(async (_, ct) => {
				var chosen = await extensibility.Shell().ShowOpenFolderDialogAsync(new FolderDialogOptions { Title = "Folder to create the Functions project in" }, ct).ConfigureAwait(false);
				if (chosen != null)
					Folder = chosen;
			}) { CanExecute = true };
		}

		public AsyncCommand Browse { get; }
		public string Folder { get => folder; set => SetProperty(ref folder, value ?? ""); }
		public string ProjectName { get => projectName; set => SetProperty(ref projectName, value ?? ""); }
		public string Framework { get => framework; set => SetProperty(ref framework, value ?? ""); }
		public string Template { get => template; set => SetProperty(ref template, value ?? ""); }
		public string FrameworkChoices => "One of: " + string.Join(", ", FuncCommands.TargetFrameworks);
		public string TemplateChoices => "One of: " + string.Join(", ", FuncCommands.Templates);

		internal static readonly string Xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="12" MinWidth="480">
				<Grid.ColumnDefinitions>
					<ColumnDefinition Width="130" />
					<ColumnDefinition Width="*" />
					<ColumnDefinition Width="Auto" />
				</Grid.ColumnDefinitions>
				<Grid.RowDefinitions>
					<RowDefinition Height="Auto" /><RowDefinition Height="Auto" /><RowDefinition Height="Auto" /><RowDefinition Height="Auto" />
				</Grid.RowDefinitions>
				<TextBlock Text="Create in folder:" VerticalAlignment="Center" Margin="0,3" />
				<TextBox x:Name="FolderBox" Grid.Column="1" Margin="0,3" Text="{Binding Folder, UpdateSourceTrigger=PropertyChanged}" />
				<Button x:Name="BrowseButton" Grid.Column="2" Content="Browse..." Command="{Binding Browse}" Margin="6,3,0,3" Padding="10,1" />
				<TextBlock Grid.Row="1" Text="Project name:" VerticalAlignment="Center" Margin="0,3" />
				<TextBox x:Name="NameBox" Grid.Row="1" Grid.Column="1" Grid.ColumnSpan="2" Margin="0,3" Text="{Binding ProjectName, UpdateSourceTrigger=PropertyChanged}" />
				<TextBlock Grid.Row="2" Text="Target framework:" VerticalAlignment="Center" Margin="0,3" />
				<TextBox x:Name="FrameworkBox" Grid.Row="2" Grid.Column="1" Grid.ColumnSpan="2" Margin="0,3" ToolTip="{Binding FrameworkChoices}" Text="{Binding Framework, UpdateSourceTrigger=PropertyChanged}" />
				<TextBlock Grid.Row="3" Text="First function:" VerticalAlignment="Center" Margin="0,3" />
				<TextBox x:Name="TemplateBox" Grid.Row="3" Grid.Column="1" Grid.ColumnSpan="2" Margin="0,3" ToolTip="{Binding TemplateChoices}" Text="{Binding Template, UpdateSourceTrigger=PropertyChanged}" />
			</Grid>
			""";
	}

	/// <summary>The New Function dialog.</summary>
	public sealed class NewFunctionForm : NotifyPropertyChangedObject
	{
		string functionName = "Function2", template = FuncCommands.Templates[0];

		public string FunctionName { get => functionName; set => SetProperty(ref functionName, value ?? ""); }
		public string Template { get => template; set => SetProperty(ref template, value ?? ""); }
		public string TemplateChoices => "One of: " + string.Join(", ", FuncCommands.Templates);

		internal static readonly string Xaml = """
			<Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
			      xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Margin="12" MinWidth="420">
				<Grid.ColumnDefinitions>
					<ColumnDefinition Width="130" />
					<ColumnDefinition Width="*" />
				</Grid.ColumnDefinitions>
				<Grid.RowDefinitions>
					<RowDefinition Height="Auto" /><RowDefinition Height="Auto" />
				</Grid.RowDefinitions>
				<TextBlock Text="Trigger:" VerticalAlignment="Center" Margin="0,3" />
				<TextBox x:Name="TemplateBox" Grid.Column="1" Margin="0,3" ToolTip="{Binding TemplateChoices}" Text="{Binding Template, UpdateSourceTrigger=PropertyChanged}" />
				<TextBlock Grid.Row="1" Text="Function name:" VerticalAlignment="Center" Margin="0,3" />
				<TextBox x:Name="NameBox" Grid.Row="1" Grid.Column="1" Margin="0,3" Text="{Binding FunctionName, UpdateSourceTrigger=PropertyChanged}" />
			</Grid>
			""";
	}
}

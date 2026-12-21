using System.Windows;
using System.Windows.Controls;
using ICSharpCode.Core;
using Microsoft.Win32;
using OpenDevelop.Profiler.Collection;

namespace OpenDevelop.Profiler.AddIn.Dialogs;

/// <summary>What the user asked for in the Profile Program dialog: the program, how to start it, and what to record.</summary>
public sealed record LaunchProgramRequest(string Program, string Arguments, string WorkingDirectory, CaptureMode Mode);

/// <summary>
/// Asks for a program to start under the profiler: an executable, an app host, or a .NET .dll (started with dotnet), its
/// arguments and working directory. Nothing needs a project, which is what a standalone profiler starts most programs with.
/// </summary>
public partial class LaunchProgramWindow : Window
{
	public LaunchProgramWindow()
	{
		InitializeComponent();
	}

	public LaunchProgramRequest? Request { get; private set; }

	public static LaunchProgramRequest? Ask(Window? owner)
	{
		var window = new LaunchProgramWindow { Owner = owner };
		return window.ShowDialog() == true ? window.Request : null;
	}

	void Browse_Click(object sender, RoutedEventArgs e)
	{
		var dialog = new OpenFileDialog {
			Filter = StringParser.Parse("${res:AddIns.Profiler.FileFilter.Program}") + "|*.exe;*.dll|"
				+ StringParser.Parse("${res:SharpDevelop.FileFilter.AllFiles}") + "|*.*",
			CheckFileExists = true,
		};
		if (dialog.ShowDialog(this) != true)
			return;
		programBox.Text = dialog.FileName;
		if (workingDirectoryBox.Text.Trim().Length == 0)
			workingDirectoryBox.Text = Path.GetDirectoryName(dialog.FileName) ?? string.Empty;
	}

	void Input_Changed(object sender, TextChangedEventArgs e) => startButton.IsEnabled = programBox.Text.Trim().Length > 0;

	void Start_Click(object sender, RoutedEventArgs e)
	{
		Request = new LaunchProgramRequest(programBox.Text.Trim(), argumentsBox.Text, workingDirectoryBox.Text.Trim(),
			allocationMode.IsChecked == true ? CaptureMode.Allocation : CaptureMode.Cpu);
		DialogResult = true;
	}
}

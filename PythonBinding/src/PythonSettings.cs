// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.PythonBinding
{
	/// <summary>
	/// Tools > Options > Python: the interpreter to run and debug with, the program's arguments, and Just My Code. The IDE
	/// builds the page from these declarations.
	/// </summary>
	public sealed record PythonSettings(string Interpreter, string Arguments, bool JustMyCode, string Console = PythonSettings.TerminalConsole)
	{
		/// <summary>debugpy's console value: the program runs in a tab of the integrated terminal (its input works there).</summary>
		public const string TerminalConsole = "integratedTerminal";

		/// <summary>debugpy's console value: the program's output goes to the Output pad; it has no input.</summary>
		public const string OutputConsole = "internalConsole";

		public static PythonSettings Defaults { get; } = new("", "", true);

		static readonly SettingCategory Category = new("pythonBinding", "Python");

		[Contribution]
		public static Setting<string> InterpreterSetting { get; } = In(Setting.FormattedString(
			"PythonBinding.Interpreter", "Python interpreter", SettingStringFormat.Path(SettingPathKind.File), ""), "The python to run and debug with. Empty uses the file's virtual environment (.venv or venv beside it or above), else python3 on the PATH.", order: 1);

		[Contribution]
		public static Setting<string> ArgumentsSetting { get; } = In(Setting.String("PythonBinding.Arguments", "Program arguments", ""), "Passed to the file by Run Python File and Debug Python File; quote an argument that has spaces.", order: 2);

		[Contribution]
		public static Setting<bool> JustMyCodeSetting { get; } = In(Setting.Boolean("PythonBinding.JustMyCode", "Just My Code", true), "Step and stop only in your own code, not in the standard library or installed packages.", order: 3);

		static T In<T>(T setting, string description, int order) where T : Setting
		{
			setting.ParentCategory = Category;
			setting.Description = description;
			setting.Order = order;
			return setting;
		}

		[Contribution]
		public static Setting<string> ConsoleSetting { get; } = In(Setting.Enum("PythonBinding.Console", "Program output", TerminalConsole,
			new EnumSettingEntry(TerminalConsole, "Integrated terminal (with input)"),
			new EnumSettingEntry(OutputConsole, "Output pad")),
			"Where Debug Python File runs the program: a tab of the integrated terminal, where it can read input, or the Output pad.", 4);

		/// <summary>Restore packages: off, and ask the first time a Python project opens (the default).</summary>
		public const string RestoreAsk = "ask";

		/// <summary>Restore packages whenever a Python project opens.</summary>
		public const string RestoreOn = "on";

		/// <summary>Never restore packages on open.</summary>
		public const string RestoreOff = "off";

		[Contribution]
		public static Setting<string> RestorePackagesSetting { get; } = In(Setting.Enum("PythonBinding.RestorePackages", "Restore packages when a project opens", RestoreAsk,
			new EnumSettingEntry(RestoreAsk, "Off (ask when a Python project or folder first opens)"),
			new EnumSettingEntry(RestoreOn, "On"),
			new EnumSettingEntry(RestoreOff, "Off")),
			"Install the packages of a Python project, or of a folder opened as a workspace, into its virtual environment when it opens: uv sync with a uv.lock, else the project itself from pyproject.toml, else requirements.txt.", 5);

		public static async Task<PythonSettings> ReadAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			var settings = extensibility.Settings();
			return new PythonSettings(
				(await settings.ReadEffectiveValueAsync(InterpreterSetting, cancellationToken)).Trim(),
				await settings.ReadEffectiveValueAsync(ArgumentsSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(JustMyCodeSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(ConsoleSetting, cancellationToken) is OutputConsole ? OutputConsole : TerminalConsole);
		}

		/// <summary>
		/// The interpreter for <paramref name="file"/>: the one its Python project names (InterpreterPath), else as
		/// <see cref="PythonInterpreterLocator"/> finds it; null after telling the user that none was found.
		/// </summary>
		public static async Task<string?> FindInterpreterAsync(OpenDevelopExtensibility extensibility, PythonSettings settings, string file, CancellationToken cancellationToken)
		{
			var project = await PythonProjectInterpreter.ForFileAsync(extensibility, file, cancellationToken);
			return await FindInterpreterAsync(extensibility, settings, file, project?.Interpreter, project?.ProjectPath, cancellationToken);
		}

		/// <summary>
		/// The interpreter for <paramref name="file"/>: OD_PYTHON_BIN, else <paramref name="projectInterpreter"/> (the full path the
		/// project names), else the Options setting, else the nearest virtual environment, the active one or the PATH's Python.
		/// </summary>
		public static async Task<string?> FindInterpreterAsync(OpenDevelopExtensibility extensibility, PythonSettings settings, string file,
			string? projectInterpreter, string? projectPath, CancellationToken cancellationToken)
		{
			if (projectInterpreter != null && string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable(PythonInterpreterLocator.OverrideVariable))) {
				if (File.Exists(projectInterpreter))
					return projectInterpreter;
				await extensibility.Shell().ShowPromptAsync("The interpreter " + Path.GetFileName(projectPath) + " names (InterpreterPath) does not exist: " + projectInterpreter
					+ "\n\nChoose another with Project > Select Python Interpreter.", PromptOptions.OK, cancellationToken);
				return null;
			}
			string? python = PythonInterpreterLocator.Locate(file, settings.Interpreter);
			if (python != null)
				return python;
			string message = string.IsNullOrEmpty(settings.Interpreter)
				? "No Python interpreter was found for " + Path.GetFileName(file) + ". Create a virtual environment beside it (\"uv venv\"), put python3 on the PATH, or choose one in Tools > Options > Python."
				: "The Python interpreter chosen in Tools > Options > Python does not exist: " + settings.Interpreter;
			await extensibility.Shell().ShowPromptAsync(message, PromptOptions.OK, cancellationToken);
			return null;
		}
	}

	/// <summary>Splits a line of program arguments as a shell would: spaces separate, double or single quotes group, \ escapes.</summary>
	public static class CommandLine
	{
		public static IReadOnlyList<string> Split(string? line)
		{
			var arguments = new List<string>();
			if (string.IsNullOrWhiteSpace(line))
				return arguments;
			var current = new StringBuilder();
			bool inArgument = false;
			char quote = '\0';
			for (int i = 0; i < line.Length; i++) {
				char c = line[i];
				if (quote != '\0') {
					if (c == quote)
						quote = '\0';
					else if (c == '\\' && quote == '"' && i + 1 < line.Length && line[i + 1] is '"' or '\\')
						current.Append(line[++i]);
					else
						current.Append(c);
				} else if (c is '"' or '\'') {
					quote = c;
					inArgument = true;
				} else if (char.IsWhiteSpace(c)) {
					if (inArgument) {
						arguments.Add(current.ToString());
						current.Clear();
						inArgument = false;
					}
				} else if (c == '\\' && i + 1 < line.Length && (line[i + 1] is '"' or '\'' or '\\' || char.IsWhiteSpace(line[i + 1]))) {
					current.Append(line[++i]);
					inArgument = true;
				} else {
					current.Append(c);
					inArgument = true;
				}
			}
			if (inArgument)
				arguments.Add(current.ToString());
			return arguments;
		}
	}
}

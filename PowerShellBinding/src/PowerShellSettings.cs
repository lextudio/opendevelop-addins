// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace OpenDevelop.PowerShellBinding
{
	/// <summary>
	/// Tools > Options > PowerShell: which pwsh runs the scripts and the server, the script's arguments, and the formatting and
	/// checks PowerShell Editor Services applies. The IDE builds the page from these declarations; the server is told a change
	/// at once, without a restart.
	/// </summary>
	public sealed record PowerShellSettings(
		string Executable,
		string ScriptArguments,
		string FormattingPreset,
		bool OpenBraceOnSameLine,
		string PipelineIndentation,
		bool AlignPropertyValuePairs,
		bool UseCorrectCasing,
		bool AutoCorrectAliases,
		bool ScriptAnalysis,
		string ScriptAnalysisSettingsPath)
	{
		/// <summary>VS Code's PowerShell extension's defaults (2026.1.2).</summary>
		public static PowerShellSettings Defaults { get; } = new("", "", "Custom", true, "NoIndentation", true, false, false, true, "PSScriptAnalyzerSettings.psd1");

		static readonly SettingCategory Category = new("powerShellBinding", "PowerShell");

		[Contribution]
		public static Setting<string> ExecutableSetting { get; } = In(Setting.FormattedString(
			"PowerShellBinding.Executable", "PowerShell (pwsh)", SettingStringFormat.Path(SettingPathKind.File), Defaults.Executable),
			"The pwsh that runs and debugs scripts and serves completion and checks (" + PwshVersion.MinimumText + " or later). Empty finds pwsh on the PATH and in the folders its installers use. Completion and checks change to another pwsh when the IDE restarts.", 1);

		[Contribution]
		public static Setting<string> ScriptArgumentsSetting { get; } = In(Setting.String("PowerShellBinding.ScriptArguments", "Script arguments", Defaults.ScriptArguments),
			"Passed to a script that has no launch settings (name.run.json) of its own, by Run and Debug PowerShell Script and by F5 and Ctrl+F5 in a folder; written as in PowerShell: -Name 'a b' -Verbose.", 2);

		[Contribution]
		public static Setting<string> FormattingPresetSetting { get; } = In(Setting.Enum("PowerShellBinding.FormattingPreset", "Formatting style", Defaults.FormattingPreset,
			new EnumSettingEntry("Custom", "Custom (the options below)"),
			new EnumSettingEntry("OTBS", "One True Brace Style"),
			new EnumSettingEntry("Stroustrup", "Stroustrup"),
			new EnumSettingEntry("Allman", "Allman (braces on their own line)")),
			"How Format Document lays out braces and blocks. A named style overrides the brace and indentation options below.", 3);

		[Contribution]
		public static Setting<bool> OpenBraceOnSameLineSetting { get; } = In(Setting.Boolean("PowerShellBinding.OpenBraceOnSameLine", "Open brace on the same line", Defaults.OpenBraceOnSameLine),
			"Keep { on the line of its statement (if, function, foreach); off puts it on a line of its own.", 4);

		[Contribution]
		public static Setting<string> PipelineIndentationSetting { get; } = In(Setting.Enum("PowerShellBinding.PipelineIndentation", "Pipeline indentation", Defaults.PipelineIndentation,
			new EnumSettingEntry("NoIndentation", "None"),
			new EnumSettingEntry("IncreaseIndentationForFirstPipeline", "Indent after the first pipeline"),
			new EnumSettingEntry("IncreaseIndentationAfterEveryPipeline", "Indent after every pipeline"),
			new EnumSettingEntry("None", "Leave as written")),
			"How a pipeline continued on the next lines is indented.", 5);

		[Contribution]
		public static Setting<bool> AlignPropertyValuePairsSetting { get; } = In(Setting.Boolean("PowerShellBinding.AlignPropertyValuePairs", "Align hashtable values", Defaults.AlignPropertyValuePairs),
			"Line up the = of the entries of a multi-line hashtable.", 6);

		[Contribution]
		public static Setting<bool> UseCorrectCasingSetting { get; } = In(Setting.Boolean("PowerShellBinding.UseCorrectCasing", "Correct the casing of commands", Defaults.UseCorrectCasing),
			"Format Document writes cmdlet and parameter names in their declared casing (get-childitem becomes Get-ChildItem).", 7);

		[Contribution]
		public static Setting<bool> AutoCorrectAliasesSetting { get; } = In(Setting.Boolean("PowerShellBinding.AutoCorrectAliases", "Replace aliases", Defaults.AutoCorrectAliases),
			"Format Document replaces aliases with the commands they stand for (gci becomes Get-ChildItem).", 8);

		[Contribution]
		public static Setting<bool> ScriptAnalysisSetting { get; } = In(Setting.Boolean("PowerShellBinding.ScriptAnalysis", "Check scripts with PSScriptAnalyzer", Defaults.ScriptAnalysis),
			"Show PSScriptAnalyzer's findings in the Error List and the editor.", 9);

		[Contribution]
		public static Setting<string> ScriptAnalysisSettingsPathSetting { get; } = In(Setting.String("PowerShellBinding.ScriptAnalysisSettingsPath", "PSScriptAnalyzer settings file", Defaults.ScriptAnalysisSettingsPath),
			"The rules file PSScriptAnalyzer uses, relative to the workspace folder or a full path; when it does not exist, the default rules apply.", 10);

		static T In<T>(T setting, string description, int order) where T : Setting
		{
			setting.ParentCategory = Category;
			setting.Description = description;
			setting.Order = order;
			return setting;
		}

		/// <summary>The settings told to PowerShell Editor Services, so a change of any of them is pushed to it.</summary>
		internal static IEnumerable<Setting<string>> ServerTextSettings => [FormattingPresetSetting, PipelineIndentationSetting, ScriptAnalysisSettingsPathSetting];

		/// <inheritdoc cref="ServerTextSettings"/>
		internal static IEnumerable<Setting<bool>> ServerSwitchSettings => [OpenBraceOnSameLineSetting, AlignPropertyValuePairsSetting,
			UseCorrectCasingSetting, AutoCorrectAliasesSetting, ScriptAnalysisSetting];

		public static async Task<PowerShellSettings> ReadAsync(OpenDevelopExtensibility extensibility, CancellationToken cancellationToken)
		{
			var settings = extensibility.Settings();
			return new PowerShellSettings(
				(await settings.ReadEffectiveValueAsync(ExecutableSetting, cancellationToken)).Trim(),
				await settings.ReadEffectiveValueAsync(ScriptArgumentsSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(FormattingPresetSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(OpenBraceOnSameLineSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(PipelineIndentationSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(AlignPropertyValuePairsSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(UseCorrectCasingSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(AutoCorrectAliasesSetting, cancellationToken),
				await settings.ReadEffectiveValueAsync(ScriptAnalysisSetting, cancellationToken),
				(await settings.ReadEffectiveValueAsync(ScriptAnalysisSettingsPathSetting, cancellationToken)).Trim());
		}

		/// <summary>
		/// What PowerShell Editor Services is told (<c>workspace/didChangeConfiguration</c>). Without it every formatting option
		/// is off, which is not its documented behaviour: Format Document then moves each open brace to a line of its own and
		/// splits one-line blocks. The options this page does not show keep VS Code's defaults.
		/// </summary>
		public string ServerSettingsJson() => JsonSerializer.Serialize(new {
			powershell = new {
				codeFormatting = new {
					preset = FormattingPreset,
					autoCorrectAliases = AutoCorrectAliases,
					avoidSemicolonsAsLineTerminators = false,
					openBraceOnSameLine = OpenBraceOnSameLine,
					newLineAfterOpenBrace = true,
					newLineAfterCloseBrace = true,
					pipelineIndentationStyle = PipelineIndentation,
					whitespaceBeforeOpenBrace = true,
					whitespaceBeforeOpenParen = true,
					whitespaceAroundOperator = true,
					whitespaceAfterSeparator = true,
					whitespaceInsideBrace = true,
					whitespaceBetweenParameters = false,
					addWhitespaceAroundPipe = true,
					trimWhitespaceAroundPipe = false,
					ignoreOneLineBlock = true,
					alignPropertyValuePairs = AlignPropertyValuePairs,
					alignEnumMemberValues = true,
					useConstantStrings = false,
					useCorrectCasing = UseCorrectCasing,
				},
				// Resolved against the workspace folder, as in VS Code.
				scriptAnalysis = new { enable = ScriptAnalysis, settingsPath = ScriptAnalysisSettingsPath },
				codeFolding = new { enable = true, showLastLine = true },
			},
		});
	}
}

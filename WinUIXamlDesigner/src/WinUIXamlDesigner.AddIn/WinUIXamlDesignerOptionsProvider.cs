using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Settings;

namespace ICSharpCode.WinUIXamlDesigner;

/// <summary>Tools &gt; Options &gt; General &gt; Experimental Features. This selects only the Microsoft WinUI renderer;
/// Uno projects always route to their dedicated Uno host.</summary>
[Contribution]
public sealed class WinUIXamlDesignerOptionsProvider : ExternalSettingsProvider
{
	/// <summary>The id of the renderer setting.</summary>
	internal const string RuntimeSetting = "runtime";

	const string Text = "${res:Dialog.Options.IDEOptions.ExperimentalFeatures.";

	public override ExternalSettingsProviderConfiguration ExternalSettingsProviderConfiguration => new("winUIXamlDesigner", Text + "PanelName}",
		KnownSettingCategories.General, new ExternalSetting[] {
			new ExternalSetting.Enum(RuntimeSetting, Text + "Title}", new[] {
				new EnumSettingEntry("surface", Text + "SurfaceHost}"),
				new EnumSettingEntry("microsoft", Text + "MicrosoftHost}"),
			}) { Description = Text + "Description}" }
				.BoundTo(() => WinUIRuntimeSelection.ToOptionsChoice(Stored), Store),
		});

	static string Stored => SD.PropertyService.Get(RegisterDevFlowActionsCommand.RuntimePreferenceProperty, RegisterDevFlowActionsCommand.DefaultRuntimePreference);

	static void Store(string choice)
	{
		// Leave the stored value alone unless the choice changed: the page cannot show "uno", and must not overwrite it.
		string value = WinUIRuntimeSelection.ValueToStore(Stored, choice);
		if (value != null)
			SD.PropertyService.Set(RegisterDevFlowActionsCommand.RuntimePreferenceProperty, value);
	}
}

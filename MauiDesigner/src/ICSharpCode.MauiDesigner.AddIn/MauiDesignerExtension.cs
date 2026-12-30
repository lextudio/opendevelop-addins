using ICSharpCode.SharpDevelop;
using MAUIDesigner.Dialect;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Designers;

namespace ICSharpCode.MauiDesigner;

/// <summary>
/// The .NET MAUI designer, as an in-process OpenDevelop.Extensibility extension. The design tab is declared as a
/// <see cref="Designer"/>: the IDE decides from the declaration which .xaml files it opens and routes the "Maui" XAML
/// dialect to it alone. The tab is this extension's own view (<see cref="MauiDesignerViewContent"/>), because it picks
/// among several hosts the generic design view does not know yet: the native host of the system, the iOS Simulator and Android
/// emulator hosts (driven with simctl and adb), and the model-only host, with their device chrome and preview targets.
/// </summary>
[Contribution]
public sealed class MauiDesignerExtension : Extension
{
    public override ExtensionConfiguration ExtensionConfiguration => new()
    {
        Metadata = new ExtensionMetadata("ICSharpCode.MauiDesigner", new System.Version(0, 1, 0), "MAUIDesigner", "MAUI Designer",
            "Visual designer for .NET MAUI XAML files."),
        RequiresInProcessHosting = true,
    };

    /// <summary>The id of <see cref="Maui"/>, which is also its display binding's id.</summary>
    public const string DesignerId = "ICSharpCode.MauiDesigner.Maui";

    /// <summary>
    /// The Design tab of a MAUI page: .xaml documents whose root, of any name, is in the MAUI namespace (or the CLR
    /// namespace of Microsoft.Maui.Controls). The declared host is the model-only one (Host/MAUIDesigner.Ddp.Host.dll);
    /// the view starts the native host for the chosen preview target itself.
    /// </summary>
    [Contribution]
    public static Designer Maui { get; } = new(DesignerId, "Design", ".xaml")
    {
        Claim = DesignerClaim.AnyXmlRoot().InNamespace(MauiXamlDialect.XamlNamespace, MauiXamlDialect.ClrNamespace),
        XamlDialects = new[] { MauiXamlDialect.Dialect },
        Host = DesignerHost.Bundled("Host/" + MauiDesignerViewContent.ModelHostFileName).WithPoolKey("maui"),
        View = typeof(MauiDesignerViewContent),
    };
}

/// <summary>Registers the MAUI dialect (<see cref="MauiDesignerDialect"/>) before any document opens, and loads this
/// assembly so DevFlow's one-time action discovery finds the <c>od.maui-designer.*</c> actions.</summary>
[Contribution]
public sealed class MauiDesignerStartupCommand : Command
{
    public override CommandConfiguration CommandConfiguration => new("Register the MAUI XAML dialect")
    {
        RunAtStartup = true,
    };

    public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
        => SD.MainThread.InvokeAsync(MauiDesignerDialect.RegisterDialect);
}

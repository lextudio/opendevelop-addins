namespace ICSharpCode.GtkDesigner.Host;

/// <summary>
/// Libadwaita for documents that declare <c>&lt;requires lib="libadwaita"&gt;</c> or use one of its classes
/// (blueprint-compiler never writes the declaration) - never assumed for a GTK-only document (doc/technotes/gtk-designer.md). Initialised once, on the GTK thread,
/// the first time such a document is opened: Adw.Module.Initialize loads the native library and
/// adw_init registers its types and style manager. Until then (or when libadwaita is not
/// installed) GtkBuilder rejects Adw classes, so the preview shows them as placeholders.
/// adw_init gives the whole process the Adwaita style and cannot be undone, so the IDE opens these documents in a host
/// process of their own (GtkDesignerExtension.Adwaita).
/// </summary>
static class GtkAdwaita
{
	static bool attempted;
	public static bool Available { get; private set; }
	public static string Diagnostic { get; private set; } = "";

	public static bool Requires(string uiText) => GtkUiVersion.UsesLibadwaita(uiText);

	/// <summary>Must run on the GTK thread.</summary>
	public static void EnsureInitialized()
	{
		if (attempted) return;
		attempted = true;
		try {
			Adw.Module.Initialize();
			Adw.Functions.Init();
			Available = true;
		} catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or EntryPointNotFoundException) {
			Diagnostic = GtkText.Get("Adwaita.Missing", "This document requires libadwaita, which could not be loaded, so Adw widgets are previewed as placeholders.") + " "
				+ (OperatingSystem.IsWindows() ? string.Format(GtkText.Get("Adwaita.InstallWindows", "Install it in MSYS2: {0}"), "pacman -S " + (System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "mingw-w64-clang-aarch64-libadwaita" : "mingw-w64-ucrt-x86_64-libadwaita"))
					: OperatingSystem.IsMacOS() ? string.Format(GtkText.Get("Adwaita.InstallMac", "Install it with: {0}. Nothing else has to be configured."), "brew install libadwaita")
					: GtkText.Get("Adwaita.InstallLinux", "Install the libadwaita-1 package of your distribution."))
				+ " (" + ex.GetBaseException().Message + ")";
		}
	}
}

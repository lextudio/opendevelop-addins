using System;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices;

namespace ICSharpCode.GtkDesigner
{
	/// <summary>
	/// Registers <see cref="GtkUiLanguageService"/> as the ".ui" language service. Like the XAML
	/// addin's registration this is a single binding per extension: completion, hover, outline and
	/// the navigation commands all resolve the service through
	/// <see cref="LanguageServiceRegistry"/>, so nothing else has to know about GtkBuilder.
	/// </summary>
	public sealed class RegisterGtkBuilderLanguageServiceCommand : IDisposable
	{
		IDisposable registration;

		public void Run()
		{
			registration = SD.GetRequiredService<LanguageServiceRegistry>()
				.RegisterExtension(".ui", new GtkUiLanguageService());
		}

		public void Dispose()
		{
			registration?.Dispose();
			registration = null;
		}
	}
}

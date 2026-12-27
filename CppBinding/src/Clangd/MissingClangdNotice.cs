// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.IO;
using System.Linq;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.ViewModels;
using ICSharpCode.SharpDevelop.Workbench;

namespace ICSharpCode.CppBinding.Clangd
{
	/// <summary>
	/// Tells the user why C++ files have no completion when clangd is missing: in the IDE's bar above the editors, with the
	/// first C or C++ file that is open, once per session.
	/// </summary>
	sealed class MissingClangdNotice
	{
		readonly Action show;
		bool shown;

		internal MissingClangdNotice(Action show) => this.show = show;

		/// <summary>Watches the workbench. Call on the main thread.</summary>
		public static void Start(string message)
		{
			var notice = new MissingClangdNotice(() => (SD.Services.GetService(typeof(INotificationHost)) as INotificationHost)?.Show(message, null, null));
			void ViewOpened(object sender, ViewContentEventArgs e)
			{
				if (notice.Opened(e.Content.PrimaryFileName?.ToString()))
					SD.Workbench.ViewOpened -= ViewOpened;
			}
			// A file named on the command line, or one of the previous session, is open already.
			if (!SD.Workbench.ViewContentCollection.ToArray().Any(view => notice.Opened(view.PrimaryFileName?.ToString())))
				SD.Workbench.ViewOpened += ViewOpened;
		}

		/// <summary>Whether the notice has been shown, by this file or an earlier one.</summary>
		internal bool Opened(string fileName)
		{
			if (!shown && CppBindingExtension.SourceExtensions.Contains(Path.GetExtension(fileName ?? ""), StringComparer.OrdinalIgnoreCase)) {
				shown = true;
				show();
			}
			return shown;
		}
	}
}

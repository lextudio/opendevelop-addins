// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

using Stride.Core.Assets.Editor.ViewModels;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>A Stride package (.sdpkg): its packages and assets, as Stride's session loaded them.</summary>
	public sealed class StridePackageView : StrideDocumentControl
	{
		protected override void Load(string path)
		{
			var text = CreateMessageBox();
			text.Text = $"Loading {path}...";
			Children.Clear();
			Children.Add(text);
			_ = LoadSessionAsync(path, text);
		}

		async Task LoadSessionAsync(string path, System.Windows.Controls.TextBox text)
		{
			try {
				text.Text = Describe(await StrideEditorHost.OpenSessionAsync(path, Dispatcher, askAgain: true), path);
			} catch (Exception ex) {
				ShowProblem(path, ex, () => Load(path));
			}
		}

		static string Describe(SessionViewModel session, string path)
		{
			var builder = new StringBuilder();
			builder.AppendLine($"Stride package: {path}");
			builder.AppendLine($"Packages: {session.AllPackages.Count()}, of this game: {session.LocalPackages.Count()}");
			foreach (var package in session.LocalPackages) {
				builder.AppendLine();
				builder.AppendLine($"{package.Name}: {package.Assets.Count()} assets");
				foreach (var asset in package.Assets.OrderBy(asset => asset.Url, StringComparer.OrdinalIgnoreCase))
					builder.AppendLine($"  {asset.Url} ({asset.AssetType.Name})");
			}
			return builder.ToString();
		}
	}
}

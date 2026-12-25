// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).
//
// The scene (.sdscene) and prefab (.sdprefab) documents: the asset in Stride's own editor, in the session of its package.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

using Stride.Assets.Editor.ViewModels;
using Stride.Assets.Presentation.ViewModels;
using Stride.Core.Assets.Presentation.ViewModels;

namespace ICSharpCode.StrideGameStudio
{
	public sealed class StrideSceneAssetView : StrideAssetView<SceneViewModel>
	{
		protected override EntityHierarchyEditorViewModel CreateEditor(SceneViewModel asset) => new SceneEditorViewModel(asset);
	}

	public sealed class StridePrefabAssetView : StrideAssetView<PrefabViewModel>
	{
		protected override EntityHierarchyEditorViewModel CreateEditor(PrefabViewModel asset) => new PrefabEditorViewModel(asset);
	}

	/// <summary>
	/// An asset with a game view. It shows a text until the editor is ready, and what went wrong when it is not.
	/// </summary>
	public abstract class StrideAssetView<TAsset> : StrideDocumentControl, IDisposable where TAsset : AssetViewModel
	{
		StrideGameView view;
		bool closed;

		protected abstract EntityHierarchyEditorViewModel CreateEditor(TAsset asset);

		protected override void Load(string path)
			=> Load(path, askAgain: false);

		void Load(string path, bool askAgain)
		{
			var text = CreateMessageBox();
			text.Text = $"Loading {path}...";
			Children.Clear();
			Children.Add(text);
			_ = LoadAssetAsync(path, askAgain);
		}

		public void Dispose()
		{
			closed = true;
			view?.Dispose();
		}

		async Task LoadAssetAsync(string path, bool askAgain)
		{
			try {
				var package = StridePackageFile.FindOwner(path);
				if (package == null)
					throw new InvalidOperationException("It belongs to no Stride package (.sdpkg).");
				var session = await StrideEditorHost.OpenSessionAsync(package, Dispatcher, askAgain);
				var asset = session.AllAssets.OfType<TAsset>().FirstOrDefault(a =>
					string.Equals(Path.GetFullPath(a.AssetItem.FullPath.ToOSPath()), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
				if (asset == null)
					throw new InvalidOperationException($"The package '{package}' was opened, but it did not load this file. The log has the reason.");
				if (closed)
					return;
				view = new StrideGameView(CreateEditor(asset));
				Children.Clear();
				Children.Add(view);
				await view.StartAsync();
			} catch (Exception) when (closed) {
				// The document was closed while it opened
			} catch (Exception ex) {
				ShowProblem(path, ex, () => Load(path, askAgain: true));
			}
		}
	}

	/// <summary>Finds the package of an asset without opening a session.</summary>
	static class StridePackageFile
	{
		/// <summary>
		/// The package of an asset: a .sdpkg in one of the parent folders, or in a folder beside them, one of whose asset folders
		/// has the asset. Packages commonly sit in a project folder and keep their assets in "../Assets".
		/// </summary>
		public static string FindOwner(string assetPath)
		{
			var asset = Path.GetFullPath(assetPath);
			var directory = new DirectoryInfo(Path.GetDirectoryName(asset));
			for (int level = 0; directory != null && level < 6; level++, directory = directory.Parent) {
				var packages = directory.EnumerateFiles("*.sdpkg")
					.Concat(directory.EnumerateDirectories().SelectMany(child => child.EnumerateFiles("*.sdpkg")));
				foreach (var package in packages) {
					if (AssetFolders(package.FullName).Any(folder => asset.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
						return package.FullName;
				}
			}
			return null;
		}

		static IEnumerable<string> AssetFolders(string package)
		{
			var packageDirectory = Path.GetDirectoryName(package);
			var inAssetFolders = false;
			foreach (var line in File.ReadLines(package)) {
				var trimmed = line.Trim();
				if (trimmed == "AssetFolders:") {
					inAssetFolders = true;
					continue;
				}
				if (!inAssetFolders)
					continue;
				if (trimmed.Length > 0 && !char.IsWhiteSpace(line[0]) && !trimmed.StartsWith('-'))
					yield break;
				const string marker = "Path:";
				int index = trimmed.IndexOf(marker, StringComparison.Ordinal);
				if (index < 0)
					continue;
				var value = trimmed[(index + marker.Length)..].Trim();
				if (value.StartsWith("!dir", StringComparison.Ordinal))
					value = value["!dir".Length..];
				value = value.Trim().Trim('\'', '"');
				if (value.Length > 0)
					yield return Path.GetFullPath(Path.Combine(packageDirectory, value));
			}
		}
	}
}

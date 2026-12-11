// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.Threading;
using System.Threading.Tasks;

using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;
using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>
	/// Stride Game Studio, written against OpenDevelop.Extensibility: the editors Stride packages, scenes and prefabs open
	/// in, and <see cref="RegisterStrideProjectTreeContributorCommand"/>, which runs at startup.
	/// </summary>
	[Contribution]
	public sealed class StrideGameStudioExtension : Extension
	{
		public override ExtensionConfiguration ExtensionConfiguration => new() {
			Metadata = new ExtensionMetadata("ICSharpCode.StrideGameStudio", new Version(1, 0), "LeXtudio", "Stride Game Studio integration",
				"Hosts the Stride asset/scene editors inside OpenDevelop."),
			RequiresInProcessHosting = true,
		};
	}

	/// <summary>The editor of .sdpkg packages.</summary>
	[Contribution]
	public sealed class StridePackageEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Stride Package", ".sdpkg") { UsesStreams = true };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> StrideDocumentControl.CreateAsync<StridePackageView>(cancellationToken);
	}

	/// <summary>
	/// The fused scene editor of .sdscene assets (single session: whichever scene was opened last owns the one native overlay
	/// window).
	/// </summary>
	[Contribution]
	public sealed class StrideSceneEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Stride Scene", ".sdscene") { UsesStreams = true };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> StrideDocumentControl.CreateAsync<StrideSceneAssetView>(cancellationToken);
	}

	/// <summary>The fused prefab editor of .sdprefab assets: the scene editor's viewport with a PrefabEditorViewModel.</summary>
	[Contribution]
	public sealed class StridePrefabEditor : DocumentEditor
	{
		public override DocumentEditorConfiguration DocumentEditorConfiguration => new("Stride Prefab", ".sdprefab") { UsesStreams = true };

		public override Task<RemoteUserControl> GetContentAsync(CancellationToken cancellationToken)
			=> StrideDocumentControl.CreateAsync<StridePrefabAssetView>(cancellationToken);
	}
}

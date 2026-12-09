// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;

using OpenDevelop.Extensibility;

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

		// Nothing else opens .sdpkg packages.
		[Contribution]
		public static HostContribution PackageEditor { get; } = HostContribution.DisplayBinding(typeof(StridePackageDisplayBinding), @"\.sdpkg$",
			secondary: false, id: "StrideGameStudioPackage");

		// Scene assets open in the fused scene editor (single session: whichever scene was opened last owns the one native
		// overlay window).
		[Contribution]
		public static HostContribution SceneEditor { get; } = HostContribution.DisplayBinding(typeof(StrideSceneAssetDisplayBinding), @"\.sdscene$",
			secondary: false, id: "StrideGameStudioScene");

		// Prefab assets open in the fused prefab editor (the scene editor's viewport with a PrefabEditorViewModel factory).
		[Contribution]
		public static HostContribution PrefabEditor { get; } = HostContribution.DisplayBinding(typeof(StridePrefabDisplayBinding), @"\.sdprefab$",
			secondary: false, id: "StrideGameStudioPrefab");
	}
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace ICSharpCode.GtkDesigner;

/// <summary>What a property's text can name outside the document: an image file, an image in a GResource manifest, or an
/// icon of the theme.</summary>
public enum GtkSuggestionKind { None, IconName, ImageFile, ImageResource, ImageFileOrResource }

/// <summary>The image files and resource paths a .ui document's properties can name, read from the folders when asked.</summary>
public static class GtkFileSuggestions
{
	static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) {
		".bmp", ".gif", ".ico", ".jpeg", ".jpg", ".png", ".svg", ".tif", ".tiff", ".webp"
	};

	/// <summary>Limits for a document opened from a very large folder.</summary>
	const int MaxFiles = 500, MaxFolders = 2000, MaxLevelsUp = 4;

	public static GtkSuggestionKind KindOf(GirCatalog catalog, string className, GirProperty property) => property.Kind switch {
		GirValueKind.String when property.Name == "icon-name" || property.Name.EndsWith("-icon-name", StringComparison.Ordinal) => GtkSuggestionKind.IconName,
		GirValueKind.String when property.Name == "file" && catalog.IsA(className, "GtkImage") => GtkSuggestionKind.ImageFile,
		GirValueKind.String when property.Name == "resource" && catalog.IsA(className, "GtkImage") => GtkSuggestionKind.ImageResource,
		// GtkBuilder loads a paintable from a file or resource://. A Gio.File is an image only for a picture (GtkVideo has one too).
		GirValueKind.Path when property.TypeName is "Gdk.Paintable" or "Gdk.Texture" || property.Name == "file" && catalog.IsA(className, "GtkPicture") => GtkSuggestionKind.ImageFileOrResource,
		_ => GtkSuggestionKind.None
	};

	/// <summary>The images of the document's project (the nearest folder above it with a project file, otherwise the
	/// document's own folder), relative to the document as GtkBuilder resolves them.</summary>
	public static IReadOnlyList<string> ImageFiles(string? uiFileName)
	{
		if (FolderOf(uiFileName) is not { } folder) return Array.Empty<string>();
		var files = new List<string>();
		// The document's own folder first, so the limits never cost the images beside it.
		var pending = new Queue<string>();
		var seen = new HashSet<string>(StringComparer.Ordinal) { folder };
		pending.Enqueue(folder);
		if (ProjectFolder(folder) is { } project && seen.Add(project)) pending.Enqueue(project);
		for (var visited = 0; pending.Count > 0 && visited < MaxFolders && files.Count < MaxFiles; visited++) {
			var current = pending.Dequeue();
			try {
				files.AddRange(Directory.EnumerateFiles(current).Where(IsImage).Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/')));
				foreach (var child in new DirectoryInfo(current).EnumerateDirectories())
					// Build output, hidden folders and links, which can lead back up.
					if (child.Name is not ("bin" or "obj" or "node_modules") && child.Name[0] != '.' && child.LinkTarget == null && seen.Add(child.FullName)) pending.Enqueue(child.FullName);
			} catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
		}
		return files.Order(StringComparer.OrdinalIgnoreCase).Take(MaxFiles).ToList();
	}

	/// <summary>The paths under which the manifests beside the document publish images.</summary>
	public static IReadOnlyList<string> ImageResources(string? uiFileName)
	{
		if (FolderOf(uiFileName) is not { } folder) return Array.Empty<string>();
		var paths = new List<string>();
		foreach (var manifest in Directory.EnumerateFiles(folder, "*.gresource.xml")) {
			try {
				foreach (var file in XDocument.Load(manifest).Descendants("file")) {
					var name = ((string?)file.Attribute("alias") ?? file.Value).Trim();
					var prefix = ((string?)file.Parent?.Attribute("prefix") ?? "").Trim().Trim('/');
					if (name.Length > 0 && IsImage(name)) paths.Add((prefix.Length > 0 ? "/" + prefix : "") + "/" + name.TrimStart('/'));
				}
			} catch (Exception exception) when (exception is XmlException or IOException or UnauthorizedAccessException) { }   // the preview reports it
		}
		return paths.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
	}

	static bool IsImage(string path) => ImageExtensions.Contains(Path.GetExtension(path));

	static string? FolderOf(string? uiFileName)
		=> string.IsNullOrWhiteSpace(uiFileName) || Path.GetDirectoryName(Path.GetFullPath(uiFileName)) is not { } folder || !Directory.Exists(folder) ? null : folder;

	static string? ProjectFolder(string folder)
	{
		var current = folder;
		for (var level = 0; current != null && level <= MaxLevelsUp; level++, current = Path.GetDirectoryName(current)) {
			try { if (Directory.EnumerateFiles(current, "*.*proj").Any()) return current; }
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
		}
		return null;
	}
}

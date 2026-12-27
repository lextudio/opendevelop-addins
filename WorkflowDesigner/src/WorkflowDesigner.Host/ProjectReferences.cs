using System.Activities;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ICSharpCode.SharpDevelop.Designer.Remote;
using Microsoft.CodeAnalysis;

namespace ICSharpCode.WorkflowDesigner.Host;

/// <summary>The metadata that a workflow's expressions are checked against: the reference pack of the
/// project's target framework, the project's own output and CoreWF. Everything is read as metadata;
/// nothing is loaded, so checking an expression never runs project code.</summary>
sealed class ProjectReferences
{
	static readonly Dictionary<string, (DateTime Stamp, AssemblyName? Name, MetadataReference? Reference)> files = new(StringComparer.OrdinalIgnoreCase);
	static readonly AsyncLocal<ProjectReferences?> current = new();

	readonly Dictionary<string, (AssemblyName Name, MetadataReference Reference)> assemblies = new(StringComparer.OrdinalIgnoreCase);

	static ProjectReferences() => DesignTimeMetadataReferences.HostReferences = () => current.Value?.ToReferenceSet();

	ProjectReferences() { }

	public IEnumerable<MetadataReference> Metadata => assemblies.Values.Select(assembly => assembly.Reference);

	/// <summary>The set of the document that is being checked, see <see cref="Use"/>.</summary>
	public static ProjectReferences Current => current.Value ?? For(new DesignerDocumentSnapshot());

	/// <summary>The folder of the reference pack in use, or empty when none is installed for the
	/// target framework and the designer host's own framework is used instead.</summary>
	public string FrameworkDirectory { get; private init; } = "";

	public static ProjectReferences For(DesignerDocumentSnapshot snapshot)
	{
		var framework = FindReferencePack("Microsoft.NETCore.App.Ref", snapshot.TargetFramework);
		var result = new ProjectReferences { FrameworkDirectory = framework ?? "" };
		var trusted = ((AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string)?.Split(Path.PathSeparator) ?? Array.Empty<string>()).Where(File.Exists).ToArray();
		if (framework == null) {
			foreach (var path in trusted) result.Add(path);
		} else {
			foreach (var path in Directory.EnumerateFiles(framework, "*.dll")) result.Add(path);
			if (snapshot.TargetFramework.Contains("-windows", StringComparison.OrdinalIgnoreCase) && FindReferencePack("Microsoft.WindowsDesktop.App.Ref", snapshot.TargetFramework) is { } desktop)
				foreach (var path in Directory.EnumerateFiles(desktop, "*.dll")) result.Add(path);
		}
		foreach (var path in snapshot.ReferencedAssemblyPaths.Append(snapshot.ProjectAssemblyPath)) result.Add(path);
		// The code that CoreWF generates around an expression names CoreWF's own types, also when the
		// project has not been built yet or does not copy CoreWF to its output.
		if (framework != null)
			foreach (var assembly in new[] { typeof(Activity).Assembly, typeof(Microsoft.CSharp.Activities.CSharpValue<>).Assembly, typeof(System.Xaml.XamlServices).Assembly }.Distinct())
				if (!result.assemblies.ContainsKey(assembly.GetName().Name!)) result.Add(assembly.Location);
		return result;
	}

	/// <summary>Makes the engine and CoreWF's own validation use this set until the returned object is disposed. It
	/// flows with the execution context, so a workflow run at the same time is not affected.</summary>
	public IDisposable Use()
	{
		var previous = current.Value;
		current.Value = this;
		return new Restore(previous);
	}

	DesignTimeReferenceSet ToReferenceSet() => new(
		assemblies.Values.Select(assembly => assembly.Name).ToArray(),
		name => name.Name != null && assemblies.TryGetValue(name.Name, out var assembly) ? assembly.Reference : null!);

	void Add(string path)
	{
		var (name, reference) = Read(path);
		if (name?.Name == null || reference == null) return;
		// A package in the project's output can carry a newer copy of a framework assembly.
		if (assemblies.TryGetValue(name.Name, out var existing) && existing.Name.Version >= name.Version) return;
		assemblies[name.Name] = (name, reference);
	}

	/// <summary>One reference object per unchanged file: CoreWF and Roslyn both cache by it. The bytes are
	/// copied, so a build can replace the file at any time.</summary>
	static (AssemblyName? Name, MetadataReference? Reference) Read(string path)
	{
		if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return (null, null);
		lock (files) {
			var stamp = File.GetLastWriteTimeUtc(path);
			if (files.TryGetValue(path, out var cached) && cached.Stamp == stamp) return (cached.Name, cached.Reference);
			AssemblyName? name = null;
			MetadataReference? reference = null;
			try {
				name = AssemblyName.GetAssemblyName(path);
				reference = MetadataReference.CreateFromImage(File.ReadAllBytes(path), filePath: path);
			} catch (Exception exception) when (exception is BadImageFormatException or IOException or UnauthorizedAccessException) {
				// Native libraries sit beside managed ones, and a build may be writing the file. Only the
				// former is worth remembering.
				if (exception is not BadImageFormatException) return (null, null);
			}
			files[path] = (stamp, name, reference);
			return (name, reference);
		}
	}

	internal static string? FindReferencePack(string pack, string? targetFramework)
	{
		var match = Regex.Match(targetFramework ?? "", @"^net(\d+)\.(\d+)(-|$)", RegexOptions.IgnoreCase);
		if (!match.Success || int.Parse(match.Groups[1].Value) < 5) return null;
		var version = match.Groups[1].Value + "." + match.Groups[2].Value;
		// <root>/shared/Microsoft.NETCore.App/<version>/ is the folder the host's runtime was started from.
		var runtime = Path.TrimEndingDirectorySeparator(RuntimeEnvironment.GetRuntimeDirectory());
		var dotnetRoot = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
		var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
		if (string.IsNullOrEmpty(packages)) packages = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
		return new[] { Path.Combine(dotnetRoot, "packs", pack), Path.Combine(packages, pack.ToLowerInvariant()) }
			.Where(Directory.Exists).SelectMany(Directory.EnumerateDirectories)
			.Select(directory => (Directory: Path.Combine(directory, "ref", "net" + version), Name: Path.GetFileName(directory)))
			.Where(candidate => candidate.Name.StartsWith(version + ".", StringComparison.Ordinal) && Directory.Exists(candidate.Directory))
			// A release before any preview, then the highest patch.
			.OrderBy(candidate => candidate.Name.Contains('-'))
			.ThenByDescending(candidate => Version.TryParse(candidate.Name.Split('-')[0], out var parsed) ? parsed : new Version())
			.Select(candidate => candidate.Directory).FirstOrDefault();
	}

	sealed class Restore(ProjectReferences? previous) : IDisposable
	{
		public void Dispose() => current.Value = previous;
	}
}

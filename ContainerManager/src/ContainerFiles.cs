using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ICSharpCode.ContainerManager
{
	/// <summary>An image or a Compose service a Dockerfile or Compose file names.</summary>
	/// <param name="Start">Where the name starts in the text.</param>
	/// <param name="Service">The Compose service's key; null for an image a Dockerfile names.</param>
	/// <param name="IsService">True for the service itself, false for the image on its line.</param>
	/// <param name="Image">The image with its variables filled in; null when a service has none, or a variable has no value.</param>
	/// <param name="ContainerName">The name a new container of the service gets.</param>
	/// <param name="ContainerNames">What the service's containers may be called, as a regular expression over the whole name.</param>
	public sealed record ContainerReference(int Start, int Length, string? Service, bool IsService, string? Image)
	{
		public string? ContainerName { get; init; }
		public string? ContainerNames { get; init; }
		/// <summary>The short forms only ("8080:80"), as the New Container form takes them.</summary>
		public IReadOnlyList<string> Ports { get; init; } = Array.Empty<string>();
		public IReadOnlyList<string> Environment { get; init; } = Array.Empty<string>();
		public IReadOnlyList<string> Volumes { get; init; } = Array.Empty<string>();
	}

	/// <summary>Finds the images and services in Dockerfiles and Compose files. It reads what those files usually look like, not all of YAML.</summary>
	public static class ContainerFiles
	{
		static readonly Regex dockerfile = new(DockerfileLanguage.PathPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		static readonly Regex compose = new(@"(^|[\\/])(docker-)?compose([.-][^\\/]*)?\.ya?ml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

		public static bool IsDockerfile(string path) => dockerfile.IsMatch(path);
		public static bool IsCompose(string path) => compose.IsMatch(path);

		/// <param name="environment">The value of a variable of a Compose file (its .env file); null for none.</param>
		public static IReadOnlyList<ContainerReference> Find(string path, string text, Func<string, string?>? environment = null)
			=> IsDockerfile(path) ? FindInDockerfile(text)
				: IsCompose(path) ? FindInCompose(text, Path.GetDirectoryName(path) ?? "", environment ?? (_ => null))
				: Array.Empty<ContainerReference>();

		static readonly Regex arg = new(@"^\s*ARG\s+(\w+)(?:=(\S*))?", RegexOptions.IgnoreCase);
		static readonly Regex from = new(@"^\s*FROM\s+(?:--\S+\s+)*(?<image>[^\s#]+)(?:\s+AS\s+(?<stage>\S+))?", RegexOptions.IgnoreCase);

		static IReadOnlyList<ContainerReference> FindInDockerfile(string text)
		{
			var found = new List<ContainerReference>();
			var arguments = new Dictionary<string, string?>(StringComparer.Ordinal);
			var stages = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "scratch" };
			bool continued = false, inStage = false;
			foreach (var (start, line) in Lines(text)) {
				bool instruction = !continued;
				string trimmed = line.TrimEnd();
				// A comment between continued lines does not end the instruction.
				if (!trimmed.TrimStart().StartsWith('#'))
					continued = trimmed.EndsWith('\\');
				if (!instruction)
					continue;
				// Only the arguments before the first stage reach FROM lines.
				if (!inStage && arg.Match(line) is { Success: true } a) {
					arguments[a.Groups[1].Value] = a.Groups[2].Success ? a.Groups[2].Value.Trim('"', '\'') : null;
				} else if (from.Match(line) is { Success: true } f) {
					inStage = true;
					var name = f.Groups["image"];
					string? image = Expand(name.Value.Trim('"', '\''), v => arguments.GetValueOrDefault(v));
					if (image != null && !stages.Contains(image))
						found.Add(new ContainerReference(start + name.Index, name.Length, null, false, image));
					if (f.Groups["stage"].Success)
						stages.Add(f.Groups["stage"].Value);
				}
			}
			return found;
		}

		static readonly Regex entry = new(@"^(?<indent> *)(?<key>""[^""]*""|'[^']*'|[^\s#:'""-][^:#]*?)\s*:(?:\s+(?<value>.*))?$");

		static IReadOnlyList<ContainerReference> FindInCompose(string text, string directory, Func<string, string?> environment)
		{
			var found = new List<ContainerReference>();
			string project = Path.GetFileName(directory);
			var services = new List<ServiceEntry>();
			ServiceEntry? service = null;
			string? list = null;
			bool inServices = false;
			int serviceIndent = -1, keyIndent = -1;
			foreach (var (start, line) in Lines(text)) {
				string trimmed = line.Trim();
				if (trimmed.Length == 0 || trimmed[0] == '#')
					continue;
				int indent = line.Length - line.TrimStart(' ').Length;
				var match = entry.Match(line.TrimEnd());
				if (indent == 0) {
					service = null;
					inServices = match.Success && Unquote(match.Groups["key"].Value) == "services";
					serviceIndent = -1;
					if (match.Success && match.Groups["key"].Value == "name" && Expand(Scalar(match.Groups["value"].Value), environment) is { Length: > 0 } name)
						project = name;
					continue;
				}
				if (!inServices)
					continue;
				if (serviceIndent < 0)
					serviceIndent = indent;
				if (indent <= serviceIndent) {
					service = null;
					list = null;
					keyIndent = -1;
					if (match.Success) {
						var key = match.Groups["key"];
						services.Add(service = new ServiceEntry(Unquote(key.Value), start + key.Index, key.Length));
					}
					continue;
				}
				if (service == null)
					continue;
				if (keyIndent < 0)
					keyIndent = indent;
				if (indent == keyIndent && match.Success) {
					var key = match.Groups["key"].Value;
					var value = match.Groups["value"];
					string scalar = Scalar(value.Value);
					list = scalar.Length == 0 ? key : null;
					if (key == "image" && scalar.Length > 0) {
						service.Image = Expand(scalar, environment);
						service.ImageStart = start + value.Index;
						service.ImageLength = value.Value.StartsWith('"') || value.Value.StartsWith('\'') ? scalar.Length + 2 : scalar.Length;
					} else if (key == "container_name") {
						service.ContainerName = Expand(scalar, environment);
					}
				} else if (list is "ports" or "environment" or "volumes") {
					// "- 8080:80" or, for the environment, "KEY: value". The long forms are left out.
					string? item = trimmed.StartsWith("- ", StringComparison.Ordinal) ? Scalar(trimmed[2..].Trim())
						: list == "environment" && match.Success ? Unquote(match.Groups["key"].Value) + "=" + Scalar(match.Groups["value"].Value) : null;
					if (item == null || Expand(item, environment) is not { Length: > 0 } expanded)
						continue;
					if (list == "environment" && expanded.Contains('='))
						service.Environment.Add(expanded);
					else if (list == "ports" && Regex.IsMatch(expanded, @"^[\d.:]*\d(/\w+)?$"))
						service.Ports.Add(expanded);
					else if (list == "volumes" && Regex.IsMatch(expanded, "^[^:]+:/"))
						service.Volumes.Add(HostPath(expanded[..expanded.IndexOf(':')], directory) + expanded[expanded.IndexOf(':')..]);
				}
			}

			// Compose names a project after its folder, in lower case and without other characters.
			project = Regex.Replace(project.ToLowerInvariant(), "[^a-z0-9_-]", "").TrimStart('_', '-');
			string prefix = project.Length > 0 ? project + "-" : "";
			foreach (var s in services) {
				found.Add(new ContainerReference(s.Start, s.Length, s.Name, true, s.Image) {
					ContainerName = s.ContainerName ?? $"{prefix}{s.Name}-1",
					ContainerNames = s.ContainerName != null ? "^" + Regex.Escape(s.ContainerName) + "$"
						: $"^{(prefix.Length > 0 ? Regex.Escape(project) + "[-_]" : "")}{Regex.Escape(s.Name)}([-_][0-9]+)?$",
					Ports = s.Ports, Environment = s.Environment, Volumes = s.Volumes,
				});
				if (s.Image != null)
					found.Add(new ContainerReference(s.ImageStart, s.ImageLength, s.Name, false, s.Image));
			}
			return found;
		}

		/// <summary>The source of a bind mount as a full path: Compose takes a relative one from the file's folder. The name of a volume stays.</summary>
		static string HostPath(string source, string directory)
		{
			if (source == "~" || source.StartsWith("~/", StringComparison.Ordinal))
				return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + source[1..];
			return source is "." or ".." || source.StartsWith("./", StringComparison.Ordinal) || source.StartsWith("../", StringComparison.Ordinal)
				? Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(directory.Length > 0 ? directory : ".", source))) : source;
		}

		sealed class ServiceEntry(string name, int start, int length)
		{
			public string Name => name;
			public int Start => start;
			public int Length => length;
			public string? Image, ContainerName;
			public int ImageStart, ImageLength;
			public List<string> Ports = new(), Environment = new(), Volumes = new();
		}

		static IEnumerable<(int Start, string Line)> Lines(string text)
		{
			for (int start = 0; start < text.Length;) {
				int end = text.IndexOf('\n', start);
				if (end < 0)
					end = text.Length;
				yield return (start, text[start..end].TrimEnd('\r'));
				start = end + 1;
			}
		}

		static string Unquote(string value) => value.Length > 1 && value[0] is '"' or '\'' && value[^1] == value[0] ? value[1..^1] : value;

		/// <summary>A YAML value without its quotes or the comment after it.</summary>
		static string Scalar(string value)
		{
			value = value.Trim();
			if (value.Length > 0 && value[0] is '"' or '\'') {
				int end = value.IndexOf(value[0], 1);
				return end > 0 ? value[1..end] : value;
			}
			int comment = value.StartsWith('#') ? 0 : value.IndexOf(" #", StringComparison.Ordinal);
			return comment >= 0 ? value[..comment].TrimEnd() : value;
		}

		static readonly Regex variable = new(@"\$(?:(?<dollar>\$)|\{(?<name>\w+)(?::?[-](?<default>[^}]*))?\}|(?<name>\w+)|(?<unknown>\{))");

		/// <summary>Fills in $NAME, ${NAME} and ${NAME:-default}, and turns $$ into $; null when a variable has neither a value nor a default.</summary>
		static string? Expand(string value, Func<string, string?> lookup)
		{
			bool known = true;
			string expanded = variable.Replace(value, m => {
				if (m.Groups["dollar"].Success)
					return "$";
				if (!m.Groups["unknown"].Success && lookup(m.Groups["name"].Value) is { Length: > 0 } found)
					return found;
				if (m.Groups["default"].Success)
					return m.Groups["default"].Value;
				known = false;
				return "";
			});
			return known ? expanded : null;
		}

		/// <summary>The KEY=value lines of the .env file in <paramref name="directory"/>, which Compose reads its variables from.</summary>
		public static Func<string, string?> DotEnv(string directory)
		{
			var values = new Dictionary<string, string>(StringComparer.Ordinal);
			try {
				string file = Path.Combine(directory, ".env");
				if (File.Exists(file))
					foreach (string line in File.ReadLines(file))
						if (Regex.Match(line, @"^\s*(?:export\s+)?(\w+)\s*=\s*(.*)$") is { Success: true } m)
							values[m.Groups[1].Value] = Scalar(m.Groups[2].Value);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
				// Without it, only the variables with a default have a value.
			}
			return name => values.GetValueOrDefault(name);
		}

		/// <summary>The full form of an image name, so "nginx" and "docker.io/library/nginx:latest" compare equal.</summary>
		public static string Normalize(string image)
		{
			string name = image.Trim();
			int slash = name.IndexOf('/');
			string registry = slash < 0 ? "" : name[..slash];
			if (registry is "index.docker.io" or "registry-1.docker.io")
				name = "docker.io" + name[slash..];
			else if (slash < 0 || !(registry.Contains('.') || registry.Contains(':') || registry == "localhost"))
				name = "docker.io/" + (slash < 0 ? "library/" : "") + name;
			if (!name.Contains('@') && name.LastIndexOf(':') < name.LastIndexOf('/'))
				name += ":latest";
			return name;
		}
	}
}

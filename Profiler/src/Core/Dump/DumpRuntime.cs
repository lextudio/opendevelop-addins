using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Runtime;

namespace OpenDevelop.Profiler.Dump;

/// <summary>Opens the runtime of a memory dump.</summary>
static class DumpRuntime
{
    /// <summary>ClrMD downloads the data access library on Windows. Elsewhere it neither downloads it nor takes it from the
    /// path the dump names, because a dump from somebody else could name any library. So the library comes from a .NET
    /// installed on this machine whose runtime is the very build in the dump.</summary>
    public static ClrRuntime Open(ClrInfo clr)
    {
        if (OperatingSystem.IsWindows())
            return clr.CreateRuntime();
        var library = InstalledLibrary(clr.ModuleInfo, InstallRoots());
        // The build is compared above; ClrMD could compare only the version.
        return library == null ? clr.CreateRuntime() : clr.CreateRuntime(library, ignoreMismatch: true);
    }

    /// <summary>The data access library beside the installed runtime with the build id of <paramref name="runtime"/>, or null.</summary>
    static string? InstalledLibrary(ModuleInfo runtime, IEnumerable<string> roots)
    {
        if (runtime.BuildId.IsDefaultOrEmpty)
            return null;
        var extension = OperatingSystem.IsMacOS() ? ".dylib" : ".so";
        var buildId = runtime.BuildId.ToArray();
        foreach (var root in roots)
        {
            var shared = Path.Combine(root, "shared", "Microsoft.NETCore.App");
            if (!Directory.Exists(shared))
                continue;
            foreach (var version in Directory.EnumerateDirectories(shared).OrderByDescending(directory => directory == Path.GetDirectoryName(runtime.FileName)))
            {
                var coreclr = Path.Combine(version, "libcoreclr" + extension);
                var library = Path.Combine(version, "libmscordaccore" + extension);
                // The id is a unique byte string near the start of the file: a note in ELF, LC_UUID in Mach-O.
                if (File.Exists(coreclr) && File.Exists(library) && File.ReadAllBytes(coreclr).AsSpan().IndexOf(buildId) >= 0)
                    return library;
            }
        }
        return null;
    }

    static IEnumerable<string> InstallRoots()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new[] {
            Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")),
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            home.Length == 0 ? null : Path.Combine(home, ".dotnet"),
            "/usr/lib/dotnet", "/usr/share/dotnet", "/usr/lib64/dotnet", "/usr/local/share/dotnet",
        };
        return roots.OfType<string>().Where(root => root.Length > 0).Select(root => Path.TrimEndingDirectorySeparator(root)).Distinct(StringComparer.Ordinal);
    }
}

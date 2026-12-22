using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ICSharpCode.ContainerManager
{
	/// <summary>
	/// P/Invoke declarations for <c>wslcsdk.dll</c> from the Microsoft.WSL.Containers package, written from its <c>wslcsdk.h</c> (3.0.5).
	/// Settings structs are opaque in the header; only their size and 8-byte alignment matter. Written with <c>LibraryImport</c> (source-generated, AOT friendly): every struct is blittable and strings inside structs or arrays are allocated by the caller. Strings are UTF-8 (<c>PCSTR</c>) or UTF-16 (<c>PCWSTR</c>).
	/// Windows only: nothing here is touched on other platforms. Every call returns an HRESULT; <see cref="WslcSdkBinding"/> checks them.
	/// </summary>
	internal static partial class WslcNative
	{
		const string Lib = "wslcsdk";

		static WslcNative()
		{
			// The payload is AnyCPU: the matching native library sits in x64\ or arm64\ beside this assembly.
			NativeLibrary.SetDllImportResolver(typeof(WslcNative).Assembly, (name, assembly, path) => {
				if (name != Lib)
					return IntPtr.Zero;
				var dir = Path.GetDirectoryName(assembly.Location) ?? "";
				var arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
				var candidate = Path.Combine(dir, arch, "wslcsdk.dll");
				return File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle) ? handle : IntPtr.Zero;
			});
		}

		[StructLayout(LayoutKind.Explicit, Size = 80)] internal struct SessionSettings { [FieldOffset(0)] long a; }
		[StructLayout(LayoutKind.Explicit, Size = 152)] internal struct ContainerSettings { [FieldOffset(0)] long a; }
		[StructLayout(LayoutKind.Explicit, Size = 72)] internal struct ProcessSettings { [FieldOffset(0)] long a; }

		[StructLayout(LayoutKind.Sequential)]
		internal struct PortMapping
		{
			public ushort WindowsPort;
			public ushort ContainerPort;
			public int Protocol; // 0 TCP, 1 UDP
			public IntPtr WindowsAddress; // null: default binding address
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct Volume
		{
			public IntPtr WindowsPath; // PCWSTR, allocated by the caller
			public IntPtr ContainerPath; // PCSTR (UTF-8), allocated by the caller
			public int ReadOnly; // BOOL
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct PullImageOptions
		{
			public IntPtr Uri; // PCSTR (UTF-8), allocated by the caller
			public IntPtr ProgressCallback;
			public IntPtr ProgressCallbackContext;
			public IntPtr RegistryAuth; // PCSTR (UTF-8) or null
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct Version { public uint Major, Minor, Revision; }

		// Layout of WslcImageInfo: CHAR name[256]; uint8_t sha256[32]; int64_t sizeBytes; uint64_t createdUnixTime;
		internal const int ImageInfoSize = 304;
		internal const int ImageInfoSizeOffset = 288;

		internal const int NetworkingModeBridged = 1;
		/// <summary>HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS): WslcCreateSession with the name of a live session (the SDK cannot attach to one).</summary>
		internal const int AlreadyExists = unchecked((int)0x800700B7);
		internal const int SignalKill = 9, SignalTerm = 15;
		internal const int ContainerIdBufferSize = 65;

		// The SDK does not copy what the Init*/Set* calls give it: the settings structs keep the caller's pointers (strings, arrays
		// and the init process settings) until WslcCreateSession/WslcCreateContainer reads them (WslcsdkPrivate.h in microsoft/WSL).
		// So those parameters are IntPtr to unmanaged memory the caller keeps alive across the create call, never marshalled
		// strings or arrays, which the generated stubs free or unpin as soon as the Set call returns.
		[LibraryImport(Lib)] internal static partial int WslcInitSessionSettings(IntPtr name, IntPtr storagePath, out SessionSettings settings);
		[LibraryImport(Lib)] internal static partial int WslcCreateSession(ref SessionSettings settings, out IntPtr session, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcTerminateSession(IntPtr session);
		[LibraryImport(Lib)] internal static partial int WslcReleaseSession(IntPtr session);

		[LibraryImport(Lib)] internal static partial int WslcInitContainerSettings(IntPtr imageName, out ContainerSettings settings);
		[LibraryImport(Lib)] internal static partial int WslcSetContainerSettingsName(ref ContainerSettings settings, IntPtr name);
		[LibraryImport(Lib)] internal static partial int WslcSetContainerSettingsInitProcess(ref ContainerSettings settings, ref ProcessSettings process);
		[LibraryImport(Lib)] internal static partial int WslcSetContainerSettingsNetworkingMode(ref ContainerSettings settings, int mode);
		[LibraryImport(Lib)] internal static partial int WslcSetContainerSettingsPortMappings(ref ContainerSettings settings, IntPtr ports, uint count);
		[LibraryImport(Lib)] internal static partial int WslcSetContainerSettingsVolumes(ref ContainerSettings settings, IntPtr volumes, uint count);
		[LibraryImport(Lib)] internal static partial int WslcCreateContainer(IntPtr session, ref ContainerSettings settings, out IntPtr container, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcOpenContainer(IntPtr session, [MarshalAs(UnmanagedType.LPUTF8Str)] string nameOrId, out IntPtr container, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcStartContainer(IntPtr container, int flags, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcStopContainer(IntPtr container, int signal, uint timeoutSeconds, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcDeleteContainer(IntPtr container, int flags, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcInspectContainer(IntPtr container, out IntPtr inspectData);
		[LibraryImport(Lib)] internal static partial int WslcGetContainerID(IntPtr container, [Out] byte[] containerId);
		[LibraryImport(Lib)] internal static partial int WslcReleaseContainer(IntPtr container);

		[LibraryImport(Lib)] internal static partial int WslcInitProcessSettings(out ProcessSettings settings);
		[LibraryImport(Lib)] internal static partial int WslcSetProcessSettingsCmdLine(ref ProcessSettings settings, IntPtr argv, UIntPtr argc);
		[LibraryImport(Lib)] internal static partial int WslcSetProcessSettingsEnvVariables(ref ProcessSettings settings, IntPtr keyValues, UIntPtr argc);

		[LibraryImport(Lib)] internal static partial int WslcPullSessionImage(IntPtr session, ref PullImageOptions options, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcDeleteSessionImage(IntPtr session, [MarshalAs(UnmanagedType.LPUTF8Str)] string nameOrId, out IntPtr errorMessage);
		[LibraryImport(Lib)] internal static partial int WslcListSessionImages(IntPtr session, out IntPtr images, out uint count);

		[LibraryImport(Lib)] internal static partial int WslcGetMissingComponents(out int missing);
		[LibraryImport(Lib)] internal static partial int WslcGetVersion(out Version version);

	}
}

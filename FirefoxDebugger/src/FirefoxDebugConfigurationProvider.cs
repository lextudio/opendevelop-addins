// Copyright (c) LeXtudio. Licensed under the MIT license.

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Shell;

namespace OpenDevelop.FirefoxDebugger
{
	/// <summary>
	/// F5 on a <c>"type": "firefox"</c> launch.json configuration: runs the vendored firefox-debugadapter with Node and debugs
	/// the page in a Firefox-family browser it starts with a temporary profile, beside a browser the user has open. Stop
	/// ends the session and closes that browser.
	/// </summary>
	[Contribution]
	public sealed class FirefoxDebugConfigurationProvider : DebugConfigurationProvider
	{
		public override DebugConfigurationProviderConfiguration DebugConfigurationProviderConfiguration => new(FirefoxLaunch.Type);

		/// <summary>The adapter's folder: beside the add-in's assembly.</summary>
		public static string PayloadFolder => Path.Combine(Path.GetDirectoryName(typeof(FirefoxDebugConfigurationProvider).Assembly.Location)!, "FirefoxDebugAdapter");

		public override Task LaunchAsync(DebugConfigurationContext context, CancellationToken cancellationToken)
		{
			var launch = FirefoxLaunch.Create(context, PayloadFolder, NodeLocator.FindNode(), FirefoxExecutableLocator.FindInstalled(), FreePort());
			return Extensibility.Shell().StartDebugAdapterAsync(launch, cancellationToken);
		}

		/// <summary>A free loopback port for the browser's debugger server.</summary>
		public static int FreePort()
		{
			using var listener = new TcpListener(IPAddress.Loopback, 0);
			listener.Start();
			return ((IPEndPoint)listener.LocalEndpoint).Port;
		}
	}
}

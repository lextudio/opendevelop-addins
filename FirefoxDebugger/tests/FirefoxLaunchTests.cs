// Copyright (c) LeXtudio. Licensed under the MIT license.

using System.Text.Json.Nodes;
using OpenDevelop.Extensibility.Shell;
using OpenDevelop.FirefoxDebugger;
using Xunit;

namespace FirefoxDebugger.Tests;

public sealed class FirefoxLaunchTests : IDisposable
{
	readonly string root = Directory.CreateTempSubdirectory("FirefoxLaunch-").FullName;
	readonly string payload;
	readonly string node;

	public FirefoxLaunchTests()
	{
		payload = Directory.CreateDirectory(Path.Combine(root, "payload")).FullName;
		File.WriteAllText(Path.Combine(payload, FirefoxLaunch.AdapterScript), "");
		node = Path.Combine(root, "node");
		File.WriteAllText(node, "");
	}

	public void Dispose()
	{
		try { Directory.Delete(root, true); } catch (IOException) { }
	}

	// What the IDE gives the provider: the whole entry, variables already expanded.
	DebugConfigurationContext Context(string configuration, string request = "launch")
		=> new(root, "Page", "firefox", request, configuration);

	[Fact]
	public void AFilePage_StartsTheAdapterWithNode_AndPassesTheWholeEntry()
	{
		var launch = FirefoxLaunch.Create(Context("""
			{ "type": "firefox", "request": "launch", "name": "Page", "file": "site/index.html", "webRoot": "ignored",
			  "pathMappings": [ { "url": "http://x/", "path": "/p" } ], "reloadOnChange": { "watch": "**/*.js" } }
			"""), payload, node, "/browsers/zen", 6123);
		Assert.Equal((node, "firefox", "launch", "Page"), (launch.Executable, launch.AdapterId, launch.Request, launch.Name));
		Assert.Equal([Path.Combine(payload, FirefoxLaunch.AdapterScript)], launch.Arguments);
		Assert.Equal(payload, launch.WorkingDirectory);
		Assert.Contains(".ts", launch.BreakpointExtensions!);

		var settings = JsonNode.Parse(launch.Configuration)!.AsObject();
		Assert.Equal(Path.Combine(root, "site", "index.html"), (string?)settings["file"]);
		// The adapter refuses a webRoot without a url.
		Assert.False(settings.ContainsKey("webRoot"));
		Assert.Equal(("/browsers/zen", 6123, 30), ((string?)settings["firefoxExecutable"], (int)settings["port"]!, (int)settings["timeout"]!));
		Assert.Equal(("Page", "firefox", "launch"), ((string?)settings["name"], (string?)settings["type"], (string?)settings["request"]));
		Assert.Equal("http://x/", (string?)settings["pathMappings"]![0]!["url"]);
		Assert.Equal("**/*.js", (string?)settings["reloadOnChange"]!["watch"]);
	}

	[Fact]
	public void AUrlPage_GetsTheWorkspaceAsItsWebRoot_UnlessItNamesOne()
	{
		var settings = FirefoxLaunch.AdapterConfiguration(Context("""{ "url": "http://localhost:3000" }"""), "/b/firefox", 1);
		Assert.Equal(root, (string?)settings["webRoot"]);
		settings = FirefoxLaunch.AdapterConfiguration(Context("""{ "url": "http://localhost:3000", "webRoot": "public" }"""), "/b/firefox", 1);
		Assert.Equal(Path.Combine(root, "public"), (string?)settings["webRoot"]);
	}

	[Fact]
	public void TheConfigurationsOwnBrowserPortAndTimeout_Win()
	{
		var settings = FirefoxLaunch.AdapterConfiguration(Context("""
			{ "file": "/p/index.html", "firefoxExecutable": "/mine/firefox", "port": 7000, "timeout": 9 }
			"""), "/located/zen", 1);
		Assert.Equal(("/mine/firefox", 7000, 9), ((string?)settings["firefoxExecutable"], (int)settings["port"]!, (int)settings["timeout"]!));
		// Its own browser is enough when none is installed.
		Assert.Equal("/mine/firefox", (string?)FirefoxLaunch.AdapterConfiguration(Context("""{ "file": "/p/i.html", "firefoxExecutable": "/mine/firefox" }"""), null, 1)["firefoxExecutable"]);
	}

	[Fact]
	public void WhatIsMissing_IsSaid()
	{
		Assert.Contains("\"url\" or a \"file\"", Assert.Throws<InvalidOperationException>(() => FirefoxLaunch.AdapterConfiguration(Context("{}"), "/b", 1)).Message);
		Assert.Contains(FirefoxExecutableLocator.OverrideVariable, Assert.Throws<InvalidOperationException>(() => FirefoxLaunch.AdapterConfiguration(Context("""{ "file": "/i.html" }"""), null, 1)).Message);
		Assert.Contains(NodeLocator.OverrideVariable, Assert.Throws<InvalidOperationException>(() => FirefoxLaunch.Create(Context("""{ "file": "/i.html" }"""), payload, null, "/b", 1)).Message);
		Assert.Contains("missing", Assert.Throws<InvalidOperationException>(() => FirefoxLaunch.Create(Context("""{ "file": "/i.html" }"""), Path.Combine(root, "none"), node, "/b", 1)).Message);
		Assert.Contains("\"launch\"", Assert.Throws<InvalidOperationException>(() => FirefoxLaunch.Create(Context("""{ "url": "http://x" }""", "attach"), payload, node, "/b", 1)).Message);
	}

	[Fact]
	public void FirefoxPath_NamesTheBrowser_AheadOfInstalledOnes()
	{
		string browser = Path.Combine(root, "my-firefox");
		File.WriteAllText(browser, "");
		string? saved = Environment.GetEnvironmentVariable(FirefoxExecutableLocator.OverrideVariable);
		Environment.SetEnvironmentVariable(FirefoxExecutableLocator.OverrideVariable, browser);
		try {
			Assert.Equal(browser, FirefoxExecutableLocator.FindInstalled());
		} finally {
			Environment.SetEnvironmentVariable(FirefoxExecutableLocator.OverrideVariable, saved);
		}
	}

	[Fact]
	public void TheProvider_DebugsTheFirefoxType_WithTheAdapterBesideTheAddIn()
	{
		var provider = (FirefoxDebugConfigurationProvider)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(FirefoxDebugConfigurationProvider));
		Assert.Equal(["firefox"], provider.DebugConfigurationProviderConfiguration.Types);
		Assert.True(File.Exists(Path.Combine(FirefoxDebugConfigurationProvider.PayloadFolder, FirefoxLaunch.AdapterScript)), FirefoxDebugConfigurationProvider.PayloadFolder);
		Assert.True(File.Exists(Path.Combine(FirefoxDebugConfigurationProvider.PayloadFolder, "LICENSE")));
	}
}

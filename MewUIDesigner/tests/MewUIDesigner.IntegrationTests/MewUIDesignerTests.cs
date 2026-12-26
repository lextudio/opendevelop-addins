using System.Text.Json;
using Xunit;

namespace OpenDevelop.IntegrationTests;

[Collection(MewUIDesigner.IntegrationTests.OpenDevelopInstalledAppCollection.Name)]
public sealed class MewUIDesignerTests : IAsyncLifetime, IAsyncDisposable
{
	readonly OpenDevelopAppFixture app;
	readonly string workDir;
	readonly string projectPath;
	readonly string sourcePath;
	readonly string designerPath;
	readonly string settingsSourcePath;

	public MewUIDesignerTests(OpenDevelopAppFixture app)
	{
		this.app = app;
		var addIn = LocateAddInFolder();
		var fixture = Path.Combine(addIn, "tests", "fixtures", "MewUIFixture");
		workDir = Path.Combine(Path.GetTempPath(), "MewUIDesignerTests-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(workDir);
		foreach (var directory in Directory.EnumerateDirectories(fixture, "*", SearchOption.AllDirectories)) {
			if (directory.Contains(Path.DirectorySeparatorChar + "bin") || directory.Contains(Path.DirectorySeparatorChar + "obj")) continue;
			Directory.CreateDirectory(Path.Combine(workDir, Path.GetRelativePath(fixture, directory)));
		}
		foreach (var file in Directory.EnumerateFiles(fixture, "*", SearchOption.AllDirectories)) {
			var relative = Path.GetRelativePath(fixture, file);
			if (relative.StartsWith("bin" + Path.DirectorySeparatorChar) || relative.StartsWith("obj" + Path.DirectorySeparatorChar)) continue;
			var destination = Path.Combine(workDir, relative);
			Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
			File.Copy(file, destination);
		}
		projectPath = Path.Combine(workDir, "MewUIFixture.csproj");
		sourcePath = Path.Combine(workDir, "Windows", "MainWindow.mxaml.cs");
		designerPath = Path.Combine(workDir, "Windows", "MainWindow.mxaml");
		settingsSourcePath = Path.Combine(workDir, "Windows", "SettingsWindow.mxaml");
		File.WriteAllText(Path.Combine(workDir, "Windows", "Orphan.mxaml.cs"), "namespace MewUIFixture; partial class Orphan { }");
	}

	static string LocateAddInFolder()
	{
		var dir = AppContext.BaseDirectory;
		while (dir is not null) {
			if (Directory.Exists(Path.Combine(dir, "tests", "fixtures", "MewUIFixture"))) return dir;
			dir = Path.GetDirectoryName(dir);
		}
		throw new DirectoryNotFoundException("Could not locate the MewUIDesigner folder from " + AppContext.BaseDirectory);
	}

	/// <summary>The nearest NuGet.config at or above the add-in folder: the repository root's since every add-in moved into
	/// a folder of its own (the file name is matched case-insensitively for that move's NuGet.Config).</summary>
	static string LocateNuGetConfig(string addIn)
	{
		for (var dir = addIn; dir is not null; dir = Path.GetDirectoryName(dir))
			foreach (var file in Directory.EnumerateFiles(dir, "*.config"))
				if (string.Equals(Path.GetFileName(file), "NuGet.config", StringComparison.OrdinalIgnoreCase)) return file;
		throw new FileNotFoundException("No NuGet.config at or above " + addIn);
	}

	public async ValueTask InitializeAsync()
	{
		var addIn = LocateAddInFolder();
		var start = new System.Diagnostics.ProcessStartInfo("dotnet") {
			RedirectStandardError = true,
			RedirectStandardOutput = true,
			UseShellExecute = false,
			WorkingDirectory = workDir
		};
		start.ArgumentList.Add("restore");
		start.ArgumentList.Add(projectPath);
		start.ArgumentList.Add("--configfile");
		start.ArgumentList.Add(LocateNuGetConfig(addIn));
		start.ArgumentList.Add("--verbosity");
		start.ArgumentList.Add("quiet");
		using var process = System.Diagnostics.Process.Start(start)!;
		var outputTask = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
		var errorTask = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
		await process.WaitForExitAsync(TestContext.Current.CancellationToken);
		var output = await outputTask;
		var error = await errorTask;
		Assert.True(process.ExitCode == 0, "MewUI designer fixture restore failed:\n" + output + error);
	}

	[Fact]
	public async Task MewUIDesigner_ToolboxCreatesCanvasAndInsertsIntoIt()
	{
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("toolboxItemCount").GetInt32() >= 17, status.ToString());

		var filtered = await app.InvokeAsync("od.mewui-designer.toolbox.filter", "canvas");
		Assert.Equal(1, filtered.GetProperty("itemCount").GetInt32());
		await app.InvokeAsync("od.mewui-designer.toolbox.filter", "");
		var selectedRoot = await app.InvokeAsync("od.mewui-designer.select", "rootPanel");
		Assert.True(selectedRoot.GetProperty("success").GetBoolean(), selectedRoot.ToString());
		var addedCanvas = await app.InvokeAsync("od.mewui-designer.toolbox.insert", "Canvas");
		Assert.True(addedCanvas.GetProperty("success").GetBoolean(), addedCanvas.ToString());
		var selectedCanvas = await app.InvokeAsync("od.mewui-designer.select", "canvas1");
		Assert.True(selectedCanvas.GetProperty("success").GetBoolean(), selectedCanvas.ToString());
		var addedButton = await app.InvokeAsync("od.mewui-designer.toolbox.insert", "Button");
		Assert.True(addedButton.GetProperty("success").GetBoolean(), addedButton.ToString());

		var saved = await app.InvokeAsync("od.file.save", designerPath);
		Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		var mxaml = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.Matches("<Canvas Name=\"canvas1\">\\s*<Button Name=\"button1\" />\\s*</Canvas>", mxaml);
	}

	/// <summary>MewUI layouts are custom evaluated <c>MewUIPage</c> items, rather than Compile or
	/// None. They must still be project files so the Windows folder is navigable in Projects.</summary>
	[Fact]
	public async Task MewUIPageItems_AppearInTheProjectsPad()
	{
		var opened = await app.ReopenSolutionAsync(projectPath);
		Assert.True(opened.GetProperty("success").GetBoolean(), opened.ToString());
		var tree = await app.InvokeAsync("od.solution-tree");
		var project = tree.GetProperty("projects").EnumerateArray()
			.Single(item => item.GetProperty("name").GetString() == "MewUIFixture");
		var files = project.GetProperty("files").EnumerateArray().Select(item => item.GetString()).ToArray();
		Assert.Contains(files, file => file?.EndsWith(Path.Combine("Windows", "MainWindow.mxaml"), StringComparison.OrdinalIgnoreCase) == true);
		Assert.Contains(files, file => file?.EndsWith(Path.Combine("Windows", "SettingsWindow.mxaml"), StringComparison.OrdinalIgnoreCase) == true);
		var browser = await app.InvokeAsync("od.project-browser-state", "MewUIFixture");
		var windows = browser.GetProperty("project").GetProperty("children").EnumerateArray()
			.Single(node => node.GetProperty("name").GetString() == "Windows");
		var mainWindow = windows.GetProperty("children").EnumerateArray()
			.Single(node => node.GetProperty("name").GetString() == "MainWindow.mxaml");
		Assert.Contains(mainWindow.GetProperty("children").EnumerateArray(), node => node.GetProperty("name").GetString() == "MainWindow.mxaml.cs");
		var settingsWindow = windows.GetProperty("children").EnumerateArray()
			.Single(node => node.GetProperty("name").GetString() == "SettingsWindow.mxaml");
		Assert.Contains(settingsWindow.GetProperty("children").EnumerateArray(), node => node.GetProperty("name").GetString() == "SettingsWindow.mxaml.cs");
		Assert.Contains(windows.GetProperty("children").EnumerateArray(), node => node.GetProperty("name").GetString() == "Orphan.mxaml.cs");
	}

	[Fact]
	public async Task MewUIDesigner_ToolboxCreatesNestedTabContent()
	{
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("toolboxItemCount").GetInt32() >= 22, status.ToString());

		foreach (var type in new[] { "GroupBox", "TabControl", "TabItem", "ContentControl", "Separator" }) {
			var filtered = await app.InvokeAsync("od.mewui-designer.toolbox.filter", type);
			Assert.Equal(1, filtered.GetProperty("itemCount").GetInt32());
		}
		await app.InvokeAsync("od.mewui-designer.toolbox.filter", "");
		Assert.True((await app.InvokeAsync("od.mewui-designer.select", "rootPanel")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.mewui-designer.toolbox.insert", "TabControl")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.mewui-designer.select", "tabControl1")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.mewui-designer.toolbox.insert", "TabItem")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.mewui-designer.select", "tabItem1")).GetProperty("success").GetBoolean());
		Assert.True((await app.InvokeAsync("od.mewui-designer.toolbox.insert", "Label")).GetProperty("success").GetBoolean());

		Assert.True((await app.InvokeAsync("od.file.save", designerPath)).GetProperty("success").GetBoolean());
		var mxaml = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.Matches("<TabControl Name=\"tabControl1\">\\s*<TabItem Name=\"tabItem1\">\\s*<Label Name=\"label1\" />\\s*</TabItem>\\s*</TabControl>", mxaml);
	}

	[Fact]
	public async Task MewUIDesigner_SourceBackedEditUndoRedoAndSave()
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host only wires up the macOS and Windows render backends so far.");
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());

		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("active").GetBoolean(), status.ToString());
		Assert.False(status.GetProperty("canUndo").GetBoolean());
		Assert.False(status.GetProperty("canRedo").GetBoolean());
		Assert.True(status.GetProperty("hostProcessId").GetInt32() > 0, "MewUI designer did not start its isolated host: " + status);
		Assert.True(status.GetProperty("toolboxHosted").GetBoolean(), "The real Tools pad did not host the MewUI toolbox: " + status);
		Assert.True(status.GetProperty("toolboxSearchHosted").GetBoolean(), "The visible Toolbox search UI was not mounted: " + status);
		Assert.True(status.GetProperty("outlineHosted").GetBoolean(), "The real Outline pad did not host the MewUI tree: " + status);
		Assert.Equal(status.GetProperty("elementCount").GetInt32(), status.GetProperty("outlineItemCount").GetInt32());
		Assert.True(status.GetProperty("toolboxItemCount").GetInt32() >= 16, status.ToString());
		var filteredTools = await app.InvokeAsync("od.mewui-designer.toolbox.filter", "textbox"); Assert.Equal(2, filteredTools.GetProperty("itemCount").GetInt32()); // TextBox and MultiLineTextBox
		var allTools = await app.InvokeAsync("od.mewui-designer.toolbox.filter", ""); Assert.True(allTools.GetProperty("itemCount").GetInt32() >= 16, allTools.ToString());
		Assert.Equal(4, status.GetProperty("toolbarItemCount").GetInt32());
		Assert.Equal(new[] { "Zoom", "Fit", "Gridlines", "Show Names" }, status.GetProperty("toolbarItems").EnumerateArray().Select(x => x.GetString()).ToArray());
		var zoomed = await app.InvokeAsync("od.mewui-designer.zoom", 1.25); Assert.Equal(1.25, zoomed.GetProperty("zoom").GetDouble());
		var fitted = await app.InvokeAsync("od.mewui-designer.fit"); Assert.True(fitted.GetProperty("measured").GetBoolean(), fitted.ToString()); Assert.InRange(fitted.GetProperty("zoom").GetDouble(), .05, 2);
		var namesShown = await app.InvokeAsync("od.mewui-designer.show-names", true); Assert.True(namesShown.GetProperty("showNames").GetBoolean(), namesShown.ToString());
		var namesHidden = await app.InvokeAsync("od.mewui-designer.show-names", false); Assert.False(namesHidden.GetProperty("showNames").GetBoolean(), namesHidden.ToString());
		// Fit's contract is that the whole frame is visible, margin included - not a particular scale.
		Assert.True(fitted.GetProperty("frameFitsViewport").GetBoolean(), fitted.ToString());
		// The shared DesignerCanvas toolbar's Fit action bypasses the Zoom combo - without syncing
		// it back, the combo kept showing the last manually-picked percentage while the canvas
		// visibly rendered at Fit scale (observed live: combo stuck on "100%").
		status = await app.InvokeAsync("od.mewui-designer.status"); Assert.Equal(0, status.GetProperty("zoomComboSelectedIndex").GetInt32());
		var gridOn = await app.InvokeAsync("od.mewui-designer.gridlines", true); Assert.True(gridOn.GetProperty("gridlines").GetBoolean());
		status = await app.InvokeAsync("od.mewui-designer.status"); Assert.True(status.GetProperty("gridlines").GetBoolean());
		var gridOff = await app.InvokeAsync("od.mewui-designer.gridlines", false); Assert.False(gridOff.GetProperty("gridlines").GetBoolean());
		// Window + rootPanel + heading + toolRow + 3 toolbar buttons + nameBox + notificationsCheck
		// + statusList + statusBar + statusText.
		Assert.True(status.GetProperty("elementCount").GetInt32() == 12, "elementCount=" + status.GetProperty("elementCount") + " status=" + status);

		var selected = await app.InvokeAsync("od.mewui-designer.select", "rootPanel");
		Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
		// Orientation is absent in the fixture. The StackPanel fallback must surface the catalogue's
		// finite enum choices through the real Properties pad and write the source token.
		var orientation = await app.InvokeAsync("od.mewui-designer.properties.edit", "Orientation", "Horizontal");
		Assert.True(orientation.GetProperty("success").GetBoolean(), orientation.ToString());
		var rejectedOrientation = await app.InvokeAsync("od.mewui-designer.properties.edit", "Orientation", "Diagonal");
		Assert.False(rejectedOrientation.GetProperty("success").GetBoolean(), rejectedOrientation.ToString());
		var propertySelection = await app.InvokeAsync("od.mewui-designer.select", "heading");
		Assert.True(propertySelection.GetProperty("success").GetBoolean(), propertySelection.ToString());
		Assert.Contains("ContributedDesignerPropertyAdapter", propertySelection.GetProperty("propertyPadSelectedType").GetString());
		// Margin is absent from the fixture's Label markup. The MewUI snapshot only publishes
		// authored attributes, so this exercises the adapter's fundamental-property fallback via
		// the real shared Properties pad rather than the direct source mutation action.
		var addedMargin = await app.InvokeAsync("od.mewui-designer.properties.edit", "Margin", "4");
		Assert.True(addedMargin.GetProperty("success").GetBoolean(), addedMargin.ToString());
		var multi = await app.InvokeAsync("od.mewui-designer.multi-select", "heading,nameBox"); Assert.True(multi.GetProperty("success").GetBoolean(), multi.ToString());
		Assert.Equal(2, multi.GetProperty("selectedIds").GetArrayLength());
		status = await app.InvokeAsync("od.mewui-designer.status"); Assert.Equal(2, status.GetProperty("selectedIds").GetArrayLength()); Assert.True(status.GetProperty("propertyPadPropertyCount").GetInt32() > 0, status.ToString());
		var batchEdit = await app.InvokeAsync("od.mewui-designer.properties.edit", "Text", "Shared note"); Assert.True(batchEdit.GetProperty("success").GetBoolean(), batchEdit.ToString());
		await app.InvokeAsync("od.mewui-designer.select", "heading");
		status = await app.InvokeAsync("od.mewui-designer.status"); Assert.True(status.GetProperty("propertyPadPropertyCount").GetInt32() > 0, status.ToString());
		var changedProperty = await app.InvokeAsync("od.mewui-designer.set-property", "Text", "Configured");
		Assert.True(changedProperty.GetProperty("success").GetBoolean(), changedProperty.ToString());
		var boundEvent = await app.InvokeAsync("od.mewui-designer.properties.event.bind", "MouseDown");
		Assert.True(boundEvent.GetProperty("success").GetBoolean() && boundEvent.GetProperty("handlerNavigated").GetBoolean(), boundEvent.ToString());
		await app.InvokeAsync("od.open-file", designerPath); await WaitForDesignerAsync(); // the handler's source was opened

		// Insert into a NESTED container (toolRow inside rootPanel), not the root - the fixture is
		// deep enough that "which container receives the child" is part of the contract.
		var selectToolRow = await app.InvokeAsync("od.mewui-designer.select", "toolRow");
		Assert.True(selectToolRow.GetProperty("success").GetBoolean(), selectToolRow.ToString());
		var inserted = await app.InvokeAsync("od.mewui-designer.toolbox.insert", "TextBox");
		Assert.True(inserted.GetProperty("success").GetBoolean(), inserted.ToString());
		Assert.Equal(13, inserted.GetProperty("elementCount").GetInt32());
		status = await app.InvokeAsync("od.mewui-designer.status"); Assert.True(status.GetProperty("canUndo").GetBoolean()); Assert.False(status.GetProperty("canRedo").GetBoolean());

		var undo = await app.InvokeAsync("od.mewui-designer.undo");
		Assert.Equal(12, undo.GetProperty("elementCount").GetInt32());
		Assert.True(undo.GetProperty("canRedo").GetBoolean());
		var redo = await app.InvokeAsync("od.mewui-designer.redo");
		Assert.Equal(13, redo.GetProperty("elementCount").GetInt32());
		Assert.False(redo.GetProperty("canRedo").GetBoolean());
		var reordered = await app.InvokeAsync("od.mewui-designer.reorder", -1);
		Assert.True(reordered.GetProperty("success").GetBoolean(), reordered.ToString());
		var deleted = await app.InvokeAsync("od.mewui-designer.delete"); Assert.True(deleted.GetProperty("success").GetBoolean(), deleted.ToString()); Assert.Equal(12, deleted.GetProperty("elementCount").GetInt32());
		var undoDelete = await app.InvokeAsync("od.mewui-designer.undo"); Assert.Equal(13, undoDelete.GetProperty("elementCount").GetInt32());
		var redoDelete = await app.InvokeAsync("od.mewui-designer.redo"); Assert.Equal(12, redoDelete.GetProperty("elementCount").GetInt32());
		var restoreDeleted = await app.InvokeAsync("od.mewui-designer.undo"); Assert.Equal(13, restoreDeleted.GetProperty("elementCount").GetInt32());
		// Duplicate and copy/paste: the copy gets a unique Name, becomes the selection, and undoes as one step.
		await app.InvokeAsync("od.mewui-designer.select", "heading");
		var duplicated = await app.InvokeAsync("od.mewui-designer.clipboard", "duplicate"); Assert.True(duplicated.GetProperty("success").GetBoolean(), duplicated.ToString());
		Assert.Equal(14, duplicated.GetProperty("elementCount").GetInt32()); Assert.Equal(new[] { "heading1" }, duplicated.GetProperty("selectedIds").EnumerateArray().Select(item => item.GetString()).ToArray());
		var undoDuplicate = await app.InvokeAsync("od.mewui-designer.undo"); Assert.Equal(13, undoDuplicate.GetProperty("elementCount").GetInt32());
		await app.InvokeAsync("od.mewui-designer.select", "heading");
		var copied = await app.InvokeAsync("od.mewui-designer.clipboard", "copy"); Assert.True(copied.GetProperty("success").GetBoolean(), copied.ToString());
		await app.InvokeAsync("od.mewui-designer.select", "toolRow");
		var pasted = await app.InvokeAsync("od.mewui-designer.clipboard", "paste"); Assert.True(pasted.GetProperty("success").GetBoolean(), pasted.ToString());
		Assert.Equal(14, pasted.GetProperty("elementCount").GetInt32()); Assert.Equal(new[] { "heading1" }, pasted.GetProperty("selectedIds").EnumerateArray().Select(item => item.GetString()).ToArray());
		var undoPaste = await app.InvokeAsync("od.mewui-designer.undo"); Assert.Equal(13, undoPaste.GetProperty("elementCount").GetInt32());
		// Move First/Last keep the element selected; the first child cannot move earlier.
		await app.InvokeAsync("od.mewui-designer.select", "toolRow");
		var movedFirst = await app.InvokeAsync("od.mewui-designer.clipboard", "move-first"); Assert.True(movedFirst.GetProperty("success").GetBoolean(), movedFirst.ToString());
		Assert.Equal(new[] { "toolRow" }, movedFirst.GetProperty("selectedIds").EnumerateArray().Select(item => item.GetString()).ToArray());
		async Task<Dictionary<string, bool>> ContextEnabledAsync()
			=> (await app.InvokeAsync("od.mewui-designer.context-commands")).GetProperty("commands").EnumerateArray().ToDictionary(c => c.GetProperty("command").GetString()!, c => c.GetProperty("enabled").GetBoolean());
		// The menu's own enablement (the shared rules, evaluated as opening it would): first child -> only the later moves.
		var atFirst = await ContextEnabledAsync();
		Assert.False(atFirst["move-first"]); Assert.False(atFirst["move-earlier"]); Assert.True(atFirst["move-later"]); Assert.True(atFirst["move-last"]);
		// Wrapping is a verb of the host, listed shortly after the selection changes.
		string?[] verbs = Array.Empty<string?>();
		for (var attempt = 0; attempt < 50 && !verbs.Contains("Wrap/StackPanel"); attempt++) {
			if (attempt > 0) await Task.Delay(100, TestContext.Current.CancellationToken);
			verbs = (await app.InvokeAsync("od.mewui-designer.status")).GetProperty("verbs").EnumerateArray().Select(verb => verb.GetString()).ToArray();
		}
		Assert.Contains("Wrap/StackPanel", verbs); Assert.Contains("Wrap/Border", verbs); Assert.True(atFirst["delete"]); Assert.False(atFirst["paste-here"]);
		Assert.False((await app.InvokeAsync("od.mewui-designer.clipboard", "move-earlier")).GetProperty("success").GetBoolean());
		var movedLast = await app.InvokeAsync("od.mewui-designer.clipboard", "move-last"); Assert.True(movedLast.GetProperty("success").GetBoolean(), movedLast.ToString());
		var atLast = await ContextEnabledAsync();
		Assert.True(atLast["move-first"]); Assert.True(atLast["move-earlier"]); Assert.False(atLast["move-later"]); Assert.False(atLast["move-last"]);
		Assert.False((await app.InvokeAsync("od.mewui-designer.clipboard", "move-later")).GetProperty("success").GetBoolean());
		await app.InvokeAsync("od.mewui-designer.undo"); await app.InvokeAsync("od.mewui-designer.undo");

		var saved = await app.InvokeAsync("od.file.save", designerPath);
		Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		var mxamlContent = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.Contains("Name=\"textBox1\"", mxamlContent);
		Assert.Contains("Name=\"rootPanel\" Spacing=\"8\" Orientation=\"Horizontal\"", mxamlContent);
		Assert.Contains("Text=\"Configured\"", mxamlContent);
		Assert.Contains("Name=\"heading\" Text=\"Configured\" Margin=\"4\"", mxamlContent);
		Assert.Contains("MouseDown=\"heading_MouseDown\"", mxamlContent);
		Assert.Contains("Name=\"nameBox\" Text=\"Shared note\"", mxamlContent);
		// The pre-existing nested status bar must survive edits untouched.
		Assert.Contains("Name=\"statusBar\"", mxamlContent);
				// The behavior (user-owned) file must keep its handlers and gain none of the designer's
		// generated construction code.
		var behavior = await File.ReadAllTextAsync(sourcePath, TestContext.Current.CancellationToken);
		Assert.Contains("SaveButton_Click", behavior);
		Assert.Contains("PreferencesButton_Click", behavior);
		Assert.DoesNotContain("new TextBox", behavior);

		var closed = await app.InvokeAsync("od.close-active-view"); Assert.True(closed.GetProperty("success").GetBoolean(), closed.ToString());
		var reopened = await app.InvokeAsync("od.open-file", designerPath); Assert.True(reopened.GetProperty("opened").GetBoolean(), reopened.ToString());
		var reopenedStatus = await WaitForDesignerAsync(); Assert.Equal(13, reopenedStatus.GetProperty("elementCount").GetInt32());
		var reselectedAfterOpen = await app.InvokeAsync("od.mewui-designer.select", "textBox1"); Assert.True(reselectedAfterOpen.GetProperty("success").GetBoolean(), reselectedAfterOpen.ToString());

		// Double-click binding creates the handler in the user's code-behind with the MewUI delegate's
		// parameters (CheckBox.CheckedChanged is Action<bool?>), and an existing handler is only opened.
		Assert.True((await app.InvokeAsync("od.mewui-designer.select", "notificationsCheck")).GetProperty("success").GetBoolean());
		var checkedBound = await app.InvokeAsync("od.mewui-designer.properties.event.bind", "CheckedChanged");
		Assert.True(checkedBound.GetProperty("success").GetBoolean() && checkedBound.GetProperty("handlerNavigated").GetBoolean(), checkedBound.ToString());
		await app.InvokeAsync("od.open-file", designerPath); await WaitForDesignerAsync();
		Assert.True((await app.InvokeAsync("od.mewui-designer.select", "newButton")).GetProperty("success").GetBoolean());
		var clickBound = await app.InvokeAsync("od.mewui-designer.properties.event.bind", "Click");
		Assert.True(clickBound.GetProperty("handlerNavigated").GetBoolean(), clickBound.ToString());
		// The handler's file is open in an editor, so a new handler is in its buffer.
		Assert.True((await app.InvokeAsync("od.file.save", sourcePath)).GetProperty("success").GetBoolean());
		var behaviorWithHandler = await File.ReadAllTextAsync(sourcePath, TestContext.Current.CancellationToken);
		Assert.Contains("private void notificationsCheck_CheckedChanged(bool? isChecked)", behaviorWithHandler);
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(behaviorWithHandler, "void NewButton_Click\\("));
		await app.InvokeAsync("od.open-file", designerPath); await WaitForDesignerAsync();

		var mainHostProcessId = status.GetProperty("hostProcessId").GetInt32();
		var openedSettings = await app.InvokeAsync("od.open-file", settingsSourcePath);
		Assert.True(openedSettings.GetProperty("opened").GetBoolean(), openedSettings.ToString());
		var settingsStatus = await WaitForDesignerAsync("SettingsWindow");
		Assert.True(settingsStatus.GetProperty("active").GetBoolean(), settingsStatus.ToString());
		Assert.Equal(mainHostProcessId, settingsStatus.GetProperty("hostProcessId").GetInt32());
		Assert.NotEqual(reopenedStatus.GetProperty("hostDocumentId").GetString(), settingsStatus.GetProperty("hostDocumentId").GetString());
		Assert.Equal(2, settingsStatus.GetProperty("activeHostLeases").GetInt32());
		// Settings window: preferences form with GroupBox-nested fields (3 levels deep).
		Assert.True(settingsStatus.GetProperty("elementCount").GetInt32() == 11,
			"elementCount=" + settingsStatus.GetProperty("elementCount") + " status=" + settingsStatus);
		var selectNameBox = await app.InvokeAsync("od.mewui-designer.select", "nameBox");
		Assert.True(selectNameBox.GetProperty("success").GetBoolean(), selectNameBox.ToString());
		var renamed = await app.InvokeAsync("od.mewui-designer.set-property", "$name", "userNameBox");
		Assert.True(renamed.GetProperty("success").GetBoolean(), renamed.ToString());
		var reselected = await app.InvokeAsync("od.mewui-designer.select", "userNameBox");
		Assert.True(reselected.GetProperty("success").GetBoolean(), reselected.ToString());
		var terminated = await app.InvokeAsync("od.mewui-designer.terminate-host");
		Assert.True(terminated.GetProperty("success").GetBoolean(), terminated.ToString());
		settingsStatus = await WaitForHostChangeAsync(mainHostProcessId, "SettingsWindow");
		Assert.True(settingsStatus.GetProperty("hostRecoveryCount").GetInt32() > 0, settingsStatus.ToString());
		var recoveredHostProcessId = settingsStatus.GetProperty("hostProcessId").GetInt32();
		Assert.NotEqual(mainHostProcessId, recoveredHostProcessId);
		var reopenedMain = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(reopenedMain.GetProperty("opened").GetBoolean(), reopenedMain.ToString());
		var recoveredMainStatus = await WaitForDesignerAsync("MainWindow");
		Assert.Equal(recoveredHostProcessId, recoveredMainStatus.GetProperty("hostProcessId").GetInt32());
		Assert.True(recoveredMainStatus.GetProperty("hostRecoveryCount").GetInt32() > 0, recoveredMainStatus.ToString());
		Assert.Equal(13, recoveredMainStatus.GetProperty("elementCount").GetInt32());
	}

	[Fact]
	public async Task MewUIDesigner_PropertiesPadEditsDottedAttachedAttribute()
	{
		// The Properties pad binds each row by descriptor name. An authored Owner.Property
		// attribute must still commit rather than be parsed as a property path and dropped.
		var source = await File.ReadAllTextAsync(designerPath);
		var attached = WithDockPanel(source).Replace("<Label Name=\"statusText\" Text=\"Ready\"/>", "<Label Name=\"statusText\" DockPanel.Dock=\"Top\" Text=\"Ready\"/>", StringComparison.Ordinal);
		Assert.NotEqual(source, attached);
		await File.WriteAllTextAsync(designerPath, attached);
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		await WaitForDesignerAsync();

		var selected = await app.InvokeAsync("od.mewui-designer.select", "statusText");
		Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());
		var edited = await app.InvokeAsync("od.mewui-designer.properties.edit", "DockPanel.Dock", "Bottom");
		Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
		var saved = await app.InvokeAsync("od.file.save", designerPath);
		Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		Assert.Contains("DockPanel.Dock=\"Bottom\"", await File.ReadAllTextAsync(designerPath), StringComparison.Ordinal);
		await app.InvokeAsync("od.close-active-view");
	}

	[Fact]
	public async Task MewUIDesigner_RendersRealMewUIControlsWithLayoutBounds()
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host only wires up the macOS and Windows render backends so far.");
		await File.WriteAllTextAsync(designerPath, WithDockPanel(await File.ReadAllTextAsync(designerPath)));
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("hasNativeFrame").GetBoolean(), "No MewUI frame: " + status);
		// Every element of the fixture got a real arranged rect from MewUI's own layout.
		Assert.Equal(status.GetProperty("elementCount").GetInt32(), status.GetProperty("nativeBoundsCount").GetInt32());

		// Compare independent elements: bounds derived from one shared wrong source would still agree
		// with themselves, but not order siblings left-to-right or nest a child inside its panel.
		async Task<(double X, double Y, double W, double H)> Bounds(string id)
		{
			var b = await app.InvokeAsync("od.mewui-designer.query-element-screen-bounds", id);
			Assert.True(b.GetProperty("success").GetBoolean(), id + ": " + b);
			return (b.GetProperty("x").GetDouble(), b.GetProperty("y").GetDouble(), b.GetProperty("width").GetDouble(), b.GetProperty("height").GetDouble());
		}
		var row = await Bounds("toolRow"); var first = await Bounds("newButton"); var last = await Bounds("saveButton"); var heading = await Bounds("heading");
		Assert.True(first.X + first.W <= last.X, $"Horizontal StackPanel children overlap: {first} vs {last}");
		Assert.True(first.X >= row.X && first.Y >= row.Y && last.X + last.W <= row.X + row.W + 0.5, $"Buttons are not inside toolRow: {row} {first} {last}");
		Assert.True(heading.Y + heading.H <= row.Y, $"heading is not above toolRow: {heading} vs {row}");
		var diagnostics = status.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetString()).ToArray();
		Assert.DoesNotContain(diagnostics, d => d!.Contains("render failed") || d.Contains("Unknown MewUI control"));

		// Attached placement belongs to an immediate parent of the matching type.
		Assert.True((await app.InvokeAsync("od.mewui-designer.select", "statusText")).GetProperty("success").GetBoolean());
		var docked = await app.InvokeAsync("od.mewui-designer.set-property", "DockPanel.Dock", "Top");
		Assert.True(docked.GetProperty("success").GetBoolean(), docked.ToString());
		var mismatch = await app.InvokeAsync("od.mewui-designer.set-property", "Grid.Bogus", "1");   // a refusal is a normal result: success=false, the reason under the canvas
		Assert.False(mismatch.GetProperty("success").GetBoolean(), mismatch.ToString());
		Assert.Contains("MewUI property mutation was rejected", (await app.InvokeAsync("od.mewui-designer.status")).GetProperty("diagnosticText").GetString(), StringComparison.Ordinal);
		var bogus = await app.InvokeAsync("od.mewui-designer.set-property", "DockPanel.Bogus", "1");
		Assert.True(bogus.GetProperty("success").GetBoolean(), bogus.ToString());
		status = await app.InvokeAsync("od.mewui-designer.status");
		diagnostics = status.GetProperty("diagnostics").EnumerateArray().Select(d => d.GetString()).ToArray();
		Assert.DoesNotContain(diagnostics, d => d!.Contains("DockPanel.Dock"));
		Assert.Contains(diagnostics, d => d!.Contains("DockPanel.Bogus"));
		Assert.True(status.GetProperty("hasNativeFrame").GetBoolean(), status.ToString());
	}

	[Fact]
	public async Task MewUIDesigner_DropAndPasteHere_InsertAtThePointInAStackPanel()
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host only wires up the macOS and Windows render backends so far.");
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("hasNativeFrame").GetBoolean(), "No MewUI frame: " + status);

		static JsonElement? Find(JsonElement node, string id)
		{
			if (node.GetProperty("Id").GetString() == id) return node;
			foreach (var child in node.GetProperty("children").EnumerateArray())
				if (Find(child, id) is { } found) return found;
			return null;
		}
		async Task<JsonElement> Element(string id)
		{
			var root = (await app.InvokeAsync("od.designer.tree")).GetProperty("root");
			return Find(root, id) ?? throw new InvalidOperationException(id + " is not in the designer tree: " + root);
		}
		async Task<string[]> Children(string id)
			=> (await Element(id)).GetProperty("children").EnumerateArray().Select(c => c.GetProperty("Id").GetString()!).ToArray();
		// A point a quarter of the way into an element: before its middle on either stack axis, so the plan is "before it".
		// Read afresh for every gesture, because each insertion moves the later siblings.
		async Task<(double X, double Y)> QuarterOf(string id)
		{
			var e = await Element(id);
			return (e.GetProperty("X").GetDouble() + e.GetProperty("Width").GetDouble() / 4, e.GetProperty("Y").GetDouble() + e.GetProperty("Height").GetDouble() / 4);
		}
		async Task<string> Edit(string action, params object[] args)
		{
			var result = await app.InvokeAsync(action, args);
			Assert.True(result.GetProperty("accepted").GetBoolean(), action + ": " + result);
			return Assert.Single(result.GetProperty("selectedIds").EnumerateArray()).GetString()!;
		}

		// Horizontal, over a captioned Button: the Button already has its content, so its panel takes the drop.
		var point = await QuarterOf("preferencesButton");
		var dropped = await Edit("od.designer.drop-at", "Button", point.X, point.Y);
		Assert.Equal(new[] { "newButton", dropped, "preferencesButton", "saveButton" }, await Children("toolRow"));

		// Paste Here before the first child, then in the middle of the vertical panel.
		await Edit("od.designer.select", "saveButton");
		var copied = await app.InvokeAsync("od.mewui-designer.clipboard", "copy");
		Assert.True(copied.GetProperty("success").GetBoolean(), copied.ToString());
		point = await QuarterOf("newButton");
		var first = await Edit("od.designer.paste-here", point.X, point.Y);
		Assert.Equal(new[] { first, "newButton", dropped, "preferencesButton", "saveButton" }, await Children("toolRow"));
		point = await QuarterOf("nameBox");
		var middle = await Edit("od.designer.paste-here", point.X, point.Y);
		Assert.Equal(new[] { "heading", "toolRow", middle, "nameBox" }, (await Children("rootPanel")).Take(4));

		// The saved source has the same order, and one undo takes back one paste.
		Assert.True((await app.InvokeAsync("od.file.save", designerPath)).GetProperty("success").GetBoolean());
		var saved = System.Xml.Linq.XDocument.Parse(await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken));
		var toolRow = saved.Descendants().Single(e => (string?)e.Attribute("Name") == "toolRow");
		Assert.Equal(new[] { first, "newButton", dropped, "preferencesButton", "saveButton" }, toolRow.Elements().Select(e => (string?)e.Attribute("Name")));
		await app.InvokeAsync("od.mewui-designer.undo");
		Assert.Equal(new[] { "heading", "toolRow", "nameBox" }, (await Children("rootPanel")).Take(3));
	}

	const string ContextCommandWindow = """
		<?xml version="1.0" encoding="utf-8"?>
		<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
		    <StackPanel Name="host">
		        <Button Name="first" Content="First" />
		        <Button Name="second" Content="Second" />
		        <Button Name="third" Content="Third" />
		        <Grid Name="cells" Rows="40,*" Columns="100,*"><Label Name="cell" Text="Cell" Grid.Row="1" Grid.Column="1" /></Grid>
		    </StackPanel>
		</Window>
		""";

	Task OpenContextCommandWindowAsync() => OpenWindowAsync(ContextCommandWindow);

	async Task OpenWindowAsync(string source)
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host only wires up the macOS and Windows render backends so far.");
		await File.WriteAllTextAsync(designerPath, source);
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("hasNativeFrame").GetBoolean(), "No MewUI frame: " + status);
	}

	/// <summary>Selects the elements, runs a context command the menu currently enables, and returns the saved document.</summary>
	async Task<System.Xml.Linq.XDocument> RunContextCommandAsync(string names, string command)
	{
		await SelectAsync(names);
		var result = command.Contains('/')
			? (await app.InvokeAsync("od.designer.invoke-verb", command)).GetProperty("accepted")
			: (await app.InvokeAsync("od.mewui-designer.clipboard", command)).GetProperty("success");
		var status = await app.InvokeAsync("od.mewui-designer.status");
		Assert.True(result.GetBoolean(), names + " " + command + ": " + status);
		Assert.True(status.GetProperty("hasNativeFrame").GetBoolean(), names + " " + command + ": " + status);
		return await SaveWindowAsync();
	}

	async Task SelectAsync(string names)
	{
		var selected = await app.InvokeAsync("od.mewui-designer.multi-select", names);
		Assert.True(selected.GetProperty("success").GetBoolean(), names + ": " + selected);
	}

	async Task<System.Xml.Linq.XDocument> SaveWindowAsync()
	{
		var saved = await app.InvokeAsync("od.file.save", designerPath);
		Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		return System.Xml.Linq.XDocument.Parse(await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken));
	}

	async Task<string[]> SelectedIdsAsync()
		=> (await app.InvokeAsync("od.mewui-designer.status")).GetProperty("selectedIds").EnumerateArray().Select(id => id.GetString()!).ToArray();

	static System.Xml.Linq.XElement Named(System.Xml.Linq.XDocument window, string name) => window.Descendants().Single(e => (string?)e.Attribute("Name") == name);

	static string?[] ChildNames(System.Xml.Linq.XDocument window, string name) => Named(window, name).Elements().Select(e => (string?)e.Attribute("Name")).ToArray();

	[Fact]
	public async Task MewUIDesigner_ContextCommands_MoveDuplicateCutWrapAndUnwrap()
	{
		await OpenContextCommandWindowAsync();

		Assert.Equal(new[] { "second", "first", "third", "cells" }, ChildNames(await RunContextCommandAsync("first", "move-later"), "host"));
		Assert.Equal(new[] { "first", "second", "third", "cells" }, ChildNames(await RunContextCommandAsync("first", "move-earlier"), "host"));
		Assert.Equal(new[] { "second", "third", "cells", "first" }, ChildNames(await RunContextCommandAsync("first", "move-last"), "host"));
		Assert.Equal(new[] { "first", "second", "third", "cells" }, ChildNames(await RunContextCommandAsync("first", "move-first"), "host"));
		await SelectAsync("first");
		var menu = (await app.InvokeAsync("od.mewui-designer.context-commands")).GetProperty("commands").EnumerateArray()
			.ToDictionary(item => item.GetProperty("command").GetString()!, item => item.GetProperty("enabled").GetBoolean());
		Assert.False(menu["move-earlier"], "The first child cannot move earlier");
		Assert.True(menu["move-later"]);

		// A duplicate follows its original under a name of its own and becomes the selection; cutting it takes it out again.
		var window = await RunContextCommandAsync("second", "duplicate");
		var copy = Assert.Single(await SelectedIdsAsync());
		Assert.Equal(new[] { "first", "second", copy, "third", "cells" }, ChildNames(window, "host"));
		var count = (await app.InvokeAsync("od.mewui-designer.status")).GetProperty("elementCount").GetInt32();
		await RunContextCommandAsync(copy, "cut");
		// The delete of a cut completes on the dispatcher after the command has returned.
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
		while ((await app.InvokeAsync("od.mewui-designer.status")).GetProperty("elementCount").GetInt32() == count && DateTime.UtcNow < deadline)
			await Task.Delay(50, TestContext.Current.CancellationToken);
		Assert.Equal(new[] { "first", "second", "third", "cells" }, ChildNames(await SaveWindowAsync(), "host"));

		// Siblings are wrapped together, in document order, where the first one was; Unwrap selects what it frees.
		window = await RunContextCommandAsync("second,first", "wrap-StackPanel");
		var wrapper = Assert.Single(await SelectedIdsAsync());
		Assert.Equal(new[] { wrapper, "third", "cells" }, ChildNames(window, "host"));
		Assert.Equal(new[] { "first", "second" }, ChildNames(window, wrapper));
		Assert.Equal(new[] { "first", "second", "third", "cells" }, ChildNames(await RunContextCommandAsync(wrapper, "unwrap"), "host"));
		Assert.Equal(new[] { "first", "second" }, await SelectedIdsAsync());
		foreach (var container in new[] { "Grid", "Border" })
		{
			var parent = Named(await RunContextCommandAsync("third", "wrap-" + container), "third").Parent!;
			Assert.Equal(container, parent.Name.LocalName);
			await app.InvokeAsync("od.mewui-designer.undo");
			Assert.Equal(new[] { "first", "second", "third", "cells" }, ChildNames(await SaveWindowAsync(), "host"));
		}
	}

	[Fact]
	public async Task MewUIDesigner_ContextCommands_AlignTheSelectionAndSetGridTracks()
	{
		await OpenContextCommandWindowAsync();

		// Aligned after an earlier edit, both elements change and stay selected; one undo takes both back.
		await RunContextCommandAsync("first", "Horizontal Alignment/Right");
		var window = await RunContextCommandAsync("second,third", "Horizontal Alignment/Center");
		Assert.Equal(new[] { "Right", "Center", "Center" }, new[] { "first", "second", "third" }.Select(name => (string?)Named(window, name).Attribute("HorizontalAlignment")));
		Assert.Equal(new[] { "second", "third" }, await SelectedIdsAsync());
		await app.InvokeAsync("od.mewui-designer.undo");
		window = await SaveWindowAsync();
		Assert.Equal(new[] { "Right", null, null }, new[] { "first", "second", "third" }.Select(name => (string?)Named(window, name).Attribute("HorizontalAlignment")));

		// The laid-out position follows: "first" ends at the right edge of its panel.
		var root = (await app.InvokeAsync("od.designer.tree")).GetProperty("root");
		static IEnumerable<JsonElement> Flatten(JsonElement node) => node.GetProperty("children").EnumerateArray().SelectMany(Flatten).Prepend(node);
		double Right(string id)
		{
			var node = Flatten(root).Single(n => n.GetProperty("Id").GetString() == id);
			return node.GetProperty("X").GetDouble() + node.GetProperty("Width").GetDouble();
		}
		Assert.Equal(Right("host"), Right("first"), 1.0);

		// The unit commands change the track the selected cell is in and leave the other one alone.
		window = await RunContextCommandAsync("cell", "Grid Row/Auto");
		Assert.Equal("40,Auto", ((string?)Named(window, "cells").Attribute("Rows"))!.Replace(" ", ""));
		window = await RunContextCommandAsync("cell", "Grid Column/Fixed");
		Assert.Matches("^100,[0-9.]+$", ((string?)Named(window, "cells").Attribute("Columns"))!.Replace(" ", ""));
		Assert.Equal(new[] { "cell" }, await SelectedIdsAsync());
	}

	[Fact]
	public async Task MewUIDesigner_CanvasKeys_NudgeACanvasChildAndTabThroughTheElements()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <StackPanel Name="host">
			        <Label Name="title" Text="Title" />
			        <Canvas Name="surface" Height="150">
			            <Button Name="first" Content="First" Canvas.Left="20" Canvas.Top="30" />
			            <Button Name="second" Content="Second" Canvas.Left="120" Canvas.Top="30" />
			        </Canvas>
			    </StackPanel>
			</Window>
			""");
		async Task PressAsync(params string[] keys)
		{
			foreach (var key in keys) {
				var pressed = await app.InvokeAsync("od.design-canvas.press-key", key);
				Assert.True(pressed.GetProperty("accepted").GetBoolean(), key + ": " + pressed);
			}
		}
		async Task<(string?, string?)> PositionAsync(string name)
		{
			var element = Named(await SaveWindowAsync(), name);
			return ((string?)element.Attribute("Canvas.Left"), (string?)element.Attribute("Canvas.Top"));
		}

		// Each arrow key moves the Canvas child by one design unit, keeps it selected and is one undo step.
		await SelectAsync("first");
		await PressAsync("Right", "Right", "Right", "Left", "Down", "Up", "Up");
		Assert.Equal(("22", "29"), await PositionAsync("first"));
		Assert.Equal(new[] { "first" }, await SelectedIdsAsync());
		await app.InvokeAsync("od.mewui-designer.undo");
		Assert.Equal(("22", "30"), await PositionAsync("first"));

		// A StackPanel places its children itself: nothing changes, also when only one of several elements is in one.
		var before = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		foreach (var names in new[] { "title", "title,first" }) {
			await SelectAsync(names);
			await PressAsync("Right", "Down");
			await SaveWindowAsync();
			Assert.Equal(before, await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken));
		}

		// Tab walks the elements in document order, however often it is pressed.
		await SelectAsync("title");
		foreach (var next in new[] { "surface", "first", "second" }) {
			await PressAsync("Tab");
			Assert.Equal(new[] { next }, await SelectedIdsAsync());
		}
	}

	/// <summary>A rubber band over a container that fills the window selects what it touches, not the container.</summary>
	[Fact]
	public async Task MewUIDesigner_RubberBand_SelectsTheElementsInAFullWindowContainer()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <Canvas Name="surface">
			        <Button Name="first" Content="First" Width="80" Height="28" Canvas.Left="20" Canvas.Top="20" />
			        <Button Name="second" Content="Second" Width="80" Height="28" Canvas.Left="140" Canvas.Top="20" />
			        <Button Name="third" Content="Third" Width="80" Height="28" Canvas.Left="20" Canvas.Top="120" />
			    </Canvas>
			</Window>
			""");
		var root = (await app.InvokeAsync("od.designer.tree")).GetProperty("root");
		static IEnumerable<JsonElement> Flatten(JsonElement node) => node.GetProperty("children").EnumerateArray().SelectMany(Flatten).Prepend(node);
		(double X, double Y) TopLeft(string id)
		{
			var node = Flatten(root).Single(n => n.GetProperty("Id").GetString() == id);
			return (node.GetProperty("X").GetDouble(), node.GetProperty("Y").GetDouble());
		}
		var (x, y) = TopLeft("first");

		var band = await app.InvokeAsync("od.design-canvas.rubber-band", x - 5, y - 5, x + 260, y + 40);
		Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
		Assert.Equal(new[] { "first", "second" }, await SelectedIdsAsync());
		band = await app.InvokeAsync("od.design-canvas.rubber-band", x + 160, y + 80, x + 260, y + 160);
		Assert.True(band.GetProperty("accepted").GetBoolean(), band.ToString());
		Assert.Empty(await SelectedIdsAsync());
		Assert.Equal(JsonValueKind.Null, (await app.InvokeAsync("od.designer.status")).GetProperty("outlineSelectedId").ValueKind);
		band = await app.InvokeAsync("od.design-canvas.rubber-band", x + 5, y + 5, x + 260, y + 40);
		Assert.Equal("first", band.GetProperty("drags").GetString());
	}

	/// <summary>The Properties pad offers properties the source does not set, with the runtime's default or nothing, and reset
	/// removes them again.</summary>
	[Fact]
	public async Task MewUIDesigner_PropertiesPad_OffersUnsetPropertiesAndResetsThem()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <Grid Name="surface" Rows="*,*"><Button Name="first" Content="First" /></Grid>
			</Window>
			""");
		await SelectAsync("first");
		foreach (var (property, before, value) in new[] { ("Width", null, "120"), ("HorizontalAlignment", "Stretch", "Left"), ("Opacity", "1", "0.5"), ("Grid.Row", "0", "1"), ("IsEnabled", "True", "False") }) {
			var edit = await app.InvokeAsync("od.mewui-designer.properties.edit", property, value);
			Assert.True(edit.GetProperty("success").GetBoolean(), property + ": " + edit);
			Assert.Equal(before, edit.GetProperty("before").GetString());
		}
		var saved = Named(await SaveWindowAsync(), "first");
		Assert.Equal(new[] { "120", "Left", "0.5", "1", "False" }, new[] { "Width", "HorizontalAlignment", "Opacity", "Grid.Row", "IsEnabled" }.Select(name => (string?)saved.Attribute(name)));

		foreach (var property in new[] { "Width", "Opacity" }) {
			var reset = await app.InvokeAsync("od.designer.reset-property", "first", property);
			Assert.True(reset.GetProperty("accepted").GetBoolean(), reset.ToString());
		}
		saved = Named(await SaveWindowAsync(), "first");
		Assert.Null(saved.Attribute("Width"));
		Assert.Null(saved.Attribute("Opacity"));
		Assert.Equal("Left", (string?)saved.Attribute("HorizontalAlignment"));
	}

	/// <summary>The input controls of a form come from the toolbox, are drawn by MewUI itself and take their own values.</summary>
	[Fact]
	public async Task MewUIDesigner_FormInputs_AreInsertedDrawnAndEdited()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="900">
			    <StackPanel Name="surface"><GroupBox Name="group" Header="Account" /></StackPanel>
			</Window>
			""");
		var types = new[] { "NumericUpDown", "PasswordBox", "MultiLineTextBox", "ToggleSwitch", "Expander", "DatePicker", "Calendar", "ProgressRing", "TextBlock" };
		foreach (var type in types) {
			await SelectAsync("surface");
			var inserted = await app.InvokeAsync("od.mewui-designer.toolbox.insert", type);
			Assert.True(inserted.GetProperty("success").GetBoolean(), type + ": " + inserted);
		}
		string NameOf(string type) => char.ToLowerInvariant(type[0]) + type[1..] + "1";
		foreach (var (type, property, value) in new[] { ("NumericUpDown", "Value", "42"), ("PasswordBox", "Placeholder", "Password"), ("ToggleSwitch", "Content", "Notify me"),
			("Expander", "Header", "More"), ("TextBlock", "Text", "Hello") }) {
			await SelectAsync(NameOf(type));
			var edit = await app.InvokeAsync("od.mewui-designer.set-property", property, value);
			Assert.True(edit.GetProperty("success").GetBoolean(), type + "." + property + ": " + edit);
		}
		// Font, alignment and the other choices; the preview takes them too, or it would report them.
		foreach (var (name, property, value) in new[] { ("textBlock1", "FontSize", "20"), ("textBlock1", "FontWeight", "Bold"), ("textBlock1", "TextAlignment", "Center"),
			("textBlock1", "TextWrapping", "Wrap"), ("group", "FontStyle", "Italic"), ("calendar1", "FirstDayOfWeek", "Monday"), ("mainWindow", "FontFamily", "Arial") }) {
			await SelectAsync(name);
			var edit = await app.InvokeAsync("od.mewui-designer.properties.edit", property, value);
			Assert.True(edit.GetProperty("success").GetBoolean(), name + "." + property + ": " + edit);
		}
		// A header leaves the content free for a child.
		await SelectAsync("expander1");
		Assert.True((await app.InvokeAsync("od.mewui-designer.toolbox.insert", "TextBox")).GetProperty("success").GetBoolean());
		var status = await app.InvokeAsync("od.mewui-designer.status");
		Assert.True(status.GetProperty("hasNativeFrame").GetBoolean(), status.ToString());
		Assert.Empty(status.GetProperty("diagnostics").EnumerateArray());
		foreach (var type in types) {
			var bounds = await app.InvokeAsync("od.mewui-designer.query-element-screen-bounds", NameOf(type));
			Assert.True(bounds.GetProperty("success").GetBoolean() && bounds.GetProperty("height").GetDouble() > 4, type + ": " + bounds);
		}
		var saved = await SaveWindowAsync();
		Assert.Equal("More", (string?)Named(saved, "expander1").Attribute("Header"));
		Assert.Equal("TextBox", Named(saved, "expander1").Elements().Single().Name.LocalName);
	}

	/// <summary>Each control offers the events it has, and a handler gets that event's parameters.</summary>
	[Fact]
	public async Task MewUIDesigner_PropertiesPad_OffersEachControlItsOwnEvents()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <StackPanel Name="surface"><Label Name="caption" Text="Volume" /><Slider Name="volume" /></StackPanel>
			</Window>
			""");
		async Task<bool> BindAsync(string name, string eventName)
		{
			await app.InvokeAsync("od.open-file", designerPath);
			await WaitForDesignerAsync("mainWindow");
			await SelectAsync(name);
			var bound = await app.InvokeAsync("od.mewui-designer.properties.event.bind", eventName);
			if (bound.GetProperty("success").GetBoolean()) Assert.True(bound.GetProperty("handlerNavigated").GetBoolean(), bound.ToString());
			return bound.GetProperty("success").GetBoolean();
		}
		Assert.False(await BindAsync("caption", "Click"));
		Assert.False(await BindAsync("caption", "Loaded"));
		Assert.True(await BindAsync("caption", "MouseDown"));
		Assert.True(await BindAsync("volume", "ValueChanged"));
		Assert.True(await BindAsync("mainWindow", "Loaded"));
		await app.InvokeAsync("od.open-file", designerPath);
		await WaitForDesignerAsync("mainWindow");
		var saved = await SaveWindowAsync();
		Assert.Equal("volume_ValueChanged", (string?)Named(saved, "volume").Attribute("ValueChanged"));
		Assert.Null(Named(saved, "caption").Attribute("Click"));
		// The handler's file is open in an editor, so a new handler is in its buffer.
		Assert.True((await app.InvokeAsync("od.file.save", sourcePath)).GetProperty("success").GetBoolean());
		var behavior = await File.ReadAllTextAsync(sourcePath, TestContext.Current.CancellationToken);
		Assert.Contains("private void caption_MouseDown(Aprillz.MewUI.MouseEventArgs e)", behavior);
		Assert.Contains("private void volume_ValueChanged(double value)", behavior);
		Assert.Contains("private void mainWindow_Loaded()", behavior);
	}

	/// <summary>Colours use the shared color picker: MewUI's names and alpha-first hex show as the colour they are, a picked
	/// colour is written back alpha first, and a colour the source does not set is empty.</summary>
	[Fact]
	public async Task MewUIDesigner_PropertiesPad_EditsColoursWithThePicker()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <StackPanel Name="surface"><Button Name="first" Content="First" Background="#80336699" Foreground="RebeccaPurple" /></StackPanel>
			</Window>
			""");
		await SelectAsync("first");
		var shown = await app.InvokeAsync("od.show-pad", "PropertyPad"); // a row has an editor only in a visible pad
		Assert.True(shown.GetProperty("found").GetBoolean(), shown.ToString());
		// The pad's own colour text is WPF's: alpha first.
		foreach (var (property, before, value) in new[] { ("Background", "#80336699", "#40FF8000"), ("Foreground", "#FF663399", "#FF112233"), ("BorderBrush", null, "#FF445566") }) {
			var edit = await app.InvokeAsync("od.mewui-designer.properties.edit", property, value);
			Assert.True(edit.GetProperty("success").GetBoolean(), property + ": " + edit);
			Assert.Equal(before, edit.GetProperty("before").GetString());
			Assert.Equal("PropertyGridEditorColorPicker", edit.GetProperty("editor").GetString());
		}
		var saved = Named(await SaveWindowAsync(), "first");
		Assert.Equal(new[] { "#40FF8000", "#112233", "#445566" }, new[] { "Background", "Foreground", "BorderBrush" }.Select(name => (string?)saved.Attribute(name)));

		// Read back from the host, not from the row that was just edited.
		await SelectAsync("surface");
		await SelectAsync("first");
		var again = await app.InvokeAsync("od.mewui-designer.properties.edit", "Background", "#40FF8000");
		Assert.Equal("#40FF8000", again.GetProperty("before").GetString());
	}

	/// <summary>An edit on the canvas is saved when the source pane was the active one, and never overwrites what was typed there.</summary>
	[Fact]
	public async Task MewUIDesigner_EditWhileTheSourcePaneIsActive_IsSavedAndKeepsTypedSource()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <Canvas Name="surface"><Button Name="first" Content="First" Canvas.Left="20" Canvas.Top="30" /></Canvas>
			</Window>
			""");
		await SelectAsync("first");
		async Task ShowSourceAsync(params object[] change)
		{
			var shown = await app.InvokeAsync("od.design-canvas.show-source", change);
			Assert.DoesNotContain("Designer", shown.GetProperty("activeView").GetString()!);
		}
		Task PressRightAsync() => app.InvokeAsync("od.design-canvas.press-key", "Right");

		await ShowSourceAsync();
		await PressRightAsync();
		Assert.Equal("21", (string?)Named(await SaveWindowAsync(), "first").Attribute("Canvas.Left"));

		// Typed source the designer has not seen: the first key only takes it over and says so, the next one edits it.
		await ShowSourceAsync("Canvas.Left=\"21\"", "Canvas.Left=\"60\"");
		await PressRightAsync();
		Assert.Contains("repeat the edit", (await app.InvokeAsync("od.designer.status")).GetProperty("diagnostic").GetString());
		Assert.Equal("60", (string?)Named(await SaveWindowAsync(), "first").Attribute("Canvas.Left"));
		await PressRightAsync();
		Assert.Equal("61", (string?)Named(await SaveWindowAsync(), "first").Attribute("Canvas.Left"));
	}

	/// <summary>Arrow keys and a drag move every selected Canvas child by the same distance, as one undo step.</summary>
	[Fact]
	public async Task MewUIDesigner_SeveralCanvasChildren_MoveTogetherWithKeysAndDrag()
	{
		await OpenWindowAsync("""
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="300">
			    <Canvas Name="surface">
			        <Button Name="first" Content="First" Width="80" Height="28" Canvas.Left="20" Canvas.Top="20" />
			        <Canvas Name="inner" Width="160" Height="80" Canvas.Left="140" Canvas.Top="20">
			            <Button Name="nested" Content="Nested" Width="80" Height="28" Canvas.Left="10" Canvas.Top="10" />
			        </Canvas>
			        <Button Name="third" Content="Third" Width="80" Height="28" Canvas.Left="20" Canvas.Top="160" />
			    </Canvas>
			</Window>
			""");
		async Task<(double X, double Y)[]> PositionsAsync()
		{
			var window = await SaveWindowAsync();
			return new[] { "first", "inner", "nested", "third" }.Select(name => Named(window, name))
				.Select(e => ((double)e.Attribute("Canvas.Left")!, (double)e.Attribute("Canvas.Top")!)).ToArray();
		}

		// The nested button moves with its container, so its own position stays.
		await SelectAsync("first,inner,nested");
		var pressed = await app.InvokeAsync("od.design-canvas.press-key", "Right");
		Assert.True(pressed.GetProperty("accepted").GetBoolean(), pressed.ToString());
		Assert.Equal(new[] { (21d, 20d), (141d, 20d), (10d, 10d), (20d, 160d) }, await PositionsAsync());
		Assert.Equal(new[] { "first", "inner", "nested" }, await SelectedIdsAsync());
		await app.InvokeAsync("od.mewui-designer.undo");
		Assert.Equal(new[] { (20d, 20d), (140d, 20d), (10d, 10d), (20d, 160d) }, await PositionsAsync());

		// A drag of one selected element takes the other along. Snapping may change the distance, not make it differ.
		await SelectAsync("first,third");
		var root = (await app.InvokeAsync("od.designer.tree")).GetProperty("root");
		static IEnumerable<JsonElement> Flatten(JsonElement node) => node.GetProperty("children").EnumerateArray().SelectMany(Flatten).Prepend(node);
		var node = Flatten(root).Single(n => n.GetProperty("Id").GetString() == "first");
		var drag = await app.InvokeAsync("od.design-canvas.drag", node.GetProperty("X").GetDouble() + 10, node.GetProperty("Y").GetDouble() + 10, 33, 47);
		Assert.Equal("first", drag.GetProperty("dragged").GetString());
		var moved = await PositionsAsync();
		var (dx, dy) = (moved[0].X - 20, moved[0].Y - 20);
		Assert.InRange(dx, 20, 46);
		Assert.InRange(dy, 34, 60);
		Assert.Equal(new[] { (20 + dx, 20 + dy), (140d, 20d), (10d, 10d), (20 + dx, 160 + dy) }, moved);
		Assert.Equal(new[] { "first", "third" }, await SelectedIdsAsync());
		await app.InvokeAsync("od.mewui-designer.undo");
		Assert.Equal(new[] { (20d, 20d), (140d, 20d), (10d, 10d), (20d, 160d) }, await PositionsAsync());
	}

	static string WithDockPanel(string source)
	{
		const string original = "<StackPanel Name=\"statusBar\">\n      <Label Name=\"statusText\" Text=\"Ready\"/>\n    </StackPanel>";
		const string replacement = "<DockPanel Name=\"statusBar\">\n      <Label Name=\"statusText\" Text=\"Ready\"/>\n    </DockPanel>";
		var normalized = source.Replace("\r\n", "\n", StringComparison.Ordinal);
		Assert.Contains(original, normalized, StringComparison.Ordinal);
		return normalized.Replace(original, replacement, StringComparison.Ordinal);
	}

	[Fact]
	public async Task MewUIDesigner_MoveCanvasChild_PersistsRelativeCanvasCoordinatesAndUndoes()
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host only wires up the macOS and Windows render backends so far.");
		await File.WriteAllTextAsync(designerPath, """
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <Canvas Name="surface"><Button Name="moveMe" Content="Move" /></Canvas>
			</Window>
			""");
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		await WaitForDesignerAsync();

		// DevFlow invokes the exact committed-drag mapping with a design-space delta. It avoids
		// conflating this source mutation test with host-window focus and native injection.
		var moved = await app.InvokeAsync("od.mewui-designer.canvas.move", "moveMe", 70, 35);
		Assert.True(moved.GetProperty("success").GetBoolean(), moved.ToString());
		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("canUndo").GetBoolean(), status.ToString());
		var saved = await app.InvokeAsync("od.file.save", designerPath);
		Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		var movedText = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.Matches("<Button(?=[^>]*Name=\"moveMe\")(?=[^>]*Canvas.Left=\"[1-9][0-9]*(?:\\.[0-9]+)?\")(?=[^>]*Canvas.Top=\"[1-9][0-9]*(?:\\.[0-9]+)?\")", movedText);
		Assert.DoesNotMatch("<Button(?=[^>]*Name=\"moveMe\")(?=[^>]*(?:Width|Height)=)", movedText);

		var undone = await app.InvokeAsync("od.mewui-designer.undo");
		Assert.True(undone.GetProperty("canRedo").GetBoolean(), undone.ToString());
		Assert.True((await app.InvokeAsync("od.file.save", designerPath)).GetProperty("success").GetBoolean());
		var undoneText = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.DoesNotContain("Canvas.Left=", undoneText, StringComparison.Ordinal);
		Assert.DoesNotContain("Canvas.Top=", undoneText, StringComparison.Ordinal);
	}

	[Fact]
	public async Task MewUIDesigner_ResizeCanvasChild_PersistsDimensionsAndUndoes()
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host only wires up the macOS and Windows render backends so far.");
		await File.WriteAllTextAsync(designerPath, """
			<?xml version="1.0" encoding="utf-8"?>
			<Window xmlns="http://schemas.lextudio.com/mewui/2026" Class="MewUIFixture.MainWindow" Name="mainWindow" Width="480" Height="240">
			    <Canvas Name="surface"><Button Name="moveMe" Content="Move" /></Canvas>
			</Window>
			""");
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		Assert.True((await app.InvokeAsync("od.open-file", designerPath)).GetProperty("opened").GetBoolean());
		await WaitForDesignerAsync();
		var resized = await app.InvokeAsync("od.mewui-designer.canvas.resize", "moveMe", 140, 50);
		Assert.True(resized.GetProperty("success").GetBoolean(), resized.ToString());
		Assert.True((await app.InvokeAsync("od.file.save", designerPath)).GetProperty("success").GetBoolean());
		var resizedText = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.Matches("<Button(?=[^>]*Name=\"moveMe\")(?=[^>]*Width=\"140\")(?=[^>]*Height=\"50\")", resizedText);
		Assert.True((await app.InvokeAsync("od.mewui-designer.undo")).GetProperty("canRedo").GetBoolean());
		Assert.True((await app.InvokeAsync("od.file.save", designerPath)).GetProperty("success").GetBoolean());
		var undoneText = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.DoesNotContain("Width=\"140\"", undoneText, StringComparison.Ordinal);
		Assert.DoesNotContain("Height=\"50\"", undoneText, StringComparison.Ordinal);
	}

	[Fact]
	public async Task MewUIDesigner_DragToolboxItemOntoPreviewSurface_InsertsAndPersistsControl()
	{
		Assert.SkipUnless(OperatingSystem.IsMacOS() || OperatingSystem.IsWindows(), "The MewUI host only wires up the macOS and Windows render backends so far.");
		// Companion to WPF's/WinUI's/GTK's DragToolboxItem_On*_InsertsAndPersistsControl tests
		// (AddInTests.cs, GtkDesignerTests.cs): drives a REAL synthetic mouse drag from the
		// shared Tools pad onto the MewUI preview surface, exercising the DragDrop.DoDragDrop
		// wiring on the generic design view's (ContributedDesignerViewContent) toolbox/Preview() (added alongside this test -
		// previously only click-to-select existed on the preview, and od.mewui-designer.toolbox.insert
		// only covered the API shortcut).
		var openedProject = await app.ReopenSolutionAsync(projectPath);
		Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath);
		Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		var status = await WaitForDesignerAsync();
		Assert.True(status.GetProperty("active").GetBoolean(), status.ToString());
		var elementCountBefore = status.GetProperty("elementCount").GetInt32();

		await app.InvokeAsync("od.show-pad", "ToolsPad");
		await app.InvokeAsync("od.activate");
		// Fit first: the preview surface can be wider than the canvas viewport, and an element's
		// PointToScreen still reports the off-screen part - which put an edge-relative drop point
		// outside the designer entirely (observed landing on the Properties pad).
		await app.InvokeAsync("od.mewui-designer.fit");

		// Drop on toolRow's centre. Landing on one of its child Buttons is fine and intended:
		// ResolveDropTarget walks up from the hit, and a Button only has AllowDrop by inheritance
		// (which the portable resolver deliberately ignores), so the first EXPLICIT AllowDrop
		// ancestor - toolRow's own panel - is what receives the drop.
		JsonElement statusAfterDrop = default;
		var grew = false; var pointerEvents = "";
		for (int attempt = 1; attempt <= 4 && !grew; attempt++) {
			await app.InvokeAsync("od.activate");
			var (fromX, fromY) = await StableCenterAsync("od.mewui-designer.toolbox.query-item-bounds", "CheckBox");
			var (toX, toY) = await StableCenterAsync("od.mewui-designer.query-element-screen-bounds", "toolRow");
			await app.InvokeAsync("od.pointer-events", true);
			var pressed = await app.PressPointerAsync(fromX, fromY); Assert.True(pressed.GetProperty("ok").GetBoolean(), pressed.ToString());
			pointerEvents = (await app.InvokeAsync("od.pointer-events", false)).ToString();
			for (int step = 1; step <= 6; step++) {
				var t = step / 6.0;
				var moved = await app.DragMovePointerAsync(fromX + (toX - fromX) * t, fromY + (toY - fromY) * t);
				Assert.True(moved.GetProperty("ok").GetBoolean(), moved.ToString());
				await Task.Delay(150, TestContext.Current.CancellationToken);
			}
			var released = await app.ReleasePointerAsync(toX, toY); Assert.True(released.GetProperty("ok").GetBoolean(), released.ToString());

			grew = await OpenDevelopAppFixture.PollUntilAsync(async () => {
				statusAfterDrop = await app.InvokeAsync("od.mewui-designer.status");
				return statusAfterDrop.GetProperty("elementCount").GetInt32() > elementCountBefore;
			}, TimeSpan.FromSeconds(8), initialDelayMs: 50, maxDelayMs: 250);
		}
		Assert.True(grew, "Expected elementCount to grow after the drag-drop, even after retries.\nBefore: " + elementCountBefore + "\nPointer: " + pointerEvents + "\nAfter: " + statusAfterDrop);

		var saved = await app.InvokeAsync("od.file.save", designerPath); Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		var mxamlContent = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		Assert.Contains("<CheckBox ", mxamlContent);
	}

	async Task<(double X, double Y)> StableCenterAsync(string action, string name)
	{
		(double X, double Y)? previous = null;
		for (int sample = 0; sample < 20; sample++) {
			var bounds = await app.InvokeAsync(action, name);
			Assert.True(bounds.GetProperty("success").GetBoolean(), bounds.ToString());
			var current = (bounds.GetProperty("centerX").GetDouble(), bounds.GetProperty("centerY").GetDouble());
			if (previous == current) return current;
			previous = current;
			await Task.Delay(150, TestContext.Current.CancellationToken);
		}
		Assert.Fail(action + " " + name + " never reported stable bounds; last " + previous);
		return default;
	}

	[Fact]
	public async Task MewUIDesigner_ItemsCollectionEditor_UsesThePropertiesPadAndPersistsOneUndoableEdit()
	{
		var openedProject = await app.ReopenSolutionAsync(projectPath); Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath); Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		await WaitForDesignerAsync();
		var selected = await app.InvokeAsync("od.mewui-designer.select", "statusList"); Assert.True(selected.GetProperty("success").GetBoolean(), selected.ToString());

		// A cold or restarting MewUI host can refuse the first list-edit call; retry briefly rather
		// than turn a transient host start into a red lane.
		async Task<JsonElement> EditItemsAsync(string script) {
			JsonElement result = default;
			for (int attempt = 1; attempt <= 5; attempt++) {
				result = await app.InvokeAsync("od.mewui-designer.properties.edit-items", "$items", script);
				if (!result.TryGetProperty("success", out var ok) || ok.GetBoolean()) return result;
				await Task.Delay(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
			}
			return result;
		}

		// This presses the real Items row's editor button. The script adds two source-owned list
		// entries then moves the second first; it must travel through the MewUI adapter and host.
		var edited = await EditItemsAsync("add:-1:Ready;add:0:Working;up:1");
		Assert.True(edited.GetProperty("success").GetBoolean(), edited.ToString());
		Assert.True(edited.GetProperty("committed").GetBoolean(), edited.ToString());
		Assert.Equal(new[] { "Working", "Ready" }, edited.GetProperty("after").EnumerateArray().Select(item => item.GetString()));

		var saved = await app.InvokeAsync("od.file.save", designerPath); Assert.True(saved.GetProperty("success").GetBoolean(), saved.ToString());
		var mxaml = await File.ReadAllTextAsync(designerPath, TestContext.Current.CancellationToken);
		// Assert.Matches truncates the value; keep the whole saved file in the message, so a failure on a slow
		// runner shows whether the edit was missing from the file or written in another shape.
		Assert.True(System.Text.RegularExpressions.Regex.IsMatch(mxaml, "<ListBox Name=\"statusList\">\\s*<Item>Working</Item>\\s*<Item>Ready</Item>\\s*</ListBox>"),
			"The saved file does not hold the edited statusList (save " + saved + "):\n" + mxaml);
		var undone = await app.InvokeAsync("od.mewui-designer.undo"); Assert.True(undone.GetProperty("canRedo").GetBoolean(), undone.ToString());
		var afterUndo = await EditItemsAsync("cancel");
		Assert.Empty(afterUndo.GetProperty("before").EnumerateArray());
		var redone = await app.InvokeAsync("od.mewui-designer.redo"); Assert.False(redone.GetProperty("canRedo").GetBoolean(), redone.ToString());
		var afterRedo = await EditItemsAsync("cancel");
		Assert.Equal(new[] { "Working", "Ready" }, afterRedo.GetProperty("before").EnumerateArray().Select(item => item.GetString()));
	}

	[Fact]
	public async Task MewUIDesigner_SourceView_SharesTheDesignerToolbox_AndPlacesDroppedItems()
	{
		// The .mxaml Source half of a Design/Source document: the Tools pad keeps the MewUI list, and
		// a dropped control becomes an element on its own line in the panel under the drop point.
		var openedProject = await app.ReopenSolutionAsync(projectPath); Assert.True(openedProject.GetProperty("success").GetBoolean(), openedProject.ToString());
		var opened = await app.InvokeAsync("od.open-file", designerPath); Assert.True(opened.GetProperty("opened").GetBoolean(), opened.ToString());
		var status = await WaitForDesignerAsync();
		var countBefore = status.GetProperty("elementCount").GetInt32();

		// On the "New" button inside the horizontal toolRow: the new control goes after it, in toolRow.
		// The designer hands the Source view its canonical text on the switch, so plan against that.
		var current = (await app.InvokeAsync("od.file.query-vs-text-buffer", designerPath)).GetProperty("text").GetString()!;
		var onNewButton = current.IndexOf("Name=\"newButton\"", StringComparison.Ordinal);
		var dropped = await app.InvokeAsync("od.file.drop-toolbox-item", designerPath, onNewButton, "CheckBox");
		Assert.True(dropped.GetProperty("success").GetBoolean() && dropped.GetProperty("inserted").GetBoolean(), dropped.ToString());
		var text = dropped.GetProperty("text").GetString()!;
		Assert.True(NextLineIsSibling(text, "Name=\"newButton\"", "<CheckBox />"), "the CheckBox is not on its own line after newButton:\n" + text);

		var pad = await app.InvokeAsync("od.tools-pad.status");
		Assert.Equal("AvalonEditViewContent", pad.GetProperty("activeView").GetString());
		Assert.True(pad.GetProperty("hostsSharedToolbox").GetBoolean(), "the Source half lost the MewUI toolbox: " + pad);
		Assert.Equal("ContributedDesignerViewContent", pad.GetProperty("sharedToolboxOwner").GetString());

		// A Label is not a container, and neither is a full content control: dropping into the
		// QuickNotes heading's line goes to the root panel instead, never inside the Label.
		var onHeading = text.IndexOf("Text=\"QuickNotes\"", StringComparison.Ordinal);
		var second = await app.InvokeAsync("od.file.drop-toolbox-item", designerPath, onHeading, "Button");
		Assert.True(second.GetProperty("inserted").GetBoolean(), second.ToString());
		var afterSecond = second.GetProperty("text").GetString()!;
		Assert.True(NextLineIsSibling(afterSecond, "Name=\"heading\"", "<Button />"), "the Button is not on its own line after the heading:\n" + afterSecond);

		JsonElement designed = default;
		Assert.True(await OpenDevelopAppFixture.PollUntilAsync(async () => {
			designed = await app.InvokeAsync("od.mewui-designer.status");
			return designed.GetProperty("elementCount").GetInt32() == countBefore + 2;
		}, TimeSpan.FromSeconds(15)), "the designer did not pick up the two dropped controls: " + designed);
		await app.InvokeAsync("od.file.revert-all-dirty");
		await app.InvokeAsync("od.close-active-view");
	}

	/// <summary>Whether the line after the one holding <paramref name="marker"/> is exactly
	/// <paramref name="markup"/>, at that line's indentation.</summary>
	static bool NextLineIsSibling(string text, string marker, string markup)
	{
		var lines = text.Replace("\r\n", "\n").Split('\n');
		var at = Array.FindIndex(lines, line => line.Contains(marker, StringComparison.Ordinal));
		if (at < 0 || at + 1 >= lines.Length) return false;
		var indent = lines[at][..(lines[at].Length - lines[at].TrimStart().Length)];
		return lines[at + 1] == indent + markup;
	}

	async Task<JsonElement> WaitForHostChangeAsync(int previousPid, string windowClassName)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30); JsonElement last = default;
		while (DateTime.UtcNow < deadline) { last = await app.InvokeAsync("od.mewui-designer.status"); if (last.TryGetProperty("active", out var active) && active.GetBoolean() && last.GetProperty("hostProcessId").GetInt32() is var pid && pid != 0 && pid != previousPid && last.GetProperty("hostRecoveryCount").GetInt32() > 0 && last.GetProperty("windowClassName").GetString() == windowClassName) return last; await Task.Delay(100, TestContext.Current.CancellationToken); }
		return last;
	}

	async Task<JsonElement> WaitForDesignerAsync(string? windowClassName = null)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
		JsonElement last = default;
		while (DateTime.UtcNow < deadline) {
			last = await app.InvokeAsync("od.mewui-designer.status");
			if (last.TryGetProperty("active", out var active) && active.GetBoolean()
				&& last.TryGetProperty("toolboxHosted", out var tools) && tools.GetBoolean()
				&& last.TryGetProperty("outlineHosted", out var outline) && outline.GetBoolean()
				&& (windowClassName is null || last.TryGetProperty("windowClassName", out var className) && className.GetString() == windowClassName)) return last;
			await Task.Delay(100, TestContext.Current.CancellationToken);
		}
		return last;
	}

	public async ValueTask DisposeAsync()
	{
		// Close the documents first: the app outlives this class, and a tab still open on a deleted
		// file fails the next time the workbench initializes its views.
		try { await app.InvokeAsync("od.close-all-document-views"); } catch { }
		try { Directory.Delete(workDir, true); } catch { }
	}
}

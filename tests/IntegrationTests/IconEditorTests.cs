using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Icon Editor add-in in the installed IDE: an in-process extension's binary document editor for .ico files. Moved
/// from the OpenDevelop repository's integration suite with the add-in.
/// </summary>
public sealed class IconEditorTests() : AddInTestBase("IconEditor", "ICSharpCode.IconEditor.addin")
{
    // The Icon Editor (an in-process extension's binary document editor): a valid icon opens with no error and an
    // unchanged save writes the same bytes back; a corrupt one shows its error in the editor.
    [Fact]
    public async Task IconEditor_OpensIcons_AndReportsCorruptOnes()
    {
        const string editor = "ICSharpCode.IconEditor.IconDocumentEditor";
        string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "od-icon-editor-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(folder);
        var ct = TestContext.Current.CancellationToken;
        // A 1x1 32-bit icon: ICONDIR, one ICONDIRENTRY, BITMAPINFOHEADER (double height), one BGRA pixel, AND mask row.
        byte[] icon = [
            0, 0, 1, 0, 1, 0,
            1, 1, 0, 0, 1, 0, 32, 0, 48, 0, 0, 0, 22, 0, 0, 0,
            40, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 1, 0, 32, 0, 0, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 255, 255,
            0, 0, 0, 0,
        ];
        string valid = System.IO.Path.Combine(folder, "App.ico");
        string corrupt = System.IO.Path.Combine(folder, "Broken.ico");
        await System.IO.File.WriteAllBytesAsync(valid, icon, ct);
        await System.IO.File.WriteAllBytesAsync(corrupt, [0, 0, 1, 0, 1, 0, 1, 1, 0, 0, 1, 0, 32, 0, 48, 0, 0, 0, 22, 0, 0, 0, 7, 0, 0, 0], ct);
        async Task<string> ReadErrorAsync(bool expectError)
        {
            string text = "";
            for (int i = 0; i < 100; i++) {
                var result = await Ide.InvokeAsync("od.extension-tool-window.read", editor, "errorText");
                if (result.GetProperty("success").GetBoolean()) {
                    text = result.GetProperty("text").GetString() ?? "";
                    if ((text.Length > 0) == expectError)
                        return text;
                }
                await Task.Delay(100, ct);
            }
            return text;
        }
        try {
            var opened = await Ide.InvokeAsync("od.open-file", valid);
            Assert.Equal("ICSharpCode.SharpDevelop.Extensibility.ExtensionEditorView", opened.GetProperty("viewContentType").GetString());
            Assert.Equal("", await ReadErrorAsync(expectError: false));
            Assert.False((await Ide.InvokeAsync("od.file.is-dirty", valid)).GetProperty("isDirty").GetBoolean());
            Assert.True((await Ide.InvokeAsync("od.file.save", valid)).GetProperty("success").GetBoolean());
            Assert.Equal(icon, await System.IO.File.ReadAllBytesAsync(valid, ct));
            await Ide.InvokeAsync("od.close-all-document-views");

            opened = await Ide.InvokeAsync("od.open-file", corrupt);
            Assert.Equal("ICSharpCode.SharpDevelop.Extensibility.ExtensionEditorView", opened.GetProperty("viewContentType").GetString());
            Assert.NotEqual("", await ReadErrorAsync(expectError: true));
        } finally {
            await Ide.InvokeAsync("od.close-all-document-views");
            try { System.IO.Directory.Delete(folder, true); } catch (System.IO.IOException) { }
        }
    }
}

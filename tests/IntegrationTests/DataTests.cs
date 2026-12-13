using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The Data add-in (Database Explorer) in the installed IDE: an in-process OpenDevelop.Extensibility extension. Moved from
/// the OpenDevelop repository's integration suite with the add-in.
/// </summary>
public sealed class DataTests() : AddInTestBase("ICSharpCode.Data.Addin", "ICSharpCode.Data.Addin.addin")
{
    [Fact]
    public async Task DatabaseExplorer_ShowsAsAnExtensionToolWindow()
    {
        // The Database Explorer is an extension tool window whose content is the add-in's own WPF control (connection
        // tool bar and database tree).
        const string window = "ICSharpCode.Data.Addin.DatabaseExplorerToolWindow";
        var shown = await Ide.InvokeAsync("od.show-pad", "DatabaseExplorerToolWindow");
        Assert.True(shown.GetProperty("found").GetBoolean(), shown.ToString());
        JsonElement panel = default;
        for (int i = 0; i < 100; i++) {
            panel = await Ide.InvokeAsync("od.extension-tool-window.read", window, "dockPanel");
            if (panel.GetProperty("success").GetBoolean())
                break;
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
        Assert.True(panel.GetProperty("success").GetBoolean(), "The Database Explorer did not render: " + panel);
    }

    [Fact]
    public async Task SQLiteDriver_BrowsesTablesViewsAndForeignKeys()
    {
        // A database file made with Microsoft.Data.Sqlite from the test; the add-in's SQLite driver (found by the
        // DatabaseDriver folder scan, with its bundled native SQLite) opens it read-only.
        string file = Path.Combine(Path.GetTempPath(), "od-data-" + Guid.NewGuid().ToString("N") + ".db");
        try {
            using (var connection = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + file + ";Pooling=False")) {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE Author (Id INTEGER PRIMARY KEY, Name VARCHAR(40) NOT NULL);" +
                    "CREATE TABLE Book (Id INTEGER PRIMARY KEY, Title TEXT, AuthorId INTEGER REFERENCES Author(Id));" +
                    "CREATE VIEW BookTitles AS SELECT Title FROM Book;";
                command.ExecuteNonQuery();
            }
            var result = await Ide.InvokeAsync("od.data.browse", "SQLite", file);
            Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
            var main = result.GetProperty("databases").EnumerateArray().Single(d => d.GetProperty("name").GetString() == "main");
            var tables = main.GetProperty("tables").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!);
            Assert.Equal(new[] { "Author", "Book" }, tables.Keys.Order());
            Assert.Equal(new[] { "Id", "Title", "AuthorId" }, tables["Book"].GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal(new[] { "Id" }, tables["Book"].GetProperty("keys").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal(new[] { "Author" }, tables["Book"].GetProperty("constraints").EnumerateArray().Select(c => c.GetString()));
            Assert.Equal(new[] { "BookTitles" }, main.GetProperty("views").EnumerateArray().Select(v => v.GetString()));

            var missing = await Ide.InvokeAsync("od.data.browse", "SQLite", file + ".missing");
            Assert.False(missing.GetProperty("success").GetBoolean(), missing.ToString());
            Assert.False(File.Exists(file + ".missing"), "Browsing must not create a database file.");
        } finally {
            File.Delete(file);
        }
    }
}

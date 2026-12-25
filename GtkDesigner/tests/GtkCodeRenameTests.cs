using ICSharpCode.GtkDesigner;
using Xunit;

namespace GtkDesigner.Tests;

public class GtkCodeRenameTests
{
	const string Ui = "/app/Windows/Main.ui";

	static IReadOnlyDictionary<string, string> Rename(string? template, string oldId, string newId, params (string Path, string Text)[] sources)
		=> GtkCodeRename.Rename(sources.ToDictionary(source => source.Path, source => source.Text), Ui, template, oldId, newId);

	[Fact]
	public void ConnectedFieldOfATemplate_IsRenamedWithItsUses()
	{
		const string panel = "namespace App;\npublic partial class Panel {\n\t[Gtk.Connect(\"run\")] private Gtk.Button _run;\n\tpartial void Initialize() { _run.OnClicked += (_, args) => run_clicked(_run, args); }\n\tvoid Other(string _run) { _run.Trim(); }\n}\n";
		const string rest = "namespace App { partial class Panel { void Show() => _run.Label = \"run\"; } class Else { int _run; int Get() => _run; } }";
		var changed = Rename("Panel", "run", "start", ("/app/Panel.cs", panel), ("/app/Panel.More.cs", rest));
		Assert.Equal("namespace App;\npublic partial class Panel {\n\t[Gtk.Connect(\"start\")] private Gtk.Button _start;\n\tpartial void Initialize() { _start.OnClicked += (_, args) => run_clicked(_start, args); }\n\tvoid Other(string _run) { _run.Trim(); }\n}\n", changed["/app/Panel.cs"]);
		Assert.Equal("namespace App { partial class Panel { void Show() => _start.Label = \"run\"; } class Else { int _run; int Get() => _run; } }", changed["/app/Panel.More.cs"]);
		var back = Rename("Panel", "start", "run", ("/app/Panel.cs", changed["/app/Panel.cs"]), ("/app/Panel.More.cs", changed["/app/Panel.More.cs"]));
		Assert.Equal(panel, back["/app/Panel.cs"]);
		Assert.Equal(rest, back["/app/Panel.More.cs"]);
	}

	[Fact]
	public void ConnectedFieldWithItsOwnName_KeepsIt()
	{
		var changed = Rename("Panel", "run", "start", ("/app/Panel.cs", "class Panel { [Connect(\"run\")] Gtk.Button action; void A() => action.Hide(); }"));
		Assert.Equal("class Panel { [Connect(\"start\")] Gtk.Button action; void A() => action.Hide(); }", Assert.Single(changed).Value);
	}

	[Fact]
	public void ConnectWithoutAnId_TakesItFromTheField()
	{
		var changed = Rename("Panel", "run", "start", ("/app/Panel.cs", "class Panel { [Connect] Gtk.Button run; [Connect] Gtk.Button other; void A() => run.Hide(); }"));
		Assert.Equal("class Panel { [Connect] Gtk.Button start; [Connect] Gtk.Button other; void A() => start.Hide(); }", Assert.Single(changed).Value);
	}

	[Fact]
	public void NameOfAnotherMember_IsRefused()
	{
		var refused = Assert.Throws<ArgumentException>(() => Rename("Panel", "run", "start", ("/app/Panel.cs", "class Panel { [Connect(\"run\")] Gtk.Button _run; int _start; }")));
		Assert.Contains("_start", refused.Message);
	}

	[Fact]
	public void LookUpInTheBuilder_IsRenamedWhereTheFileIsThisOne()
	{
		const string lookUp = "class C { object A(Gtk.Builder b) { var s = \"run\"; return b.GetObject(\"run\"); } ";
		const string renamed = "class C { object A(Gtk.Builder b) { var s = \"run\"; return b.GetObject(\"start\"); } ";
		var changed = Rename(null, "run", "start",
			("/app/Windows/Main.cs", lookUp + "}"),
			("/app/Windows/Main.ui.cs", lookUp + "}"),
			("/app/Program.cs", lookUp + "string P = \"Windows/Main.ui\"; }"),
			("/app/Both.cs", lookUp + "string P = \"Main.ui\", Q = \"Other.ui\"; }"),
			("/app/Longer.cs", lookUp + "string P = \"NotMain.ui\"; }"),
			("/app/None.cs", lookUp + "}"));
		Assert.Equal(new[] { "/app/Program.cs", "/app/Windows/Main.cs" }, changed.Keys.Order(StringComparer.Ordinal));
		Assert.Equal(renamed + "}", changed["/app/Windows/Main.cs"]);
		Assert.Equal(renamed + "string P = \"Windows/Main.ui\"; }", changed["/app/Program.cs"]);
	}
}

using System.IO;
using System.Text;
using ResourceEditor.ViewModels;
using Xunit;

namespace ResourceEditor.Tests;

public sealed class ResXDocumentTests
{
	/// <summary>A localizable form, with entries of every kind and one that nobody but its project knows.</summary>
	const string file = """
		<?xml version="1.0" encoding="utf-8"?>
		<root>
		  <!-- KEEP ME: texts of the main window -->
		  <resheader name="resmimetype">
		    <value>text/microsoft-resx</value>
		  </resheader>
		  <resheader name="version">
		    <value>2.0</value>
		  </resheader>
		  <resheader name="reader">
		    <value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
		  </resheader>
		  <resheader name="writer">
		    <value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value>
		  </resheader>
		  <assembly alias="System.Windows.Forms" name="System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089" />
		  <data name="Zebra" xml:space="preserve">
		    <value>Last letter first</value>
		    <comment>Shown in the title</comment>
		  </data>
		  <!-- second group -->
		  <data name="Apple" xml:space="preserve">
		    <value>  two spaces
		and a line</value>
		  </data>
		  <data name="Logo" type="System.Resources.ResXFileRef, System.Windows.Forms">
		    <value>a.ico;System.Drawing.Icon, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a</value>
		  </data>
		  <data name="Missing" type="System.Resources.ResXFileRef, System.Windows.Forms">
		    <value>..\pictures\gone.png;System.Drawing.Bitmap, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a</value>
		  </data>
		  <data name="Nothing" type="System.Resources.ResXNullRef, System.Windows.Forms">
		    <value />
		  </data>
		  <data name="Number" type="System.Int32, mscorlib">
		    <value>42</value>
		  </data>
		  <data name="Own" type="Demo.Money, Demo">
		    <value>12 EUR</value>
		  </data>
		  <metadata name="$this.Localizable" type="System.Boolean, mscorlib">
		    <value>True</value>
		  </metadata>
		  <data name="button1.Location" type="System.Drawing.Point, System.Drawing">
		    <value>12, 34</value>
		  </data>
		  <data name="&gt;&gt;button1.Name" xml:space="preserve">
		    <value>button1</value>
		  </data>
		  <data name="Picture" type="System.Drawing.Bitmap, System.Drawing" mimetype="application/x-microsoft.net.object.bytearray.base64">
		    <value>
		        iVBORw0K
		        GgoAAAAN
		</value>
		  </data>
		  <data name="Old" mimetype="application/x-microsoft.net.object.binary.base64">
		    <value>AAEAAAD/</value>
		  </data>
		</root>
		""";

	static ResXDocument Load(string text, Encoding encoding = null)
	{
		encoding ??= new UTF8Encoding(false);
		return new ResXDocument(new MemoryStream([.. encoding.Preamble, .. encoding.GetBytes(text)]));
	}

	static byte[] SavedBytes(ResXDocument document)
	{
		// Longer than the result, as the file before can be.
		var stream = new MemoryStream();
		stream.Write(new byte[100_000]);
		stream.Position = 0;
		document.Save(stream);
		return stream.ToArray();
	}

	static string Saved(ResXDocument document) => Encoding.UTF8.GetString(SavedBytes(document));
	static ResXDocument.Entry Find(ResXDocument document, string name) => document.Entries.Single(entry => entry.Name == name);

	public static TheoryData<string, bool> Formats => new() { { "\n", false }, { "\r\n", false }, { "\n", true }, { "\r\n", true } };

	[Theory, MemberData(nameof(Formats))]
	public void Nothing_changes_without_an_edit(string newLine, bool mark)
	{
		var text = file.ReplaceLineEndings(newLine) + newLine;
		var encoding = new UTF8Encoding(mark);
		Assert.Equal([.. encoding.Preamble, .. encoding.GetBytes(text)], SavedBytes(Load(text, encoding)));
	}

	[Theory, MemberData(nameof(Formats))]
	public void Only_the_edited_text_changes(string newLine, bool mark)
	{
		var text = file.ReplaceLineEndings(newLine);
		var document = Load(text, new UTF8Encoding(mark));
		Find(document, "Zebra").SetText("Ünder & <over>");
		Assert.Equal(text.Replace("Last letter first", "Ünder &amp; &lt;over&gt;"), Saved(document).TrimStart('\uFEFF'));
	}

	[Fact]
	public void Utf16_stays()
	{
		var text = file.Replace("utf-8", "utf-16");
		Assert.Equal([.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes(text)], SavedBytes(Load(text, Encoding.Unicode)));
	}

	[Fact]
	public void Declared_encoding_stays_and_other_letters_become_references()
	{
		var text = file.Replace("utf-8", "iso-8859-1").Replace("Shown in", "Gezeigt über");
		Assert.Equal(Encoding.Latin1.GetBytes(text), SavedBytes(Load(text, Encoding.Latin1)));
		var document = Load(text, Encoding.Latin1);
		Find(document, "Zebra").SetText("é 中");
		Assert.Equal(text.Replace("Last letter first", "é &#x4E2D;"), Encoding.Latin1.GetString(SavedBytes(document)));
	}

	[Fact]
	public void File_that_is_not_in_its_encoding_is_not_opened()
	{
		var text = file.Replace("Shown in", "Gezeigt über");
		Assert.ThrowsAny<Exception>(() => Load(text, Encoding.Latin1));
	}

	[Fact]
	public void Rename_keeps_type_value_and_comment()
	{
		var document = Load(file);
		foreach (var name in new[] { "Zebra", "Logo", "Nothing", "Number", "Own", "Old" }) Find(document, name).Name = name + "2";
		var expected = file;
		foreach (var name in new[] { "Zebra", "Logo", "Nothing", "Number", "Own", "Old" }) expected = expected.Replace($"name=\"{name}\"", $"name=\"{name}2\"");
		Assert.Equal(expected, Saved(document));
	}

	[Fact]
	public void Removed_entry_takes_only_its_own_lines()
	{
		var document = Load(file);
		document.Remove(Find(document, "Number"));
		Assert.Equal(file.ReplaceLineEndings("\n").Replace("""

			  <data name="Number" type="System.Int32, mscorlib">
			    <value>42</value>
			  </data>
			""".ReplaceLineEndings("\n"), ""), Saved(document));
	}

	[Fact]
	public void Added_entries_come_last_and_can_be_read_again()
	{
		var document = Load(file);
		var text = document.Add("New");
		text.SetText("one\r\ntwo");
		text.Comment = "why";
		document.Add("Flag").SetBoolean(true);
		document.Add("Icon").SetBytes([1, 2, 3], "System.Drawing.Icon, System.Drawing", "application/x-microsoft.net.object.bytearray.base64");
		document.Add("Data").SetBytes([4], "System.Byte[], mscorlib", null);
		Assert.Equal(file.ReplaceLineEndings("\n").Replace("</root>", """
			  <data name="New" xml:space="preserve">
			    <value>one
			two</value>
			    <comment>why</comment>
			  </data>
			  <data name="Flag" xml:space="preserve" type="System.Boolean, mscorlib">
			    <value>True</value>
			  </data>
			  <data name="Icon" xml:space="preserve" type="System.Drawing.Icon, System.Drawing" mimetype="application/x-microsoft.net.object.bytearray.base64">
			    <value>AQID</value>
			  </data>
			  <data name="Data" xml:space="preserve" type="System.Byte[], mscorlib">
			    <value>BA==</value>
			  </data>
			</root>
			""".ReplaceLineEndings("\n")), Saved(document));
	}

	[Fact]
	public void Comment_is_added_changed_and_removed()
	{
		var document = Load(file);
		var apple = Find(document, "Apple");
		apple.Comment = "fruit";
		Assert.Contains("and a line</value>\n    <comment>fruit</comment>\n  </data>", Saved(document));
		apple.Comment = "";
		Assert.Equal(file.ReplaceLineEndings("\n"), Saved(document));
		Find(document, "Zebra").Comment = "Title";
		Assert.Equal(file.ReplaceLineEndings("\n").Replace("Shown in the title", "Title"), Saved(document));
	}

	/// <summary>What pasting does: the copy has the attributes of the original.</summary>
	[Theory, InlineData("Picture"), InlineData("Old")]
	public void Copied_value_keeps_its_kind(string name)
	{
		var document = Load(file);
		var original = Find(document, name);
		var copy = document.Add("Copy");
		copy.SetBytes(Convert.FromBase64String(original.Value.Trim()), original.Type, original.MimeType);
		copy = Find(Load(Saved(document)), "Copy");
		Assert.Equal((original.Type, original.MimeType), (copy.Type, copy.MimeType));
		Assert.Equal(Convert.FromBase64String(original.Value.Trim()), Convert.FromBase64String(copy.Value));
	}

	[Fact]
	public void Empty_file_becomes_a_resource_file()
	{
		var document = Load("");
		document.Add("A").SetText("b");
		var again = Load(Saved(document));
		Assert.Equal("b", Find(again, "A").Value);
		Assert.Contains("text/microsoft-resx", Saved(again));
	}

	[Fact]
	public void Carriage_returns_in_a_value_stay()
	{
		var text = "<root>\n  <data name=\"A\">\n    <value>a&#xD;\nb</value>\n  </data>\n</root>";
		Assert.Equal(text, Saved(Load(text)));
	}
}

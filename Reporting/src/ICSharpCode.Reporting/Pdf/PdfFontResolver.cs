using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using PdfSharp.Fonts;

namespace ICSharpCode.Reporting.Pdf
{
	/// <summary>
	/// Gives PDFsharp the installed fonts, which it does not look for itself. They come from WPF, so the PDF file has the fonts of the preview
	/// on every system. PDFsharp takes only TrueType outlines; for any other font, one that is not installed, or one without the characters
	/// of a text there is another font.
	/// </summary>
	sealed class PdfFontResolver : IFontResolver
	{
		/// <summary>Where to look first for another font: Latin fonts of Windows, macOS and Linux, then fonts with Chinese characters.</summary>
		static readonly string[] otherFamilies = {
			"Arial", "Liberation Sans", "DejaVu Sans", "Microsoft YaHei", "Arial Unicode MS", "WenQuanYi Micro Hei", "WenQuanYi Zen Hei",
		};

		static readonly string[] neededTables = { "OS/2", "cmap", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "name", "post" };

		/// <summary>The font files by face name, null for a font that PDFsharp cannot take.</summary>
		static readonly ConcurrentDictionary<string, byte[]> files = new ConcurrentDictionary<string, byte[]>();
		static readonly ConcurrentDictionary<(string Family, bool Bold, bool Italic, string Characters), string> families
			= new ConcurrentDictionary<(string, bool, bool, string), string>();

		/// <summary>PDFsharp has one resolver for the whole process, which cannot be changed after the first font.</summary>
		public static void Register()
		{
			if (GlobalFontSettings.FontResolver == null)
				GlobalFontSettings.FontResolver = new PdfFontResolver();
		}

		/// <summary>The family itself if it has all characters of the text, otherwise the first one that has them.</summary>
		public static string FamilyFor(string family, bool bold, bool italic, string text)
		{
			var characters = new SortedSet<int>((text ?? "").EnumerateRunes().Where(rune => !Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune)).Select(rune => rune.Value));
			string key = string.Concat(characters.Select(char.ConvertFromUtf32));
			return families.GetOrAdd((family, bold, italic, key), _ => Find(family, bold, italic, characters)
				?? (Find(family, bold, italic, Array.Empty<int>()) ?? family));
		}

		static string Find(string family, bool bold, bool italic, ICollection<int> characters)
		{
			return new[] { family }.Concat(otherFamilies).Concat(Fonts.SystemFontFamilies.Select(installed => installed.Source))
				.FirstOrDefault(name => Face(name, bold, italic) is { } face && characters.All(face.CharacterToGlyphMap.ContainsKey) && FontFile(face) != null);
		}

		static GlyphTypeface Face(string family, bool bold, bool italic)
		{
			var typeface = new Typeface(new FontFamily(family), italic ? FontStyles.Italic : FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
			return typeface.TryGetGlyphTypeface(out var face) ? face : null;
		}

		static string FaceName(GlyphTypeface face) => face.FontUri.AbsoluteUri;

		public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic)
		{
			if (Find(familyName, isBold, isItalic, Array.Empty<int>()) is not { } family)
				return null;
			var face = Face(family, isBold, isItalic);
			return new FontResolverInfo(FaceName(face), face.StyleSimulations.HasFlag(StyleSimulations.BoldSimulation), face.StyleSimulations.HasFlag(StyleSimulations.ItalicSimulation));
		}

		public byte[] GetFont(string faceName) => files[faceName];

		static byte[] FontFile(GlyphTypeface face) => files.GetOrAdd(FaceName(face), _ => {
			try {
				using (var stream = face.GetFontStream()) {
					var file = new MemoryStream();
					stream.CopyTo(file);
					return SingleFont(file.ToArray(), int.TryParse(face.FontUri.Fragment.TrimStart('#'), out int index) ? index : 0);
				}
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
				return null;
			}
		});

		/// <summary>One font of a file with TrueType outlines as a file of its own, null if there is none. PDFsharp does not read font collections.</summary>
		internal static byte[] SingleFont(byte[] file, int index)
		{
			uint Number(int at) => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
			int start = 0;
			if (Encoding.ASCII.GetString(file, 0, 4) == "ttcf") {
				if (index >= Number(8))
					return null;
				start = checked((int)Number(12 + 4 * index));
			}
			int count = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(start + 4));
			var tables = Enumerable.Range(0, count).Select(table => start + 12 + 16 * table).ToList();
			if (neededTables.Except(tables.Select(entry => Encoding.ASCII.GetString(file, entry, 4))).Any())
				return null;

			// The header stays the same except for the places of the tables. Their checksums do not depend on these.
			var font = new MemoryStream();
			font.Write(file, start, 12 + 16 * count);
			var place = new byte[4];
			for (int table = 0; table < count; table++) {
				int offset = checked((int)Number(tables[table] + 8)), length = checked((int)Number(tables[table] + 12));
				BinaryPrimitives.WriteUInt32BigEndian(place, (uint)font.Length);
				font.Position = 12 + 16 * table + 8;
				font.Write(place);
				font.Position = font.Length;
				font.Write(file, offset, length);
				font.SetLength((font.Length + 3) & ~3L);
			}
			var result = font.ToArray();
			// Version 1.0: fonts of macOS may have "true" there instead.
			BinaryPrimitives.WriteUInt32BigEndian(result, 0x00010000);
			return result;
		}
	}
}

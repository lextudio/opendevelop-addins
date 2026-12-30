// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Drawing;
using System.Linq;
using System.Text;
using ICSharpCode.Reporting.BaseClasses;
using ICSharpCode.Reporting.Interfaces.Export;
using ICSharpCode.Reporting.PageBuilder.ExportColumns;
using PdfSharp.Drawing;
using PdfSharp.Drawing.Layout;

namespace ICSharpCode.Reporting.Pdf
{
	/// <summary>
	/// Description of PdfHelper.
	/// </summary>
	public static class PdfHelper
	{
		
		public static void WriteText(XTextFormatter textFormatter,Point columnLocation, ExportText exportColumn)
		{
			var font = PdfHelper.CreatePdfFont(exportColumn);
			var rect = new Rectangle(columnLocation,exportColumn.DesiredSize).ToXRect();
			textFormatter.Alignment = XParagraphAlignment(exportColumn);
		
			var text = BreakLines(exportColumn.Text,font,rect.Width);
			var spaceAbove = TextDrawer.SpaceAbove(exportColumn.ContentAlignment);
			// Moved and not cut: the formatter leaves out a line for which the height is too small by a rounding.
			if (spaceAbove > 0)
				rect.Y += Math.Max(0,rect.Height - TextHeight(text,font,rect.Width)) * spaceAbove;

			textFormatter.DrawString(text,
			                         font,
			                         CreateBrush(exportColumn.ForeColor),
			                         rect, XStringFormats.TopLeft);
		}
		
		
		/// <summary>The height of the lines that XTextFormatter makes of a text; it does not tell it. It breaks a line at a blank.</summary>
		static double TextHeight(string text,XFont font,double width)
		{
			int lines = 0;
			using (var graphics = XGraphics.CreateMeasureContext(new XSize(width,width),XGraphicsUnit.Point,XPageDirection.Downwards)) {
				double blank = graphics.MeasureString("x x",font).Width - graphics.MeasureString("xx",font).Width;
				foreach (var line in text.Replace("\r\n","\n").Split('\n')) {
					lines++;
					double used = 0;
					foreach (var word in line.Split(new []{' ','\t'},StringSplitOptions.RemoveEmptyEntries)) {
						double wordWidth = graphics.MeasureString(word,font).Width;
						if (used > 0 && used + wordWidth > width) {
							lines++;
							used = 0;
						}
						used += wordWidth + blank;
					}
				}
			}
			return lines * font.GetHeight();
		}


		/// <summary>XTextFormatter breaks a line only at a blank. Chinese and Japanese have none, so their lines are broken here.</summary>
		internal static string BreakLines(string text,XFont font,double width)
		{
			if (String.IsNullOrEmpty(text) || !text.Any(IsIdeographic))
				return text;
			using (var graphics = XGraphics.CreateMeasureContext(new XSize(width,width),XGraphicsUnit.Point,XPageDirection.Downwards)) {
				return String.Join("\n",text.Split('\n').Select(line => line.Any(IsIdeographic) ? BreakLine(line,font,width,graphics) : line));
			}
		}


		static string BreakLine(string line,XFont font,double width,XGraphics graphics)
		{
			var result = new StringBuilder();
			double used = 0;
			int start = 0;
			for (int i = 1; i <= line.Length; i++) {
				if (i < line.Length && !CanBreak(line[i - 1],line[i]))
					continue;
				var part = line.Substring(start,i - start);
				start = i;
				// A blank at the end of the line needs no room. The formatter adds the same widths; the little less is for its rounding.
				if (used > 0 && used + graphics.MeasureString(part.TrimEnd(),font).Width > width - 0.1) {
					while (result.Length > 0 && result[result.Length - 1] == ' ')
						result.Length--;
					result.Append('\n');
					used = 0;
				}
				result.Append(part);
				used += graphics.MeasureString(part,font).Width;
			}
			return result.ToString();
		}


		static bool CanBreak(char before,char after)
		{
			if (Char.IsHighSurrogate(before) || Char.IsWhiteSpace(after) || NotAtLineStart.Contains(after) || NotAtLineEnd.Contains(before))
				return false;
			return Char.IsWhiteSpace(before) || IsIdeographic(before) || IsIdeographic(after);
		}


		// Korean is written with blanks. The surrogates are those of the rare Chinese characters.
		static bool IsIdeographic(char c)
		{
			return c >= '\u2E80' && c <= '\u9FFF' || c >= '\uF900' && c <= '\uFAFF' || c >= '\uFF00' && c <= '\uFFEF'
				|| c >= '\uD840' && c <= '\uD88F' || Char.IsLowSurrogate(c);
		}


		const string NotAtLineStart = "\u3001\u3002\uFF0C\uFF0E\uFF1A\uFF1B\uFF1F\uFF01\u30FB\u30FC\u2026\u2014\u201D\u2019\uFF09\u300B\u3009\u300D\u300F\u3011\u3015\uFF3D\uFF5D\uFF05,.:;?!)]}%"
			+ "\u3041\u3043\u3045\u3047\u3049\u3063\u3083\u3085\u3087\u30A1\u30A3\u30A5\u30A7\u30A9\u30C3\u30E3\u30E5\u30E7";
		const string NotAtLineEnd = "\u201C\u2018\uFF08\u300A\u3008\u300C\u300E\u3010\u3014\uFF3B\uFF5B([{";


		static XFont CreatePdfFont(IExportColumn exportColumn)
		{
			var textColumn = (ExportText)exportColumn;
			var font = textColumn.Font;
			PdfFontResolver.Register();
			// The styles have the same values in both.
			return new XFont(PdfFontResolver.FamilyFor(font.FontFamily.Name, font.Bold, font.Italic, textColumn.Text), font.SizeInPoints, (XFontStyleEx)(int)font.Style);
		}
		
		
		static XColor ToXColor (Color color){
			return XColor.FromArgb(color.R,color.G,color.B);
		}
		
		
		
//		public static void DrawRectangle (IExportColumn column, XGraphics graphics) {
//			FillRectangle(column.DisplayRectangle,column.FrameColor,graphics);
//		}
		
		
		public static void FillRectangle(XRect rect,Color color,XGraphics graphics) {
			graphics.DrawRectangle(new XSolidBrush(ToXColor(color)),rect);
		}
		
		public static void DrawBorder (XRect rect,IExportColumn column,XGraphics graphics) {
			var pen = 	new XPen(ToXColor(column.ForeColor),1);
			rect.Inflate(new XSize(2,2));
			graphics.DrawRectangle(pen,rect);
		}
		
		
		public static XPen PdfPen(IExportGraphics column) {
			return new XPen(ToXColor(column.ForeColor),column.Thickness);
		}
		
		
		public static XPen CreatePen(IExportGraphics exportRectangle)
		{
			var pen = PdfHelper.PdfPen(exportRectangle);
			pen.DashStyle = PdfHelper.DashStyle(exportRectangle);
			return pen;
		}
		
		
		public static XSolidBrush CreateBrush(Color color) {
			return new XSolidBrush(ToXColor(color));
		}
		
		
		public static XLineCap LineCap (IExportGraphics column) {
			return XLineCap.Round;
		}
		
		
		public static XParagraphAlignment XParagraphAlignment (ExportText exportColumn) {
			switch (exportColumn.TextAlignment) {
				case System.Windows.TextAlignment.Left:
					return PdfSharp.Drawing.Layout.XParagraphAlignment.Left;
				case System.Windows.TextAlignment.Center:
					return PdfSharp.Drawing.Layout.XParagraphAlignment.Center;
				case System.Windows.TextAlignment.Right:
					return PdfSharp.Drawing.Layout.XParagraphAlignment.Right;
				case System.Windows.TextAlignment.Justify:
					return PdfSharp.Drawing.Layout.XParagraphAlignment.Justify;
			}
			return PdfSharp.Drawing.Layout.XParagraphAlignment.Left;
		}
		
		
		public static XDashStyle DashStyle (IExportGraphics column) {
			XDashStyle style = XDashStyle.Solid;
			
			switch (column.DashStyle) {
				case System.Drawing.Drawing2D.DashStyle.Solid:
					style = XDashStyle.Solid;
					break;
				case System.Drawing.Drawing2D.DashStyle.Dash:
					style  = XDashStyle.Dash;
					break;
				case System.Drawing.Drawing2D.DashStyle.Dot:
					style = XDashStyle.Dot;
					break;
				case System.Drawing.Drawing2D.DashStyle.DashDot:
					style = XDashStyle.DashDot;
					break;
				case System.Drawing.Drawing2D.DashStyle.DashDotDot:
					style = XDashStyle.DashDotDot;
					break;
				case System.Drawing.Drawing2D.DashStyle.Custom:
					
					break;
				default:
					throw new Exception("Invalid value for DashStyle");
			}
			return style;
		}
		
		
		public static Point LocationRelToParent (IExportColumn column) {
			return new Point(column.Parent.Location.X + column.Location.X,
			                 column.Parent.Location.Y + column.Location.Y);
		}
	}
}

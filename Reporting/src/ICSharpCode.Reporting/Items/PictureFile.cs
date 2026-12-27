using System;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace ICSharpCode.Reporting.Items
{
	/// <summary>
	/// The picture file of an image item. As in SharpDevelop 4 a report has its full path and its path relative to the report, and the
	/// relative one comes first, so a report can be moved together with its pictures.
	/// </summary>
	public static class PictureFile
	{
		/// <summary>What the placeholder of a picture that is not there says; {0} is the name of the file.</summary>
		public static string NotFoundText {get;set;} = "Picture not found: {0}";


		/// <summary>The path relative to the report, null for a report without a folder.</summary>
		public static string RelativeTo (string reportFileName,string imageFileName)
		{
			if (string.IsNullOrEmpty(imageFileName) || !Path.IsPathFullyQualified(imageFileName) || !Path.IsPathFullyQualified(reportFileName ?? ""))
				return null;
			return Path.GetRelativePath(Path.GetDirectoryName(reportFileName),imageFileName);
		}


		/// <summary>The place of the file; it need not exist.</summary>
		public static string AbsoluteFileName (string reportFileName,string relativeFileName,string imageFileName)
		{
			var relative = FromReport(reportFileName,relativeFileName);
			return relative != null && File.Exists(relative) ? relative : FromReport(reportFileName,imageFileName);
		}


		static string FromReport (string reportFileName,string fileName)
		{
			if (string.IsNullOrEmpty(fileName))
				return null;
			// A report from Windows has backslashes.
			if (Path.DirectorySeparatorChar != '\\')
				fileName = fileName.Replace('\\',Path.DirectorySeparatorChar);
			return Path.IsPathFullyQualified(reportFileName ?? "") ? Path.GetFullPath(fileName,Path.GetDirectoryName(reportFileName)) : fileName;
		}


		/// <summary>The picture, or null if the file is not there or not a picture. The file is not kept open.</summary>
		public static Image Load (string fileName)
		{
			try {
				using (var picture = Image.FromStream(new MemoryStream(File.ReadAllBytes(fileName))))
					return new Bitmap(picture);
			} catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException
			                            or NotSupportedException or System.Runtime.InteropServices.ExternalException) {
				return null;
			}
		}


		public static string NotFound (string fileName)
		{
			return string.Format(CultureInfo.CurrentCulture,NotFoundText,Path.GetFileName(fileName));
		}
	}
}

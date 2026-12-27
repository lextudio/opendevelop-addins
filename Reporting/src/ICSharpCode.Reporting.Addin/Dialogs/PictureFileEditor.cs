using System;
using System.IO;
using ICSharpCode.Reporting.Addin.DesignableItems;
using Microsoft.Win32;
using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.Reporting.Addin.Dialogs
{
	/// <summary>Chooses the file of a picture.</summary>
	public class PictureFileEditor:DialogButtonEditor
	{
		protected override string EditValue(PropertyItem propertyItem, string value)
		{
			return ChooseFile((propertyItem.Instance as BaseImageItem)?.AbsoluteFileName ?? value) ?? value;
		}


		/// <summary>The chosen file, or null after Cancel. The dialog begins in the folder of the current one.</summary>
		internal static string ChooseFile(string current)
		{
			const string pictures = "*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff";
			var dialog = new OpenFileDialog { Filter = pictures + "|" + pictures, CheckFileExists = true };
			if (File.Exists(current))
				dialog.InitialDirectory = Path.GetDirectoryName(current);
			return dialog.ShowDialog() == true ? dialog.FileName : null;
		}
	}
}

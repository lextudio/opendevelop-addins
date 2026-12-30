using System;
using System.IO;
using System.Windows.Media.Imaging;

namespace ResourceEditor.Views
{
	static class PictureDecoder
	{
		/// <summary>Null for bytes that are no picture or a damaged one.</summary>
		public static BitmapSource TryDecode(byte[] bytes)
		{
			try {
				using var stream = new MemoryStream(bytes);
				var image = new BitmapImage();
				image.BeginInit();
				image.CacheOption = BitmapCacheOption.OnLoad;
				image.StreamSource = stream;
				image.EndInit();
				image.Freeze();
				return image;
			} catch (Exception) {
				// Every decoder reports damaged bytes in its own way: NotSupportedException, FileFormatException,
				// EndOfStreamException, ArgumentException, OverflowException, COMException. None may end the IDE.
				return null;
			}
		}
	}
}

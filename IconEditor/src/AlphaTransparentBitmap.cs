using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ICSharpCode.IconEditor
{
	public static class AlphaTransparentBitmap
	{
		const int BMP_MARK = 19778;

		public unsafe static BitmapSource LoadAlphaTransparentBitmap(Stream stream)
		{
			const int knownHeaderSize = 4 * 3 + 2 * 2 + 4;
			const int MAXSIZE = ushort.MaxValue;

			using (BinaryReader r = new BinaryReader(stream))
			{
				if (r.ReadUInt16() != BMP_MARK)
					throw new ArgumentException("The specified file is not a bitmap!");
				r.ReadInt32();
				r.ReadInt32();
				r.ReadInt32();

				int biSize = r.ReadInt32();
				if (biSize <= knownHeaderSize)
					throw new ArgumentException("biSize invalid: " + biSize);
				if (biSize > 2048)
					throw new ArgumentException("biSize too high: " + biSize);
				int width = r.ReadInt32();
				int height = r.ReadInt32();
				if (width < 0 || height < 0)
					throw new ArgumentException("width and height must be >= 0");
				if (width > MAXSIZE || height > MAXSIZE)
					throw new ArgumentException("width and height must be < " + ushort.MaxValue);
				if (r.ReadInt16() != 1)
					throw new ArgumentException("biPlanes invalid");
				if (r.ReadInt16() != 32)
					throw new ArgumentException("Only 32bit bitmaps are supported!");
				if (r.ReadInt32() != 0)
					throw new ArgumentException("Only uncompressed bitmaps are supported!");

				r.ReadBytes(biSize - knownHeaderSize);

				var bmp = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
				bmp.Lock();
				try
				{
					uint* startPos = (uint*)bmp.BackBuffer.ToPointer();
					int stride = bmp.BackBufferStride;
					uint* linePtr = startPos + (height - 1) * (stride / 4);
					for (int y = 0; y < height; y++)
					{
						uint* endPtr = linePtr + width;
						for (uint* p = linePtr; p < endPtr; p++)
						{
							*p = r.ReadUInt32();
						}
						linePtr -= stride / 4;
					}
					// Without this the bitmap keeps its empty front buffer, which is what WPF shows on Windows.
					bmp.AddDirtyRect(new Int32Rect(0, 0, width, height));
				}
				finally
				{
					bmp.Unlock();
				}
				return bmp;
			}
		}
	}
}

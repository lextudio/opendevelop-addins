using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ResourceEditor.Views;
using Xunit;

namespace ResourceEditor.Tests;

public sealed class PictureDecoderTests
{
	static byte[] Png()
	{
		var pixels = new byte[16 * 16 * 4];
		new Random(1).NextBytes(pixels);
		var encoder = new PngBitmapEncoder();
		encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, pixels, 16 * 4)));
		using var stream = new MemoryStream();
		encoder.Save(stream);
		return stream.ToArray();
	}

	[Fact]
	public void Whole_picture_is_shown()
	{
		var image = PictureDecoder.TryDecode(Png());
		Assert.NotNull(image);
		Assert.Equal((16, 16), (image.PixelWidth, image.PixelHeight));
	}

	[Fact]
	public void Picture_cut_after_its_header_is_not_shown() => Assert.Null(PictureDecoder.TryDecode(Png()[..33]));

	[Fact]
	public void Damaged_picture_never_throws()
	{
		var png = Png();
		for (int length = 0; length < png.Length; length += 7)
			PictureDecoder.TryDecode(png[..length]);
		for (int i = 0; i < png.Length; i += 5) {
			var damaged = (byte[])png.Clone();
			damaged[i] ^= 0x55;
			PictureDecoder.TryDecode(damaged);
		}
	}
}

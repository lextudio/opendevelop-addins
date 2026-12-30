using ICSharpCode.WorkflowDesigner;
using Xunit;

namespace WorkflowDesigner.Host.Tests;

public sealed class FileFormatTests
{
	[Theory]
	[InlineData("<a>\r\n  <b />\r\n</a>\r\n", "<a>\n  <c />\n</a>", "<a>\r\n  <c />\r\n</a>\r\n")]
	[InlineData("<a>\n  <b />\n</a>", "<a>\r\n  <c />\r\n</a>", "<a>\n  <c />\n</a>")]
	[InlineData("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<a>\r\n</a>", "<a>\n  <c />\n</a>", "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<a>\r\n  <c />\r\n</a>")]
	[InlineData("<a />", "<a>\n</a>", "<a>\n</a>")]
	[InlineData("", "<a>\n</a>", "<a>\n</a>")]
	public void Text_gets_the_form_of_the_file(string original, string written, string expected) =>
		Assert.Equal(expected, FileFormat.Restore(written, original));
}

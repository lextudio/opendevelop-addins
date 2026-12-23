using LeXtudio.MewUI.Xaml;
using Xunit;

public class MxamlColorTextTests
{
	static uint? Named(string name) => name switch { "RebeccaPurple" => 0xFF663399u, "Transparent" => 0x00FFFFFFu, _ => null };

	[Theory]
	[InlineData("#336699", "#336699")]
	[InlineData("#FF336699", "#336699")]
	[InlineData("#80336699", "rgba(51,102,153,0.502)")]
	[InlineData("RebeccaPurple", "#663399")]
	[InlineData("Transparent", "rgba(255,255,255,0)")]
	[InlineData("NoSuchColour", null)]
	[InlineData("#12", null)]
	public void MxamlColour_BecomesCssText(string value, string? css) => Assert.Equal(css, MxamlColorText.ToCss(value, Named));

	[Theory]
	[InlineData("rgba(51,102,153,0.502)", "#80336699")]
	[InlineData("rgba(51, 102, 153, 1)", "#336699")]
	[InlineData("rgb(1,2,3)", "#010203")]
	[InlineData("rgba(0,0,0,0)", "#00000000")]
	// Already MXAML: eight digits keep alpha first.
	[InlineData("#80336699", "#80336699")]
	[InlineData("CornflowerBlue", "CornflowerBlue")]
	// Not a colour: passed on for the document to reject.
	[InlineData("rgba(300,0,0,1)", "rgba(300,0,0,1)")]
	[InlineData("rgba(1,2,3,2)", "rgba(1,2,3,2)")]
	[InlineData("rgb(1,2)", "rgb(1,2)")]
	public void CssColour_BecomesMxamlText(string css, string value) => Assert.Equal(value, MxamlColorText.FromCss(css));

	[Fact]
	public void EveryAlpha_SurvivesTheRoundTrip()
	{
		for (var alpha = 0; alpha < 255; alpha++) {
			var value = "#" + alpha.ToString("X2") + "336699";
			Assert.Equal(value, MxamlColorText.FromCss(MxamlColorText.ToCss(value, Named)!));
		}
	}
}

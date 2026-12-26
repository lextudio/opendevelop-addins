using System.Xml.Linq;
using ICSharpCode.CppBinding.Project;
using Xunit;

namespace CppBinding.Tests;

public sealed class CppPlatformsTests
{
    [Theory]
    [InlineData("AnyCPU", "Win32 x64", "x64")]
    [InlineData("arm64", "x64 ARM64", "ARM64")]
    [InlineData("x86", "x64 Win32", "Win32")]
    [InlineData("AnyCPU", "Win32", "Win32")]
    [InlineData("AnyCPU", "", null)]
    public void Choose(string wanted, string platforms, string? expected)
        => Assert.Equal(expected, CppPlatforms.Choose(platforms.Split(' ', System.StringSplitOptions.RemoveEmptyEntries), wanted));

    [Fact]
    public void ReadsTheProjectConfigurations()
        => Assert.Equal(["x64", "ARM64"], CppPlatforms.Read(XDocument.Parse("""
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003"><ItemGroup>
              <ProjectConfiguration Include="Debug|x64" /><ProjectConfiguration Include="Release|x64" /><ProjectConfiguration Include="Debug|ARM64" />
            </ItemGroup></Project>
            """)));
}

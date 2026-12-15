using ICSharpCode.ContainerManager;
using Xunit;

namespace ContainerManager.Tests;

public class DockerfileTemplateTests
{
	[Fact]
	public void UsesSolutionContextAndSelectedFramework()
	{
		string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "solution"));
		string project = Path.Combine(root, "Web App", "Web App.csproj");
		Assert.True(DockerfileTemplate.TryCreate(root, project, "Web.App", ["net11.0", "net10.0"], out var text));
		Assert.Contains("\"Web App/Web App.csproj\"", text);
		Assert.Contains("\"-f\", \"net11.0\"", text);
		Assert.Contains("mcr.microsoft.com/dotnet/aspnet:11.0", text);
		Assert.Contains("ENTRYPOINT [\"dotnet\", \"Web.App.dll\"]", text);
	}

	[Fact]
	public void RejectsUnsupportedFrameworkAndProjectOutsideContext()
	{
		string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "solution"));
		Assert.False(DockerfileTemplate.TryCreate(root, Path.Combine(root, "app.csproj"), "app", ["net48"], out _));
		Assert.False(DockerfileTemplate.TryCreate(root, Path.Combine(root, "..", "app.csproj"), "app", ["net10.0"], out _));
	}
}

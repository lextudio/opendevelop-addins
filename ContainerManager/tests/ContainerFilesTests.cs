// The menu of a lens is an evaluation API of OpenDevelop.
#pragma warning disable ODEXT003
using ICSharpCode.ContainerManager;
using OpenDevelop.Containers;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using OpenDevelop.Extensibility.Editor;
using Xunit;

namespace ContainerManager.Tests;

/// <summary>Which images and services the lenses find in Dockerfiles and Compose files, and how they match what exists.</summary>
public class ContainerFilesTests
{
	static string At(string text, ContainerReference r) => text.Substring(r.Start, r.Length);

	[Theory]
	[InlineData("/x/Dockerfile", true, false)]
	[InlineData("/x/api.Dockerfile", true, false)]
	[InlineData("/x/compose.yaml", false, true)]
	[InlineData("/x/docker-compose.override.yml", false, true)]
	[InlineData("C:\\x\\compose.yml", false, true)]
	[InlineData("/x/composer.yml", false, false)]
	[InlineData("/x/other.yaml", false, false)]
	public void Files(string path, bool dockerfile, bool compose)
	{
		Assert.Equal(dockerfile, ContainerFiles.IsDockerfile(path));
		Assert.Equal(compose, ContainerFiles.IsCompose(path));
	}

	[Fact]
	public void DockerfileImages()
	{
		string text = "# FROM commented\r\nARG VERSION=3.20\nARG NONE\nFROM --platform=linux/arm64 alpine:${VERSION} AS base\nRUN echo \\\n  FROM nowhere\nFROM $NONE\n"
			+ "FROM mcr.microsoft.com/dotnet/sdk:10.0 as build\nARG VERSION=1\nFROM base\nFROM scratch\nfrom nginx\n";
		var found = ContainerFiles.Find("/x/Dockerfile", text);
		Assert.Equal(new[] { "alpine:3.20", "mcr.microsoft.com/dotnet/sdk:10.0", "nginx" }, found.Select(f => f.Image));
		Assert.Equal(new[] { "alpine:${VERSION}", "mcr.microsoft.com/dotnet/sdk:10.0", "nginx" }, found.Select(f => At(text, f)));
	}

	const string Compose = """
		# The shop
		x-common: &common
		  image: not-a-service
		services:
		  web:
		    image: "nginx:${TAG:-1.27}"   # the front
		    ports:
		      - "8080:80"
		      - target: 90
		    volumes:
		      - ./site:/usr/share/nginx/html
		      - /anonymous
		    depends_on:
		      - db
		  db:
		    container_name: shop-database
		    image: postgres:${PG}
		    environment:
		      POSTGRES_PASSWORD: secret
		      POSTGRES_DB: 'shop'
		  worker:
		    build: .
		    environment:
		      - MODE=fast
		  cache:
		    image: ${UNKNOWN}

		volumes:
		  data:
		    image: no
		""";

	[Fact]
	public void ComposeServicesAndImages()
	{
		var found = ContainerFiles.Find("/work/My Shop/compose.yaml", Compose, name => name == "PG" ? "17" : null);
		Assert.Equal(new[] { "web", "db", "worker", "cache" }, found.Where(f => f.IsService).Select(f => f.Service));
		Assert.Equal(new[] { "nginx:1.27", "postgres:17" }, found.Where(f => !f.IsService).Select(f => f.Image));
		Assert.Equal(new[] { "\"nginx:${TAG:-1.27}\"", "postgres:${PG}" }, found.Where(f => !f.IsService).Select(f => At(Compose, f)));
		var web = found[0];
		Assert.Equal("web", At(Compose, web));
		Assert.Equal("myshop-web-1", web.ContainerName);
		Assert.Equal(new[] { "8080:80" }, web.Ports);
		Assert.Equal(new[] { Path.GetFullPath("/work/My Shop/site") + ":/usr/share/nginx/html" }, web.Volumes);
		var db = found.Single(f => f.Service == "db" && f.IsService);
		Assert.Equal("shop-database", db.ContainerName);
		Assert.Equal(new[] { "POSTGRES_PASSWORD=secret", "POSTGRES_DB=shop" }, db.Environment);
		Assert.Null(found.Single(f => f.Service == "worker").Image);
		Assert.Equal(new[] { "MODE=fast" }, found.Single(f => f.Service == "worker").Environment);
		Assert.Null(found.Single(f => f.Service == "cache").Image);
	}

	[Theory]
	[InlineData(".:/app", "/work/shop:/app")]
	[InlineData("..:/src", "/work:/src")]
	[InlineData("../data:/data:ro", "/work/data:/data:ro")]
	[InlineData("data:/data", "data:/data")]
	[InlineData("/abs:/data", "/abs:/data")]
	public void ComposeMounts(string mount, string expected)
	{
		var web = ContainerFiles.Find("/work/shop/compose.yaml", "services:\n  web:\n    volumes:\n      - " + mount + "\n")[0];
		string source = expected[..expected.IndexOf(':')];
		Assert.Equal((source.StartsWith('/') && source != "/abs" ? Path.GetFullPath(source) : source) + expected[expected.IndexOf(':')..], web.Volumes.Single());
	}

	[Fact]
	public void ComposeMountsInTheHomeFolder()
	{
		var web = ContainerFiles.Find("/work/shop/compose.yaml", "services:\n  web:\n    volumes:\n      - ~/data:/data\n")[0];
		Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/data:/data", web.Volumes.Single());
	}

	[Fact]
	public void ComposeDollars()
	{
		var web = ContainerFiles.Find("/w/compose.yaml", "services:\n  web:\n    environment:\n      - A=pa$$word\n      - B=$${X}\n      - C=${X:?needed}\n      - D=${X}$X\n", n => n == "X" ? "1" : "wrong")[0];
		Assert.Equal(new[] { "A=pa$word", "B=${X}", "D=11" }, web.Environment);
	}

	[Fact]
	public void CommasSurviveTheForm()
	{
		string[] values = { "JAVA=-agentlib:jdwp=transport=dt_socket,server=y", @"DIR=C:\temp\", "B=2" };
		Assert.Equal(values, FormData.Split(FormData.Join(values)));
		Assert.Equal(new[] { "a", "b" }, FormData.Split(" a, ,b,"));
	}

	[Fact]
	public void AFolderNameComposeCannotUseGivesNoPrefix()
	{
		var web = ContainerFiles.Find("/work/商店/compose.yaml", "services:\n  web:\n    image: nginx\n")[0];
		Assert.Equal("web-1", web.ContainerName);
		Assert.Matches(web.ContainerNames!, web.ContainerName);
	}

	[Fact]
	public void UnfinishedFilesDoNotThrow()
	{
		foreach (string text in new[] { "", "services:", "services:\n  web:\n    image:", "services:\n  web:\n    image: \"nginx", "\tservices:\n- a", "services:\n  'a\n    image: b" })
			for (int length = 0; length <= text.Length; length++)
				_ = ContainerFiles.Find("compose.yaml", text[..length]);
		for (int length = 0; length <= Compose.Length; length++)
			_ = ContainerFiles.Find("/x/compose.yaml", Compose[..length]);
	}

	[Theory]
	[InlineData("nginx", "docker.io/library/nginx:latest")]
	[InlineData("grafana/grafana:11", "docker.io/grafana/grafana:11")]
	[InlineData("localhost:5000/app", "localhost:5000/app:latest")]
	[InlineData("ghcr.io/a/b@sha256:12", "ghcr.io/a/b@sha256:12")]
	[InlineData("index.docker.io/library/redis:7", "docker.io/library/redis:7")]
	public void ImageNames(string image, string full) => Assert.Equal(full, ContainerFiles.Normalize(image));

	[Fact]
	public async Task LensTexts()
	{
		var runner = new FakeRunner { Respond = args => new CommandResult(0, string.Join(' ', args) switch {
			var a when a.StartsWith("system status") => """{"status":"running"}""",
			var a when a.StartsWith("list") => """[{"configuration":{"id":"shop-web-1","image":{"reference":"docker.io/library/nginx:1.27"},"publishedPorts":[{"hostPort":8080,"containerPort":80,"proto":"tcp"}]},"status":"running"},{"configuration":{"id":"other","image":{"reference":"docker.io/library/nginx:1.27"}},"status":"stopped"}]""",
			_ => "[]",
		}, "") };
		var service = new ContainerService(new ContainerEngineClient(new AppleContainerRuntime(() => "/c", runner)));
		Assert.Equal("container tool not found", ContainerLensText.ForImage(service, "nginx"));
		Assert.Equal("Icons.16x16.StatusError", ContainerLensText.IconForImage(service, "nginx"));
		await service.RefreshAsync();

		Assert.Equal("not pulled | 2 containers, 1 running", ContainerLensText.ForImage(service, "nginx:1.27"));
		Assert.Equal("not pulled", ContainerLensText.ForImage(service, "redis"));
		var web = ContainerFiles.Find("/w/shop/compose.yaml", "services:\n  web:\n    image: nginx:1.27\n  we:\n    image: b")[0];
		Assert.Equal("running, port 8080", ContainerLensText.ForService(service, ContainerLensText.ContainersNamed(service, web.ContainerNames!)));
		Assert.Empty(ContainerLensText.ContainersNamed(service, "^shop[-_]we([-_][0-9]+)?$"));
		Assert.Equal("no container", ContainerLensText.ForService(service, []));

		// The icon says the same at a glance.
		var all = ContainerLensText.ContainersOf(service, "nginx:1.27");
		Assert.Equal("Icons.16x16.CloudDownload", ContainerLensText.IconForImage(service, "redis"));
		Assert.Equal("Icons.16x16.StatusWarning", ContainerLensText.IconForService(service, all));
		Assert.Equal("Icons.16x16.StatusRunning", ContainerLensText.IconForService(service, all.Where(c => c.Status == ContainerStatus.Running).ToArray()));
		Assert.Equal("Icons.16x16.StatusStopped", ContainerLensText.IconForService(service, all.Where(c => c.Status == ContainerStatus.Stopped).ToArray()));
		Assert.Equal("Icons.16x16.StatusNotStarted", ContainerLensText.IconForService(service, []));
	}

	[Fact]
	public async Task LensMenus()
	{
		string state = "running";
		var runner = new FakeRunner { Respond = args => new CommandResult(0, string.Join(' ', args) switch {
			var a when a.StartsWith("system status") => """{"status":"running"}""",
			var a when a.StartsWith("list") => """[{"configuration":{"id":"shop-web-1","image":{"reference":"docker.io/library/nginx:1.27"}},"status":"STATE"}]""".Replace("STATE", state),
			_ => "[]",
		}, "") };
		var service = new ContainerService(new ContainerEngineClient(new AppleContainerRuntime(() => "/c", runner)));
		await service.RefreshAsync();
		string path = "/w/shop/compose.yaml", text = "services:\n  web:\n    image: nginx:1.27\n";
		var found = ContainerFiles.Find(path, text);
		var lens = new ContainerCodeLens(new ContainerActions(null!, service), true, ContainerReferenceTaggerProvider.Pack(found[0]));
		var context = new CodeElementContext(new TextDocumentSnapshot(path, text), new TextRange(found[0].Start, found[0].Length));

		Assert.Equal("running", (await lens.GetLabelAsync(context, default)).Text);
		var menu = await lens.GetMenuItemsAsync(context, default);
		Assert.Equal(new[] { "Stop shop-web-1", "Open Shell in shop-web-1", "Show Logs of shop-web-1", "New Container...", "Pull Image", "Open Container Manager" },
			menu.OfType<DynamicMenuCommand>().Select(m => m.DisplayName));

		state = "stopped";
		await ((DynamicMenuCommand)menu[0]).Callback(null!, default);
		Assert.Contains(runner.Calls, c => string.Join(' ', c) == "stop shop-web-1");
		Assert.Equal("stopped", (await lens.GetLabelAsync(context, default)).Text);
		Assert.Equal("Start shop-web-1", ((DynamicMenuCommand)(await lens.GetMenuItemsAsync(context, default))[0]).DisplayName);
	}
}

using OpenDevelop.PythonBinding;
using Xunit;

public sealed class PackageRestoreTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("PackageRestoreTests-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void TheSetting_IsOffAndAsksByDefault()
    {
        Assert.Equal(PythonSettings.RestoreAsk, PythonSettings.RestorePackagesSetting.DefaultValue);
        Assert.Equal(PackageRestoreDecision.Ask, PackageRestorePlan.Decide(PythonSettings.RestorePackagesSetting.DefaultValue));
    }

    [Theory]
    [InlineData(PythonSettings.RestoreOn, PackageRestoreDecision.Restore)]
    [InlineData(PythonSettings.RestoreOff, PackageRestoreDecision.Skip)]
    [InlineData(PythonSettings.RestoreAsk, PackageRestoreDecision.Ask)]
    [InlineData("", PackageRestoreDecision.Ask)]
    [InlineData(null, PackageRestoreDecision.Ask)]
    [InlineData("sometimes", PackageRestoreDecision.Ask)]
    public void TheSettingDecides(string? value, PackageRestoreDecision expected) => Assert.Equal(expected, PackageRestorePlan.Decide(value));

    [Fact]
    public void TheManifest_PrefersALockWithUv_ThenADeclaredProject_ThenRequirements()
    {
        Assert.Null(PackageRestorePlan.ManifestIn(folder, hasUv: true));

        File.WriteAllText(Path.Combine(folder, "requirements.txt"), "requests\n");
        Assert.Equal("requirements.txt", PackageRestorePlan.ManifestIn(folder, hasUv: false));

        // Only tool settings: nothing to install from it.
        File.WriteAllText(Path.Combine(folder, "pyproject.toml"), "[tool.ruff]\nline-length = 100\n");
        Assert.Equal("requirements.txt", PackageRestorePlan.ManifestIn(folder, hasUv: false));

        File.WriteAllText(Path.Combine(folder, "pyproject.toml"), "[tool.ruff]\n\n[project] # the app\nname = \"app\"\n");
        Assert.Equal("pyproject.toml", PackageRestorePlan.ManifestIn(folder, hasUv: false));

        File.WriteAllText(Path.Combine(folder, "uv.lock"), "version = 1\n");
        Assert.Equal("pyproject.toml", PackageRestorePlan.ManifestIn(folder, hasUv: false));
        Assert.Equal("uv.lock", PackageRestorePlan.ManifestIn(folder, hasUv: true));
    }

    [Fact]
    public void UvSync_NeedsNoEnvironment_AndFillsTheProjectsOwnWhenItHasOne()
    {
        Assert.False(PackageRestorePlan.NeedsEnvironment("uv.lock"));
        Assert.True(PackageRestorePlan.NeedsEnvironment("pyproject.toml"));
        Assert.True(PackageRestorePlan.NeedsEnvironment("requirements.txt"));

        var plain = PackageRestorePlan.StepFor("uv.lock", folder, null, null, "/bin/uv");
        Assert.Equal("/bin/uv", plain.Executable);
        Assert.Equal(["sync"], plain.Arguments);
        Assert.Empty(plain.Environment);

        var chosen = PackageRestorePlan.StepFor("uv.lock", folder, "/envs/app/bin/python", "/envs/app", "/bin/uv");
        Assert.Equal("/envs/app", chosen.Environment[PackageRestorePlan.UvProjectEnvironment]);

        Assert.Throws<ArgumentException>(() => PackageRestorePlan.StepFor("uv.lock", folder, null, null, null));
    }

    [Fact]
    public void PipSteps_InstallIntoTheEnvironmentsInterpreter_ThroughUvWhenItIsInstalled()
    {
        string requirements = Path.Combine(folder, "requirements.txt");
        var pip = PackageRestorePlan.StepFor("requirements.txt", folder, "/v/bin/python", "/v", null);
        Assert.Equal("/v/bin/python", pip.Executable);
        Assert.Equal(["-m", "pip", "install", "-r", requirements], pip.Arguments);

        var uv = PackageRestorePlan.StepFor("requirements.txt", folder, "/v/bin/python", "/v", "/bin/uv");
        Assert.Equal("/bin/uv", uv.Executable);
        Assert.Equal(["pip", "install", "--python", "/v/bin/python", "-r", requirements], uv.Arguments);

        var editable = PackageRestorePlan.StepFor("pyproject.toml", folder, "/v/bin/python", "/v", null);
        Assert.Equal(["-m", "pip", "install", "-e", folder], editable.Arguments);

        Assert.Throws<ArgumentException>(() => PackageRestorePlan.StepFor("requirements.txt", folder, null, null, "/bin/uv"));
    }

    [Fact]
    public void OnlyAVirtualEnvironment_TakesPackages()
    {
        string environment = Path.Combine(folder, ".venv");
        Directory.CreateDirectory(Path.Combine(environment, "bin"));
        Directory.CreateDirectory(Path.Combine(environment, "Scripts"));
        File.WriteAllText(Path.Combine(environment, "pyvenv.cfg"), "version = 3.12.4\n");
        Assert.Equal(environment, PackageRestorePlan.EnvironmentOf(Path.Combine(environment, "bin", "python")));
        Assert.Equal(environment, PackageRestorePlan.EnvironmentOf(Path.Combine(environment, "Scripts", "python.exe")));

        string system = Path.Combine(folder, "usr", "bin");
        Directory.CreateDirectory(system);
        Assert.Null(PackageRestorePlan.EnvironmentOf(Path.Combine(system, "python3")));
    }
}

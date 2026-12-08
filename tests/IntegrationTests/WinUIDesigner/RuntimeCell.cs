using System.Text.Json;
using Xunit;

namespace OpenDevelopAddIns.IntegrationTests;

/// <summary>
/// The WinUI-family runtimes a WinUI designer journey can target (the cells of OpenDevelop's integration suite). A test
/// declares its cell with <c>[Trait(RuntimeCell.TraitName, RuntimeCell.X)]</c> so a run can be selected per cell
/// (<c>-trait "Runtime=Uno"</c>), and asserts the backend the IDE reports with <see cref="AssertWinUIBackend"/>, so a
/// test that silently ran on another backend fails instead of passing.
/// </summary>
public static class RuntimeCell
{
    public const string TraitName = "Runtime";

    public const string MicrosoftWinUI = "MicrosoftWinUI";
    public const string Uno = "Uno";
    /// <summary>Windows App SDK projects rendered by the WinUI Surface host (<c>OD_WINUI_RUNTIME=surface</c>); it reports backend "WinUI" like the Microsoft host, so its tests also check the status text.</summary>
    public const string SurfaceWinUI = "SurfaceWinUI";

    /// <summary>The <c>backend</c> field <c>od.winui-designer.status</c> reports for a WinUI-family cell.</summary>
    public static string WinUIBackendName(string cell) => cell switch {
        MicrosoftWinUI => "WinUI",
        SurfaceWinUI => "WinUI",
        Uno => "Uno",
        _ => throw new ArgumentException("Not a WinUI-family cell: " + cell, nameof(cell)),
    };

    /// <summary>Fails when the WinUI designer is served by a different backend than the test's cell.</summary>
    public static void AssertWinUIBackend(JsonElement status, string cell)
    {
        Assert.True(status.TryGetProperty("backend", out var backend),
            "The WinUI designer status did not report a backend: " + status);
        Assert.True(string.Equals(WinUIBackendName(cell), backend.GetString(), StringComparison.OrdinalIgnoreCase),
            $"Expected the {cell} backend ('{WinUIBackendName(cell)}') but the designer reported '{backend.GetString()}'. Status: {status}");
    }
}

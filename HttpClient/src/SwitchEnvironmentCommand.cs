using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.HttpClient
{
    [Contribution]
    public sealed class SwitchEnvironmentCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("Switch HTTP Environment") {
            ItemId = "SwitchHttpEnvironment",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Order = 4,
        };

        protected override void Run(IClientContext context)
        {
            var envs = HttpEnvironmentManager.Environments;
            if (envs.Count == 0)
            {
                SD.MessageService.ShowMessage("No environments configured. Add http-client.env.json to your workspace.");
                return;
            }

            var names = new string[envs.Count];
            for (int i = 0; i < envs.Count; i++)
                names[i] = envs[i].Name;

            var current = HttpEnvironmentManager.ActiveEnvironment.Name;
            var selected = SD.MessageService.ShowCustomDialog(
                "Switch Environment",
                "Select environment:",
                0, 1,
                names);

            if (selected >= 0 && selected < envs.Count)
            {
                HttpEnvironmentManager.SetActiveEnvironment(envs[selected]);
                SD.MessageService.ShowMessage($"Switched to environment: {envs[selected].Name}");
            }
        }
    }
}

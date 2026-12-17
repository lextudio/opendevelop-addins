using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.HttpClient
{
    [Contribution]
    public sealed class ViewHistoryCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("View HTTP Request History") {
            ItemId = "ViewHttpHistory",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Order = 2,
        };

        protected override void Run(IClientContext context)
        {
            var history = HttpRequestHistory.GetHistory();
            if (string.IsNullOrEmpty(history))
            {
                SD.MessageService.ShowMessage("No request history yet.");
                return;
            }
            SD.FileService.NewFile("HttpHistory.txt", System.Text.Encoding.UTF8.GetBytes(history));
        }
    }

    [Contribution]
    public sealed class ClearHistoryCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("Clear HTTP Request History") {
            ItemId = "ClearHttpHistory",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Order = 3,
        };

        protected override void Run(IClientContext context)
        {
            HttpRequestHistory.Clear();
            SD.MessageService.ShowMessage("Request history cleared.");
        }
    }
}

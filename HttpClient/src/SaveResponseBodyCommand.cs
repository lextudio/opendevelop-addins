using System;
using System.IO;
using System.Net.Http;
using System.Text;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.HttpClient
{
    /// <summary>
    /// Saves the last response body to a file.
    /// </summary>
    public static class LastResponseStore
    {
        public static string? LastResponseBody { get; set; }
        public static string? LastContentType { get; set; }
    }

    [Contribution]
    public sealed class SaveResponseBodyCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("Save HTTP Response Body") {
            ItemId = "SaveHttpResponseBody",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Order = 5,
        };

        protected override void Run(IClientContext context)
        {
            if (string.IsNullOrEmpty(LastResponseStore.LastResponseBody))
            {
                SD.MessageService.ShowMessage("No response body to save. Send a request first.");
                return;
            }

            var ext = ".txt";
            var ct = LastResponseStore.LastContentType?.ToLowerInvariant() ?? "";
            if (ct.Contains("json")) ext = ".json";
            else if (ct.Contains("xml")) ext = ".xml";
            else if (ct.Contains("html")) ext = ".html";

            var content = Encoding.UTF8.GetBytes(LastResponseStore.LastResponseBody);
            SD.FileService.NewFile("ResponseBody" + ext, content);
        }
    }
}

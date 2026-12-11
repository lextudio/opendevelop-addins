using System;
using System.Text.Json;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Extensibility;
using ICSharpCode.SharpDevelop.Editor;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;

namespace OpenDevelop.HttpClient
{
    [Contribution]
    public sealed class FormatRequestBodyCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("Format HTTP Request Body") {
            ItemId = "FormatHttpBody",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            EnabledWhen = HttpClientExtension.HttpFileActive,
            Order = 15,
        };

        protected override void Run(IClientContext context)
        {
            var editor = SD.GetActiveViewContentService<ITextEditor>();
            if (editor is null)
            {
                SD.MessageService.ShowMessage("No active text editor.");
                return;
            }

            var text = editor.Document.Text;
            // Try to format JSON bodies
            // Simple approach: find JSON blocks and format them
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var result = new System.Text.StringBuilder();
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("{") || trimmed.StartsWith("["))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(trimmed);
                        var formatted = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
                        result.AppendLine(formatted);
                    }
                    catch
                    {
                        result.AppendLine(line);
                    }
                }
                else
                {
                    result.AppendLine(line);
                }
            }
            // AppendLine ended the last line too; keep the document's own ending.
            editor.Document.Text = result.ToString().TrimEnd('\r', '\n') + (text.EndsWith('\n') ? Environment.NewLine : "");
        }
    }
}

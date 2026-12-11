using System;
using System.Text;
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
    public sealed class IndentRequestBodyCommand : MainThreadCommand
    {
        public override CommandConfiguration CommandConfiguration => new("Indent HTTP Request Body") {
            ItemId = "IndentHttpBody",
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            EnabledWhen = HttpClientExtension.HttpFileActive,
            Order = 16,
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
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var result = new StringBuilder();
            var inBody = false;
            var bodyBuffer = new StringBuilder();

            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                // Detect start of body (after blank line following headers)
                if (string.IsNullOrEmpty(trimmed) && !inBody)
                {
                    // Flush any pending body
                    if (bodyBuffer.Length > 0)
                    {
                        result.Append(FormatBody(bodyBuffer.ToString()));
                        bodyBuffer.Clear();
                    }
                    inBody = true;
                    result.AppendLine(line);
                    continue;
                }

                if (inBody && !string.IsNullOrEmpty(trimmed))
                {
                    // Check if next request separator
                    if (trimmed.StartsWith("###"))
                    {
                        if (bodyBuffer.Length > 0)
                        {
                            result.Append(FormatBody(bodyBuffer.ToString()));
                            bodyBuffer.Clear();
                        }
                        inBody = false;
                        result.AppendLine(line);
                        continue;
                    }
                    bodyBuffer.AppendLine(line);
                }
                else
                {
                    if (bodyBuffer.Length > 0 && inBody)
                    {
                        result.Append(FormatBody(bodyBuffer.ToString()));
                        bodyBuffer.Clear();
                    }
                    inBody = false;
                    result.AppendLine(line);
                }
            }

            // Flush remaining body
            if (bodyBuffer.Length > 0)
            {
                result.Append(FormatBody(bodyBuffer.ToString()));
            }

            // AppendLine ended the last line too; keep the document's own ending.
            editor.Document.Text = result.ToString().TrimEnd('\r', '\n') + (text.EndsWith('\n') ? Environment.NewLine : "");
        }

        static string FormatBody(string body)
        {
            var trimmed = body.Trim();
            if (string.IsNullOrEmpty(trimmed)) return body;

            // Try JSON
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true }) + "\n";
            }
            catch { }

            // Try XML (basic)
            try
            {
                var xmlDoc = new System.Xml.XmlDocument();
                xmlDoc.LoadXml(trimmed);
                using var sw = new System.IO.StringWriter();
                using var xw = new System.Xml.XmlTextWriter(sw) { Formatting = System.Xml.Formatting.Indented };
                xmlDoc.WriteTo(xw);
                return sw.ToString() + "\n";
            }
            catch { }

            return body;
        }
    }
}

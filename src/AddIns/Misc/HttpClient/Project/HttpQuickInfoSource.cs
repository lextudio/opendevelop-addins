using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;

namespace OpenDevelop.HttpClient
{
    /// <summary>Shows the value of the variable at the mouse in a request file.</summary>
    [Contribution]
    public sealed class HttpQuickInfoSource : QuickInfoSource
    {
        static readonly Regex VariableRegex = new Regex(@"\{\{([^}\r\n]+)\}\}", RegexOptions.Compiled);

        public override QuickInfoSourceConfiguration QuickInfoSourceConfiguration => new() {
            AppliesTo = [DocumentFilter.FromDocumentType(HttpClientExtension.HttpFiles)],
        };

        public override async Task<string?> GetQuickInfoAsync(TextDocumentSnapshot document, int position, CancellationToken cancellationToken)
        {
            foreach (Match m in VariableRegex.Matches(document.Text))
            {
                if (position >= m.Index && position <= m.Index + m.Length)
                {
                    var varName = m.Groups[1].Value.Trim();
                    // The commands change the environments on the main thread.
                    var value = await SD.MainThread.InvokeAsync(() => ResolveVariable(varName));
                    return value is null ? null : varName + " = " + value;
                }
            }
            return null;
        }

        static string? ResolveVariable(string varName)
        {
            if (varName.StartsWith("$"))
            {
                var name = varName.TrimStart('$').ToLowerInvariant();
                switch (name)
                {
                    case "guid": return Guid.NewGuid().ToString();
                    case "timestamp": return DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                    case "uuid": return Guid.NewGuid().ToString();
                    default: return null;
                }
            }

            return HttpEnvironmentManager.ResolveVariable(varName);
        }
    }
}

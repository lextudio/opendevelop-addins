using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Editor;

namespace OpenDevelop.HttpClient
{
    /// <summary>Completes methods, headers, variables and content types in request files, when the user asks with Ctrl+Space.</summary>
    [Contribution]
    public sealed class HttpCompletionSource : CompletionSource
    {
        static readonly string[] HttpMethods = { "GET", "POST", "PUT", "PATCH", "DELETE", "HEAD", "OPTIONS", "TRACE" };

        static readonly string[] CommonHeaders = {
            "Accept", "Accept-Encoding", "Accept-Language", "Authorization", "Cache-Control",
            "Content-Type", "Content-Length", "Content-Encoding", "Cookie", "Host",
            "User-Agent", "X-Requested-With", "X-Api-Key", "X-Auth-Token"
        };

        static readonly string[] SystemVariables = {
            "{{$guid}}", "{{$timestamp}}", "{{$datetime}}", "{{$randomInt}}",
            "{{$processEnv}}", "{{$dotenv}}", "{{$localDatetime}}"
        };

        static readonly string[] ContentTypes = {
            "application/json", "application/xml", "application/x-www-form-urlencoded",
            "multipart/form-data", "text/plain", "text/html", "text/xml"
        };

        public override CompletionSourceConfiguration CompletionSourceConfiguration => new() {
            AppliesTo = [DocumentFilter.FromDocumentType(HttpClientExtension.HttpFiles)],
        };

        public override async Task<CompletionList?> GetCompletionsAsync(CompletionRequest request, CancellationToken cancellationToken)
        {
            string text = request.Document.Text;
            int lineStart = request.Position == 0 ? 0 : text.LastIndexOf('\n', request.Position - 1) + 1;
            string before = text.Substring(lineStart, request.Position - lineStart);
            string lineText = before.TrimStart();
            bool isContentType = lineText.StartsWith("Content-Type", StringComparison.OrdinalIgnoreCase);

            var items = new List<CompletionItem>();
            void Add(IEnumerable<string> texts, string description)
                => items.AddRange(texts.Select(t => new CompletionItem(t) { Description = description }));

            if (HttpMethods.Any(m => m.StartsWith(lineText, StringComparison.OrdinalIgnoreCase)))
                Add(HttpMethods, "HTTP method");
            Add(CommonHeaders, "HTTP header");
            Add(SystemVariables, "System variable");
            if (isContentType)
                Add(ContentTypes, "MIME type");
            // The commands change the environments on the main thread.
            await SD.MainThread.InvokeAsync(() => {
                foreach (var env in HttpEnvironmentManager.Environments)
                    Add(env.Variables.Select(kv => "{{" + kv.Key + "}}"), $"Environment variable ({env.Name})");
            });
            items.Sort((a, b) => string.Compare(a.DisplayText, b.DisplayText, StringComparison.CurrentCultureIgnoreCase));

            int start = WordStart(before, isContentType);
            return new CompletionList(items) {
                ApplicableTo = new TextRange(lineStart + start, before.Length - start),
                WordCharacters = isContentType ? "-{$/" : "-{$",
            };
        }

        /// <summary>Where the started variable, name or content type begins in the line's text before the caret.</summary>
        static int WordStart(string before, bool isContentType)
        {
            int variable = before.LastIndexOf("{{", StringComparison.Ordinal);
            if (variable >= 0 && before.IndexOf("}}", variable, StringComparison.Ordinal) < 0)
                return variable;
            int start = before.Length;
            while (start > 0 && (char.IsLetterOrDigit(before[start - 1]) || before[start - 1] is '-' or '_' || isContentType && before[start - 1] == '/'))
                start--;
            return start;
        }
    }
}

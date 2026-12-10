using System;
using System.Collections.Generic;
using System.IO;
using ICSharpCode.AvalonEdit.AddIn;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Documents;

namespace OpenDevelop.HttpClient
{
    /// <summary>
    /// The HTTP client, written against OpenDevelop.Extensibility: .http and .rest files with their highlighting, completion
    /// and tooltips, and the commands that send their requests. It runs in the IDE process, because the commands work on the
    /// active editor.
    /// </summary>
    [Contribution]
    public sealed class HttpClientExtension : Extension
    {
        public override ExtensionConfiguration ExtensionConfiguration => new() {
            Metadata = new ExtensionMetadata("OpenDevelop.HttpClient", new Version(1, 0), "LeXtudio", "HTTP Client",
                "HTTP client support for .http and .rest files"),
            RequiresInProcessHosting = true,
        };

        /// <summary>Whether the active editor shows a request file.</summary>
        internal static ActivationConstraint HttpFileActive { get; } =
            ActivationConstraint.ClientContext(ClientContextKey.Shell.ActiveEditorFileName, @"\.(http|rest)$");

        [Contribution]
        public static FileType HttpFiles { get; } = new("OpenDevelop.HttpClient.Http", "HTTP Request Files", ".http", ".rest") {
            MimeType = "text/plain",
        };

        [Contribution]
        public static HostContribution Grammars { get; } =
            HostContribution.ContractImplementation(typeof(ITextMateGrammarProvider), typeof(HttpTextMateGrammars));

        [Contribution]
        public static HostContribution Completion { get; } =
            HostContribution.CodeCompletionBinding(typeof(HttpCodeCompletionBinding), ".http", ".rest");

        [Contribution]
        public static HostContribution ToolTips { get; } = HostContribution.TextEditorToolTipProvider(typeof(HttpToolTipProvider));
    }

    /// <summary>Registers the request file grammar this add-in ships under TextMate/Http.</summary>
    public sealed class HttpTextMateGrammars : ITextMateGrammarProvider
    {
        public IEnumerable<TextMateGrammarRegistration> Grammars { get; } = new[] {
            new TextMateGrammarRegistration("OpenDevelop.HttpClient.Http",
                Path.Combine(Path.GetDirectoryName(typeof(HttpTextMateGrammars).Assembly.Location)!, "TextMate", "Http"),
                "http", new[] { ".http", ".rest" }),
        };
    }
}

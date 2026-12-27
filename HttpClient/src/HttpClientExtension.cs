using System;
using System.Collections.Generic;
using System.IO;
using ICSharpCode.AvalonEdit.AddIn;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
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

        /// <summary>Tools &gt; HTTP Client: every command of the extension.</summary>
        [Contribution]
        public static MenuConfiguration ToolsMenu { get; } = new("HTTP Client") {
            Placements = [CommandPlacement.KnownPlacements.ToolsMenu],
            Children = [
                MenuChild.Command<SendRequestCommand>(),
                MenuChild.Command<ViewHistoryCommand>(),
                MenuChild.Command<ClearHistoryCommand>(),
                MenuChild.Command<SwitchEnvironmentCommand>(),
                MenuChild.Command<SaveResponseBodyCommand>(),
                MenuChild.Command<SaveResponseBodyOnlyCommand>(),
                MenuChild.Command<ShowResponseRichCommand>(),
                MenuChild.Command<ResponseViewerWindowCommand>(),
                MenuChild.Command<ViewImageResponseCommand>(),
                MenuChild.Command<ShowHistoryPadCommand>(),
                MenuChild.Command<OidcLoginCommand>(),
                MenuChild.Command<OidcAuthCodeLoginCommand>(),
                MenuChild.Command<GenerateCodeSnippetUICommand>(),
                MenuChild.Command<GenerateCodeSnippetFullCommand>(),
                MenuChild.Command<FormatRequestBodyCommand>(),
                MenuChild.Command<IndentRequestBodyCommand>(),
                MenuChild.Command<PreviewResponseCommand>(),
            ],
        };

        [Contribution]
        public static HostContribution Grammars { get; } =
            HostContribution.ContractImplementation(typeof(ITextMateGrammarProvider), typeof(HttpTextMateGrammars));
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

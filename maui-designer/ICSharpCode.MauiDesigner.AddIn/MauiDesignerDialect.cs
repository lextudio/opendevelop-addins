using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.LanguageServices.Xaml;

using MAUIDesigner.Dialect;

namespace ICSharpCode.MauiDesigner;

/// <summary>
/// The MAUI dialect's registration. The design tab itself is declared (<see cref="MauiDesignerExtension.Maui"/>); this
/// registers the dialect with a richer test than the declaration's claim can carry: a file is MAUI by its root element's
/// namespace, or, while the markup is not available, by the owning project's MAUI markers (as
/// <c>XamlFrameworkDetector</c> falls back to project markers). It also gives the dialect its source-editor toolbox and
/// language server.
/// </summary>
public static class MauiDesignerDialect
{
    /// <summary>
    /// Registers the MAUI dialect and the child host that serves it. Called once while the
    /// addin initialises; without it the workbench has no way to tell a MAUI file from a WPF
    /// one, because <c>XamlFrameworkDetector</c> only knows the dialects compiled into the IDE.
    /// </summary>
    public static void RegisterDialect()
    {
        XamlDialectRegistry.Register(new XamlDialectRegistration(
            MauiXamlDialect.Dialect,
            fileName => MauiXamlDialect.Matches(ProbeFile(fileName)),
            HostAssemblyName)
        {
            // The Source tab of a MAUI file shows the MAUI toolbox, so a drag onto the markup
            // inserts a MAUI control (via the shared "ComponentTypeName" drop), not a WPF one.
            ToolsContent = () => MauiToolbox.Instance.ToolboxControl,
        });

        // ...and its markup is analysed by MAUI's own language server, bundled next to this addin,
        // never by another framework's.
        var server = Path.Combine(Path.GetDirectoryName(typeof(MauiDesignerDialect).Assembly.Location)!,
            "LanguageServer", "maui-xaml-ls.dll");
        if (File.Exists(server))
            XamlLanguageServers.Register(MauiXamlDialect.Dialect, server);
        else
            ICSharpCode.Core.LoggingService.Warn($"MAUI designer: {server} is missing; MAUI XAML has no language service.");
    }

    /// <summary>
    /// The evidence the registry's matcher decides on. It is handed only a file name, so it has
    /// to gather the root element and owning project itself: a probe carrying just the name can
    /// never match, which left every MAUI file unclaimed and let the WPF binding attach too.
    /// </summary>
    internal static MauiXamlProbe ProbeFile(string fileName)
    {
        string? text = null;
        try
        {
            if (File.Exists(fileName))
                text = File.ReadAllText(fileName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        ReadRootElement(text, out string? rootLocalName, out string? rootNamespace);
        string? projectFileName = null;
        try
        {
            projectFileName = SD.ProjectService.FindProjectContainingFile(FileName.Create(fileName))?.FileName;
        }
        catch (Exception)
        {
            // No solution service (e.g. very early startup): markup evidence alone still decides.
        }

        return new MauiXamlProbe
        {
            FileName = fileName,
            RootLocalName = rootLocalName,
            RootNamespace = rootNamespace,
            ProjectFileName = projectFileName,
        };
    }

    /// <summary>Deployed child host, relative to this addin's folder.</summary>
    public const string HostAssemblyName = "MAUIDesigner.Host.dll";

    private static void ReadRootElement(
        string? text, out string? rootLocalName, out string? rootNamespace)
    {
        rootLocalName = null;
        rootNamespace = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            using var reader = new XmlTextReader(new StringReader(text)) { XmlResolver = null };
            while (reader.Read() && reader.NodeType != XmlNodeType.Element)
            {
            }

            rootLocalName = reader.LocalName;
            rootNamespace = reader.NamespaceURI;
        }
        catch (XmlException)
        {
            rootLocalName = null;
            rootNamespace = null;
        }
    }
}

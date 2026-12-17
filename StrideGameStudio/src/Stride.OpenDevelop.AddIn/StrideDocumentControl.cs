// Copyright (c) 2026 LeXtudio. MIT-licensed (see repository root LICENSE).

using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

using ICSharpCode.SharpDevelop.Extensibility;

using OpenDevelop.Extensibility.ToolWindows;

namespace ICSharpCode.StrideGameStudio
{
	/// <summary>
	/// The content of a Stride document editor. Stride's session reads the asset from disk itself and the editors do not save
	/// yet, so saving writes back what was loaded.
	/// </summary>
	public abstract class StrideDocumentControl : Grid, IDocumentStreamControl
	{
		byte[] content = Array.Empty<byte>();

		/// <summary>Shows the asset at <paramref name="path"/>; starts the work and returns.</summary>
		protected abstract void Load(string path);

		void IDocumentStreamControl.Load(string fileName, Stream stream)
		{
			var copy = new MemoryStream();
			stream.CopyTo(copy);
			content = copy.ToArray();
			Load(fileName);
		}

		void IDocumentStreamControl.Save(string fileName, Stream stream) => stream.Write(content, 0, content.Length);

		event EventHandler IDocumentStreamControl.Changed { add { } remove { } }

		/// <summary>
		/// Creates an editor's content. StrideEditorHost's bootstrap (assembly and native resolvers, STRIDE_SOURCE_ROOT, the
		/// preloaded libSDL2) has to run before any Stride type is resolved: otherwise the first asset that opens hits a Stride
		/// module initializer without the resolvers and throws a TypeInitializationException. A bare typeof does not run the
		/// static constructor. It is not in the editors' own static constructors because the build creates those classes too,
		/// to read their configuration.
		/// </summary>
		internal static Task<RemoteUserControl> CreateAsync<T>(CancellationToken cancellationToken) where T : StrideDocumentControl, new()
			=> WpfControlWrapper.CreateAsync(() => {
				RuntimeHelpers.RunClassConstructor(typeof(StrideEditorHost).TypeHandle);
				return new T();
			}, cancellationToken);
	}
}

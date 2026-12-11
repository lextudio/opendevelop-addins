using System;
using System.IO;
using System.Windows.Controls;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Extensibility;
using ResourceEditor.ViewModels;
using ResourceEditor.Views;

namespace ResourceEditor
{
	/// <summary>The resource editor's content: its view, and the resources of the file it shows.</summary>
	public sealed class ResourceEditorControl : UserControl, IDocumentStreamControl
	{
		public ResourceEditorControl()
		{
			var view = new ResourceEditorView();
			ResourceEditor.View = view;
			ResourceEditor.AddItemView(ResourceItemEditorType.String, new TextView());
			ResourceEditor.AddItemView(ResourceItemEditorType.Bitmap, new ImageViewBase());
			ResourceEditor.AddItemView(ResourceItemEditorType.Icon, new ImageViewBase());
			ResourceEditor.AddItemView(ResourceItemEditorType.Cursor, new ImageViewBase());
			ResourceEditor.AddItemView(ResourceItemEditorType.Binary, new BinaryView());
			ResourceEditor.AddItemView(ResourceItemEditorType.Boolean, new BooleanView());
			ResourceEditor.DirtyStateChanged += (sender, e) => {
				if (e.IsDirty)
					Changed?.Invoke(this, EventArgs.Empty);
			};
			Content = view;
		}

		public ResourceEditorViewModel ResourceEditor { get; } = new();

		public event EventHandler Changed;

		public void Load(string fileName, Stream stream) => ResourceEditor.LoadFile(FileName.Create(fileName), stream);

		public void Save(string fileName, Stream stream) => ResourceEditor.SaveFile(FileName.Create(fileName), stream);
	}
}

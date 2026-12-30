// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy of this
// software and associated documentation files (the "Software"), to deal in the Software
// without restriction, including without limitation the rights to use, copy, modify, merge,
// publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
// to whom the Software is furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in all copies or
// substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
// INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
// PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
// FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
// DEALINGS IN THE SOFTWARE.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;
using ICSharpCode.SharpDevelop.Project;
using ICSharpCode.SharpDevelop.Project.Commands;
using LeXtudio.OpenDevelop.ResourceFiles;
using ResourceEditor.Views;

namespace ResourceEditor.ViewModels
{
	public class ChangedDirtyStateEventArgs : EventArgs
	{
		public ChangedDirtyStateEventArgs(bool isDirty)
		{
			this.IsDirty = isDirty;
		}
		
		public bool IsDirty {
			get;
			private set;
		}
	}
	
	/// <summary>
	/// Main view model for resource editor.
	/// </summary>
	public class ResourceEditorViewModel : DependencyObject
	{
		readonly ObservableCollection<ResourceItem> resourceItems;
		readonly HashSet<string> resourceItemNames;
		ResXDocument document;
		readonly Dictionary<ResourceItemEditorType, IResourceItemView> itemViews;
		bool longUpdateRunning;
		ResourceItem editedResourceItem;
		string originalNameOfEditedItem;
		
		IResourceEditorView view;
		
		public event EventHandler<ChangedDirtyStateEventArgs> DirtyStateChanged;

		/// <summary>Raised on the main thread when a resource editor's selection changes, for the context menu's commands.</summary>
		internal static event Action SelectionStateChanged;
		
		public static readonly DependencyProperty SearchTermProperty =
			DependencyProperty.Register("SearchTerm", typeof(string), typeof(ResourceEditorViewModel),
				new FrameworkPropertyMetadata());
		
		public string SearchTerm {
			get { return (string)GetValue(SearchTermProperty); }
			set { SetValue(SearchTermProperty, value); }
		}
		
		public IList SelectedItems {
			get {
				if (view != null) {
					return view.SelectedItems;
				}
				
				return null;
			}
		}
		
		public ResourceEditorViewModel()
		{
			resourceItems = new ObservableCollection<ResourceItem>();
			resourceItemNames = new HashSet<string>();
			itemViews = new Dictionary<ResourceItemEditorType, IResourceItemView>();
		}
		
		public ObservableCollection<ResourceItem> ResourceItems {
			get {
				return resourceItems;
			}
		}
		
		public IEnumerable<ResourceItem> GetSelectedItems()
		{
			return SelectedItems.OfType<ResourceItem>() ?? new ResourceItem[0];
		}
		
		/// <summary>
		/// Checks whether a resource name is existing in currently open file.
		/// </summary>
		/// <param name="name">Resource name to check.</param>
		/// <returns><c>True</c> if name exists, <c>false</c> otherwise.</returns>
		public bool ContainsResourceName(string name)
		{
			return resourceItemNames.Contains(name);
		}
		
		public void AddItemView(ResourceItemEditorType itemType, IResourceItemView view)
		{
			itemViews[itemType] = view;
		}
		
		public IResourceEditorView View {
			get {
				return view;
			}
			set {
				if (view != null) {
					view.SelectionChanged -= View_SelectionChanged;
					view.EditingStartRequested -= View_EditingStartRequested;
					view.AddingNewItemRequested -= View_AddingNewItemRequested;
					ResourceItems.CollectionChanged -= ResourceItems_CollectionChanged;
				}
				
				view = value;
				if (view != null) {
					// Bind this model to new view
					view.DataContext = this;
					view.CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, (s, e) => Cut(), (s, e) => e.CanExecute = EnableCut));
					view.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (s, e) => Copy(), (s, e) => e.CanExecute = EnableCopy));
					view.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, (s, e) => Paste(), (s, e) => e.CanExecute = EnablePaste));
					view.CommandBindings.Add(new CommandBinding(ApplicationCommands.Delete, (s, e) => Delete(), (s, e) => e.CanExecute = EnableDelete));
					view.CommandBindings.Add(new CommandBinding(ApplicationCommands.SelectAll, (s, e) => SelectAll(), (s, e) => e.CanExecute = EnableSelectAll));
					
					view.FilterPredicate = resourceItem => {
						if (!resourceItem.IsNew && (SearchTerm != null)) {
							bool isMatch = resourceItem.Name.IndexOf(SearchTerm, StringComparison.OrdinalIgnoreCase) >= 0
								|| ((resourceItem.Content ?? "").IndexOf(SearchTerm, StringComparison.OrdinalIgnoreCase) >= 0)
								|| ((resourceItem.Comment ?? "").IndexOf(SearchTerm, StringComparison.OrdinalIgnoreCase) >= 0);
							if (isMatch)
								resourceItem.Highlight(SearchTerm);
							return isMatch;
						}
						return true;
					};
					view.SelectionChanged += View_SelectionChanged;
					view.EditingStartRequested += View_EditingStartRequested;
					view.AddingNewItemRequested += View_AddingNewItemRequested;
					ResourceItems.CollectionChanged += ResourceItems_CollectionChanged;
				}
			}
		}
		
		void ResourceItems_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
		{
			switch (e.Action) {
				case NotifyCollectionChangedAction.Remove:
					if (e.OldItems != null) {
						var oldItems = e.OldItems.OfType<ResourceItem>();
						foreach (var item in oldItems) {
							resourceItemNames.Remove(item.Name);
						}
					}
					break;
				case NotifyCollectionChangedAction.Add:
					if (e.NewItems != null) {
						var newItems = e.NewItems.OfType<ResourceItem>();
						foreach (var item in newItems) {
							if (!resourceItemNames.Contains(item.Name))
								resourceItemNames.Add(item.Name);
						}
					}
					break;
				case NotifyCollectionChangedAction.Reset:
					resourceItemNames.Clear();
					break;
			}
			
			// Changes in collection of ResourceItems => make dirty
			MakeDirty();
		}

		void View_SelectionChanged(object sender, EventArgs e)
		{
			SelectionStateChanged?.Invoke();
			if (longUpdateRunning)
				return;
			
			ResourceItem selectedItem = SelectedItems.OfType<ResourceItem>().FirstOrDefault();
			if (selectedItem != null) {
				if (itemViews.ContainsKey(selectedItem.ResourceType)) {
					var itemView = itemViews[selectedItem.ResourceType];
					itemView.ResourceItem = selectedItem;
					view.SetItemView(itemView);
				} else {
					view.SetItemView(null);
				}
			}
			
			// When selection is changed, reset any new item marked with IsNew to pass the filter
			foreach (var newItem in ResourceItems.Where(ri => ri.IsNew)) {
				newItem.IsNew = false;
			}
		}
		
		void OnChangedDirtyState(bool isDirty)
		{
			if (DirtyStateChanged != null) {
				DirtyStateChanged(this, new ChangedDirtyStateEventArgs(isDirty));
			}
		}
		
		public void MakeDirty()
		{
			OnChangedDirtyState(true);
		}
		
		public void SelectItem(ResourceItem item)
		{
			view.SelectItem(item);
		}
		
		public void StartEditing()
		{
			// Start editing currently selected item
			var firstSelectedItem = SelectedItems.OfType<ResourceItem>().FirstOrDefault();
			if (firstSelectedItem != null) {
				editedResourceItem = firstSelectedItem;
				originalNameOfEditedItem = editedResourceItem.Name;
				firstSelectedItem.IsEditing = true;
			}
		}

		void View_EditingStartRequested(object sender, EventArgs e)
		{
			StartEditing();
		}

		void View_AddingNewItemRequested(object sender, EventArgs e)
		{
			AddStringEntry();
		}
		
		public void AddStringEntry()
		{
			int count = 1;
			string newNameBase = "New string entry ";
			string newName = newNameBase + count;
			
			while (ContainsResourceName(newName)) {
				count++;
				newName = newNameBase + count;
			}
			
			var selectedItem = GetSelectedItems().FirstOrDefault();
			ResourceItem item = new ResourceItem(this, newName, "");
			item.IsNew = true;
			if (selectedItem != null)
				item.SortingCriteria = selectedItem.Name;
			else
				item.SortingCriteria = item.Name;
			ResourceItems.Add(item);
			SelectItem(item);
			StartEditing();
		}
		
		public void AddBooleanEntry()
		{
			int count = 1;
			string newNameBase = "New boolean entry ";
			string newName = newNameBase + count;
			
			while (ContainsResourceName(newName)) {
				count++;
				newName = newNameBase + count;
			}
			
			var selectedItem = GetSelectedItems().FirstOrDefault();
			ResourceItem item = new ResourceItem(this, newName, false);
			item.IsNew = true;
			if (selectedItem != null)
				item.SortingCriteria = selectedItem.Name;
			else
				item.SortingCriteria = item.Name;
			ResourceItems.Add(item);
			SelectItem(item);
			StartEditing();
		}
		
		void StartUpdate()
		{
			// When loading many items at once, temporarily unbind view from model
			view.DataContext = null;
		}
		
		void EndUpdate()
		{
			view.DataContext = this;
		}
		
		/// <summary>
		/// True for .resx (editable, see <see cref="ResXDocument"/>); false for
		/// .resources (binary format we can only preview).
		/// </summary>
		public bool CanSave {
			get;
			private set;
		}

		public void LoadFile(FileName filename, Stream stream)
		{
			bool isResX = Path.GetExtension(filename).Equals(".resx", StringComparison.OrdinalIgnoreCase);
			// Before the list is emptied: a save after a failure would remove every entry.
			var newDocument = isResX ? new ResXDocument(stream) : null;

			StartUpdate();

			resourceItems.Clear();
			CanSave = isResX;
			document = newDocument;

			if (CanSave) {
				foreach (var entry in document.Entries) {
					var item = CreateResourceItem(entry.Name, entry.Type, entry.MimeType, entry.Value, entry.Comment);
					item.Entry = entry;
					resourceItems.Add(item);
				}
			} else {
				// ResourceFileReader needs a real file path (it re-opens the file itself rather than
				// reading the passed-in stream), which OpenedFile always backs with one on disk.
				foreach (var entry in ResourceFileReader.Read(filename))
					resourceItems.Add(CreateResourceItem(entry.Name, entry.Type, null, entry.Value, entry.Comment));
			}

			EndUpdate();
		}

		ResourceItem CreateResourceItem(string name, string type, string mimeType, string text, string comment)
		{
			var resourceType = ClassifyResXType(type, mimeType);
			object value = text;
			switch (resourceType) {
				case ResourceItemEditorType.Boolean when bool.TryParse(text.Trim(), out bool boolean):
					value = boolean;
					break;
				case ResourceItemEditorType.String:
					break;
				case ResourceItemEditorType.Bitmap or ResourceItemEditorType.Icon or ResourceItemEditorType.Cursor or ResourceItemEditorType.Binary
					when CanSave && TryDecodeBase64(text) is { } bytes:
					value = bytes;
					break;
				default:
					resourceType = ResourceItemEditorType.Other;
					break;
			}

			var item = new ResourceItem(this, name, value, comment, resourceType);
			if (resourceType != ResourceItemEditorType.String && resourceType != ResourceItemEditorType.Boolean) {
				item.OriginalResXType = type;
				item.OriginalMimeType = mimeType;
			}
			return item;
		}

		static byte[] TryDecodeBase64(string value)
		{
			try {
				return Convert.FromBase64String(value.Trim());
			} catch (FormatException) {
				return null;
			}
		}

		/// <summary>
		/// Classifies a .resx "type" attribute into our reduced set of editor kinds. Unlike the
		/// original WinForms-era code, this never actually loads/resolves the named CLR type -
		/// it only pattern-matches the type name string, since ResourceValue is always a plain
		/// string/bool/byte[] now (see ResourceEditor.csproj's header comment). Without a MIME type
		/// the value is a text that only the type itself can read.
		/// </summary>
		static ResourceItemEditorType ClassifyResXType(string type, string mimeType)
		{
			if (string.IsNullOrEmpty(type) || type.Equals("string", StringComparison.OrdinalIgnoreCase) || type.Split(',')[0] == "System.String")
				return string.IsNullOrEmpty(mimeType) ? ResourceItemEditorType.String : ResourceItemEditorType.Binary;
			if (ResourceFileReader.IsBooleanType(type))
				return ResourceItemEditorType.Boolean;
			if (type.Contains("System.Drawing.Bitmap", StringComparison.OrdinalIgnoreCase))
				return ResourceItemEditorType.Bitmap;
			if (type.Contains("System.Drawing.Icon", StringComparison.OrdinalIgnoreCase))
				return ResourceItemEditorType.Icon;
			if (type.Contains("System.Windows.Forms.Cursor", StringComparison.OrdinalIgnoreCase))
				return ResourceItemEditorType.Cursor;
			return !string.IsNullOrEmpty(mimeType) || type.StartsWith("System.Byte[]", StringComparison.OrdinalIgnoreCase)
				? ResourceItemEditorType.Binary : ResourceItemEditorType.Other;
		}

		public void SaveFile(FileName filename, Stream stream)
		{
			if (!CanSave)
				return;

			var kept = resourceItems.Select(item => item.Entry).ToHashSet();
			foreach (var entry in document.Entries.Where(entry => !kept.Contains(entry)).ToList())
				document.Remove(entry);
			foreach (var item in resourceItems)
				item.WriteTo(document);
			document.Save(stream);
		}
		
		#region Standard clipboard commands
		
		public bool EnableCut {
			get {
				return EnableCopy;
			}
		}
		
		public bool EnableCopy {
			get {
				// The clipboard gets values only: the type of any other kind would be lost.
				return SelectedItems.Count > 0 && !GetSelectedItems().Any(item => item.ResourceType == ResourceItemEditorType.Other);
			}
		}
		
		public bool EnablePaste {
			get {
				return true;
			}
		}
		
		public bool EnableDelete {
			get {
				return SelectedItems.Count > 0;
			}
		}
		
		public bool EnableSelectAll {
			get {
				return true;
			}
		}
		
		public void Cut()
		{
			if (SelectedItems.Count == 0)
				return;
			
			var selectedItems = SelectedItems.OfType<ResourceItem>().ToList();
			CopyToClipboard(selectedItems);
			foreach (var selectedItem in selectedItems)
				resourceItems.Remove(selectedItem);
		}
		
		public void Copy()
		{
			if (SelectedItems.Count == 0)
				return;
			
			CopyToClipboard(SelectedItems.OfType<ResourceItem>().ToList());
		}

		/// <summary>The kinds of the values that are bytes, by name: the type, a line end and the MIME type.</summary>
		const string kindsFormat = "OpenDevelop.ResourceEditor.Kinds";

		void CopyToClipboard(IEnumerable<ResourceItem> items)
		{
			var values = new Hashtable();
			var kinds = new Hashtable();
			foreach (var item in items) {
				values.Add(item.Name, GetClonedResource(item.ResourceValue));
				if (item.ResourceValue is byte[] && item.BytesKind is { MimeType: not null } kind)
					kinds.Add(item.Name, kind.Type + "\n" + kind.MimeType);
			}
			var data = new DataObject();
			data.SetData(typeof(Hashtable).FullName, values);
			data.SetData(kindsFormat, kinds);
			SD.Clipboard.SetDataObject(data);
		}
		
		public void Paste()
		{
			IDataObject dob = Clipboard.GetDataObject();
			if (dob == null)
				return;
			
			if (dob.GetDataPresent(typeof(Hashtable).FullName)) {
				Hashtable tmphash = (Hashtable)dob.GetData(typeof(Hashtable));
				var kinds = dob.GetDataPresent(kindsFormat) ? dob.GetData(kindsFormat) as Hashtable : null;
				foreach (DictionaryEntry entry in tmphash) {
					object resourceValue = GetClonedResource(entry.Value);
					ResourceItem item;
					
					if (!resourceItemNames.Contains((string)entry.Key)) {
						item = CreatePastedItem(entry.Key.ToString(), resourceValue, kinds?[entry.Key] as string);
					} else {
						int count = 1;
						string newNameBase = entry.Key + " ";
						string newName = newNameBase + count;
						
						while (resourceItemNames.Contains(newName)) {
							count++;
							newName = newNameBase + count;
						}
						item = CreatePastedItem(newName, resourceValue, kinds?[entry.Key] as string);
					}
					resourceItems.Add(item);
					SelectItem(item);
				}
			}
		}

		ResourceItem CreatePastedItem(string name, object value, string kind)
		{
			if (kind?.Split('\n') is not [var type, var mimeType])
				return new ResourceItem(this, name, value);
			if (type.Length == 0)
				type = null;
			return new ResourceItem(this, name, value, null, ClassifyResXType(type, mimeType)) { OriginalResXType = type, OriginalMimeType = mimeType };
		}

		/// <summary>
		/// Clones a resource if the <paramref name="resource"/>
		/// is cloneable.
		/// </summary>
		/// <param name="resource">A resource to clone.</param>
		/// <returns>A cloned resource if the object implements
		/// the ICloneable interface, otherwise the
		/// <paramref name="resource"/> object.</returns>
		object GetClonedResource(object resource)
		{
			object clonedResource = null;
			
			ICloneable cloneableResource = resource as ICloneable;
			if (cloneableResource != null) {
				clonedResource = cloneableResource.Clone();
			} else {
				clonedResource = resource;
			}
			
			return clonedResource;
		}
		
		public void Delete()
		{
			if (SelectedItems.Count > 0) {
				if (!SD.MessageService.AskQuestion("${res:ResourceEditor.DeleteEntry.Confirm}", "${res:ResourceEditor.DeleteEntry.Title}"))
					return;

				if (SelectedItems.Count == resourceItems.Count) {
					// Little performance improvement for the case "Select All" + "Delete"
					SelectedItems.Clear();
					resourceItems.Clear();
				} else {
					foreach (var item in SelectedItems.OfType<ResourceItem>().ToList()) {
						resourceItems.Remove(item);
					}
				}
			}
		}
		
		public void SelectAll()
		{
			longUpdateRunning = true;
			foreach (var i in resourceItems)
				SelectedItems.Add(i);
			longUpdateRunning = false;
		}
		
		#endregion
	}
}

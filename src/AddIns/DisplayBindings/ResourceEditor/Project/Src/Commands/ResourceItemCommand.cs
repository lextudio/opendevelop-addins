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
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpDevelop;
using OpenDevelop.Extensibility;
using OpenDevelop.Extensibility.Commands;
using ResourceEditor.ViewModels;

namespace ResourceEditor.Commands
{
	/// <summary>
	/// A command of the resource list's context menu, acting on the active resource editor's selected items. It is
	/// enabled while that editor's selection suits it, which it follows through
	/// <see cref="ResourceEditorViewModel.SelectionStateChanged"/> and the active view.
	/// </summary>
	public abstract class ResourceItemCommand : Command
	{
		/// <summary>
		/// Defines whether this command supports multiselection of items.
		/// If not, command will be disabled by default, when more than 1 item is selected.
		/// </summary>
		public virtual bool SupportsMultiSelections {
			get {
				return false;
			}
		}
		
		/// <summary>
		/// Defines whether this command is active when nothing is selected.
		/// </summary>
		public virtual bool EmptySelectionAllowed {
			get {
				return false;
			}
		}
		
		/// <summary>
		/// Returns list of resource item types for which this command may be enabled or <c>null</c> to allow any type.
		/// </summary>
		public virtual IEnumerable<ResourceItemEditorType> AllowedTypes {
			get {
				return null;
			}
		}
		
		public override Task InitializeAsync(CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				ResourceEditorViewModel.SelectionStateChanged += UpdateState;
				SD.Workbench.ActiveViewContentChanged += ActiveViewContentChanged;
				UpdateState();
			});

		void ActiveViewContentChanged(object sender, EventArgs e) => UpdateState();

		void UpdateState() => SetEnabledState(CanExecute());

		bool CanExecute()
		{
			if (ResourceEditor == null)
				return false;
			
			var selectedResourceItems = GetSelectedItems();
			if (!EmptySelectionAllowed && !selectedResourceItems.Any())
				return false;
			if (!SupportsMultiSelections && (selectedResourceItems.Count() > 1))
				return false;
			
			return CanExecuteWithResourceItems(selectedResourceItems);
		}
		
		/// <summary>
		/// Checks whether this command can be executed for the current set of selected resource items.
		/// </summary>
		/// <param name="resourceItems">List of selected resource items. Will always contain at least one element.</param>
		/// <returns><c>True</c>, when command can be executed, <c>false</c> otherwise.</returns>
		public virtual bool CanExecuteWithResourceItems(IEnumerable<ResourceItem> resourceItems)
		{
			return true;
		}
		
		public override Task ExecuteCommandAsync(IClientContext context, CancellationToken cancellationToken)
			=> SD.MainThread.InvokeAsync(() => {
				if (ResourceEditor == null)
					return;
				var selectedResourceItems = GetSelectedItems();
				if (!EmptySelectionAllowed && !selectedResourceItems.Any())
					return;
				if (!SupportsMultiSelections && (selectedResourceItems.Count() > 1))
					return;
				ExecuteWithResourceItems(selectedResourceItems);
			});
		
		/// <summary>
		/// Executes command for the given set of selected resource items.
		/// </summary>
		/// <param name="resourceItems">List of selected resource items. Will always contain at least one element.</param>
		public virtual void ExecuteWithResourceItems(IEnumerable<ResourceItem> resourceItems)
		{
		}
		
		/// <summary>The active resource editor, or null while another view (or none) is active.</summary>
		public ResourceEditorViewModel ResourceEditor {
			get {
				return (SD.Workbench.ActiveViewContent as ResourceEditViewContent)?.ResourceEditor;
			}
		}
		
		protected IEnumerable<ResourceItem> GetSelectedItems()
		{
			var editor = ResourceEditor;
			if (editor != null)
				return editor.GetSelectedItems();
			return new ResourceItem[0];
		}

		protected override void Dispose(bool isDisposing)
		{
			if (isDisposing) {
				ResourceEditorViewModel.SelectionStateChanged -= UpdateState;
				if (SD.Workbench is { } workbench) // gone when the IDE shuts down
					workbench.ActiveViewContentChanged -= ActiveViewContentChanged;
			}
			base.Dispose(isDisposing);
		}
	}
}

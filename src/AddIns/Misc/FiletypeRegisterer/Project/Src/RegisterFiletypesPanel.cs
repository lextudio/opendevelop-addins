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

using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop.Gui;

namespace ICSharpCode.FiletypeRegisterer
{
	/// <summary>
	/// Options page that associates file types with OpenDevelop (Windows registry). Built in code: the former
	/// WinForms panel (XmlFormsOptionPanel + designer file) no longer has a host base class.
	/// </summary>
	public class RegisterFiletypesPanel : OptionPanel
	{
		sealed class ListEntry
		{
			internal readonly FiletypeAssociation Association;
			internal readonly bool InitiallyChecked;
			internal readonly CheckBox Box;

			public ListEntry(FiletypeAssociation association)
			{
				this.Association = association;
				this.InitiallyChecked = RegisterFiletypesCommand.IsRegisteredToSharpDevelop(association.Extension);
				this.Box = new CheckBox {
					Content = association.Text + " (." + association.Extension + ")",
					IsChecked = InitiallyChecked,
					Margin = new Thickness(0, 1, 0, 1),
				};
			}
		}

		readonly List<ListEntry> entries = new List<ListEntry>();
		readonly StackPanel list = new StackPanel();

		public RegisterFiletypesPanel()
		{
			var caption = new TextBlock {
				Text = StringParser.Parse("${res:ICSharpCode.SharpDevelop.Gui.Dialogs.OptionPanels.RegisterFiletypesPanel.CaptionLabel}"),
				TextWrapping = TextWrapping.Wrap,
				Margin = new Thickness(0, 0, 0, 6),
			};
			var panel = new DockPanel();
			DockPanel.SetDock(caption, Dock.Top);
			panel.Children.Add(caption);
			panel.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
			Content = panel;
		}

		public override void LoadOptions()
		{
			base.LoadOptions();
			entries.Clear();
			list.Children.Clear();
			foreach (FiletypeAssociation assoc in FiletypeAssociationDoozer.GetList()) {
				var entry = new ListEntry(assoc);
				entries.Add(entry);
				list.Children.Add(entry.Box);
			}
		}

		public override bool SaveOptions()
		{
			foreach (ListEntry entry in entries) {
				bool newChecked = entry.Box.IsChecked == true;
				if (entry.InitiallyChecked != newChecked) {
					if (newChecked) {
						RegisterFiletypesCommand.RegisterToSharpDevelop(entry.Association);
					} else {
						RegisterFiletypesCommand.UnRegisterFiletype(entry.Association.Extension);
					}
				}
			}
			return base.SaveOptions();
		}
	}
}

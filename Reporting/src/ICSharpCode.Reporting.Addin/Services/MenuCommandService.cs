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
using System.ComponentModel.Design;
using System.Drawing;
using System.Windows.Forms;
using System.Windows.Forms.Design;

using ICSharpCode.Core.WinForms;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reporting.Addin.Designer;
using CommandID = System.ComponentModel.Design.CommandID;

namespace ICSharpCode.Reporting.Addin.Services
{
	class MenuCommandService : System.ComponentModel.Design.MenuCommandService
	{
		
		Control panel;
		
		public MenuCommandService(Control panel, IServiceProvider serviceProvider) : base(serviceProvider)
		{
			this.panel = panel;
//			this.InitializeGlobalCommands( );
		}
		
		/*
		private void InitializeGlobalCommands()
		{
			//Most commands like Delete, Cut, Copy and paste are all added to the MenuCommandService
			// by the other services like the DesignerHost.  Commands like ViewCode and ShowProperties
			// need to be added by the IDE because only the IDE would know how to perform those actions.
			// This allows people to call MenuCommandSerice.GlobalInvoke( StandardCommands.ViewCode );
			// from designers and what not.  .Net Control Designers like the TableLayoutPanelDesigner
			// build up their own context menus instead of letting the MenuCommandService build it.
			// The context menus they build up are in the format that Visual studio expects and invokes
			// the ViewCode and Properties commands by using GlobalInvoke.

//			AbstractFormsDesignerCommand viewCodeCommand = new ViewCode();
//			AbstractFormsDesignerCommand propertiesCodeCommand = new ShowProperties();
//			this.AddCommand( new MenuCommand(viewCodeCommand.CommandCallBack, viewCodeCommand.CommandID));
//			this.AddCommand( new MenuCommand(propertiesCodeCommand.CommandCallBack, propertiesCodeCommand.CommandID));
		}
	*/
		public override void ShowContextMenu(CommandID menuID, int x, int y)
		{
			var selectionService = (ISelectionService)base.GetService(typeof(ISelectionService));
			
			if (selectionService != null) {
				// Only report items have a menu: the report itself, its sections and the tray have none.
				if (menuID == MenuCommands.TraySelectionMenu || selectionService.PrimarySelection is RootReportModel or BaseSection)
					return;
				RunCommands();
				var menu = MenuService.CreateContextMenu(this, ReportingExtension.SelectionMenu.AddInTreePath);
				if (menu == null)
					return;
				// After the menu service's own handler, which fills the menu each time it opens.
				menu.Opening += delegate { AddVerbs(menu.Items); };
				menu.Show(panel, panel.PointToClient(new Point(x, y)));
			}
		}

		/// <summary>OpenDevelop 6.0.0-rc12 leaves it to nobody to run the commands of a Windows Forms menu, which then fails as it opens.</summary>
		internal static void RunCommands()
		{
			MenuService.CanExecuteCommand ??= CanExecute;
			MenuService.ExecuteCommand ??= (command, caller) => {
				if (!CanExecute(command, caller))
					return;
				if (command is System.Windows.Input.RoutedCommand routed)
					routed.Execute(caller, FocusedElement);
				else
					command.Execute(caller);
			};
		}

		static bool CanExecute(System.Windows.Input.ICommand command, object caller)
			=> command is System.Windows.Input.RoutedCommand routed ? routed.CanExecute(caller, FocusedElement) : command.CanExecute(caller);

		/// <summary>What has the focus in the main window, where Cut, Copy, Paste and Delete find the report.</summary>
		static System.Windows.IInputElement FocusedElement
			=> System.Windows.Application.Current?.MainWindow is { } window ? System.Windows.Input.FocusManager.GetFocusedElement(window) : null;

		/// <summary>The designer verbs of the selected item, a group of their own at the menu's end.</summary>
		void AddVerbs(ToolStripItemCollection items)
		{
			if (Verbs.Count > 0)
				items.Add(new ToolStripSeparator());
			foreach (DesignerVerb verb in Verbs) {
				var item = new ToolStripMenuItem(verb.Text) { Enabled = verb.Enabled };
				item.Click += delegate {
					try {
						verb.Invoke();
					} catch (Exception ex) {
						ICSharpCode.SharpDevelop.SD.MessageService.ShowException(ex);
					}
				};
				items.Add(item);
			}
		}
	}
}

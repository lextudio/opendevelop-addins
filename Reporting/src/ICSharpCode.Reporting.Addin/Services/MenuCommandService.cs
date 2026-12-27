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
using System.ComponentModel.Design;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Forms.Design;

using ICSharpCode.Core.Presentation;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reporting.Addin.Designer;
using CommandID = System.ComponentModel.Design.CommandID;

namespace ICSharpCode.Reporting.Addin.Services
{
	class MenuCommandService : System.ComponentModel.Design.MenuCommandService
	{
		
		/// <summary>Shows the design surface, and has the IDE's Cut, Copy, Paste and Delete for it.</summary>
		readonly UIElement host;
		
		public MenuCommandService(UIElement host, IServiceProvider serviceProvider) : base(serviceProvider)
		{
			this.host = host;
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
				// A menu of Windows Forms needs a form that owns it, and there is none around a design surface in the IDE.
				Try(() => {
					var menu = new ContextMenu {
						ItemsSource = Complete(MenuService.CreateMenuItems(null, this, ReportingExtension.SelectionMenu.AddInTreePath, "ContextMenu")),
						PlacementTarget = host,
						Placement = PlacementMode.MousePoint,
					};
					// Once the surface is done with the mouse: a menu closes when it loses the capture.
					if (menu.HasItems)
						host.Dispatcher.BeginInvoke(() => Try(() => menu.IsOpen = true));
				});
			}
		}

		/// <summary>A menu that cannot be shown must not end the IDE.</summary>
		static void Try(Action show)
		{
			try {
				show();
			} catch (Exception ex) {
				ICSharpCode.Core.LoggingService.Error("ReportDesigner: the context menu was not shown.", ex);
			}
		}

		/// <summary>Gives the commands their target, and adds the verbs of the selected item as a group of their own at the menu's end.</summary>
		internal IList Complete(IList commands)
		{
			var items = commands.Cast<object>().ToList();
			foreach (var item in items.OfType<MenuItem>())
				item.CommandTarget = host;
			if (Verbs.Count > 0 && items.Count > 0)
				items.Add(new Separator());
			foreach (DesignerVerb verb in Verbs) {
				var item = new MenuItem { Header = MenuService.ConvertLabel(verb.Text), IsEnabled = verb.Enabled };
				item.Click += delegate {
					try {
						verb.Invoke();
					} catch (Exception ex) {
						ICSharpCode.SharpDevelop.SD.MessageService.ShowException(ex);
					}
				};
				items.Add(item);
			}
			return items;
		}
	}
}

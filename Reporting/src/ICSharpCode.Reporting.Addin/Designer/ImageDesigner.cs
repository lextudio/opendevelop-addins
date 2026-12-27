/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 21.06.2015
 * Time: 10:37
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Windows.Forms.Design;
using ICSharpCode.Core;
using ICSharpCode.Reporting.Addin.DesignableItems;
using ICSharpCode.Reporting.Addin.TypeProvider;

namespace ICSharpCode.Reporting.Addin.Designer
{
	/// <summary>
	/// Description of ShapeDesigner.
	/// </summary>
	public class ImageDesigner:ControlDesigner
	{
		ISelectionService selectionService;
		IComponentChangeService componentChangeService;
		
		public ImageDesigner()
		{
		}
		
		public override void Initialize(IComponent component){
		
			if (component == null) {
				throw new ArgumentNullException("component");
			}
			base.Initialize(component);
			
			this.componentChangeService = (IComponentChangeService)component.Site.GetService(typeof(IComponentChangeService));
			if (componentChangeService != null) {
				componentChangeService.ComponentChanging += OnComponentChanging;
				componentChangeService.ComponentChanged += OnComponentChanged;
				componentChangeService.ComponentRename += new ComponentRenameEventHandler(OnComponentRename);
			}
			
			selectionService = GetService(typeof(ISelectionService)) as ISelectionService;
			if (selectionService != null)
			{
				selectionService.SelectionChanged += OnSelectionChanged;
			}
			
		}
		
		protected override void PostFilterProperties(System.Collections.IDictionary properties){
			TypeProviderHelper.RemoveProperties(properties);
			base.PostFilterProperties(properties);
		}
		
		/// <summary>The Properties pad has no editor for files, so the choice is in the item's context menu.</summary>
		public override DesignerVerbCollection Verbs {
			get {
				return new DesignerVerbCollection(new[] {
					new DesignerVerb(ResourceService.GetString("SharpReport.ChoosePicture"),OnChoosePicture)
				});
			}
		}


		void OnChoosePicture (object sender,EventArgs e)
		{
			const string pictures = "*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff";
			var current = ((BaseImageItem)Component).AbsoluteFileName;
			var dialog = new Microsoft.Win32.OpenFileDialog { Filter = pictures + "|" + pictures, CheckFileExists = true };
			if (System.IO.File.Exists(current))
				dialog.InitialDirectory = System.IO.Path.GetDirectoryName(current);
			if (dialog.ShowDialog() == true)
				SetPicture(dialog.FileName);
		}


		internal void SetPicture (string fileName)
		{
			var host = (IDesignerHost)GetService(typeof(IDesignerHost));
			using (var transaction = host.CreateTransaction("ImageFileName")) {
				TypeDescriptor.GetProperties(Component)["ImageFileName"].SetValue(Component,fileName);
				transaction.Commit();
			}
		}


		void OnComponentChanging (object sender,ComponentChangingEventArgs e){
		
//			System.Console.WriteLine("changing");
//			System.Console.WriteLine("{0}",this.baseLine.ClientRectangle);
		}
		
		
		void OnComponentChanged(object sender,ComponentChangedEventArgs e){
		
//			System.Console.WriteLine("changed");
//			System.Console.WriteLine("{0}",this.baseLine.ClientRectangle);
		}
		
		
		void OnComponentRename(object sender,ComponentRenameEventArgs e) {
			if (e.Component == Component) {
				Control.Name = e.NewName;
				Control.Invalidate();
			}
		}
		
		
		void OnSelectionChanged(object sender, EventArgs e){
		
			Control.Invalidate(  );
		}
		
		protected override void Dispose(bool disposing){
		
		
			if (this.componentChangeService != null) {
				componentChangeService.ComponentChanging -= OnComponentChanging;
				componentChangeService.ComponentChanged -= OnComponentChanged;
				componentChangeService.ComponentRename -= OnComponentRename;
			}
			if (selectionService != null) {
				selectionService.SelectionChanged -= OnSelectionChanged;
			}
			
			base.Dispose(disposing);
		}
	}
}

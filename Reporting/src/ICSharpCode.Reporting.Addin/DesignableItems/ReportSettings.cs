/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 15.03.2014
 * Time: 18:15
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;
using System.ComponentModel;
using System.ComponentModel.Design;
using System.Drawing;
using System.Drawing.Design;
using System.IO;
using ICSharpCode.Reporting.Globals;
using ICSharpCode.Reporting.Interfaces;
using ICSharpCode.Reporting.Addin.Dialogs;
using ICSharpCode.Reporting.Addin.XML;
using Xceed.Wpf.Toolkit.PropertyGrid.Editors;

namespace ICSharpCode.Reporting.Addin.DesignableItems
{
	public class ReportSettingsDesigner:ComponentDesigner
	{
		const string settingsName = "ReportSettings";
		
		public override void Initialize(IComponent component)
		{
			base.Initialize(component);
			component.Site.Name = ReportSettingsDesigner.settingsName;
		}
	}
	
	
	[Designer(typeof(ReportSettingsDesigner))]
	public class ReportSettings:Component,IReportSettings,IKeepsUnknownElements,INotifyPropertyChanged
	{
		
		public ReportSettings()
		{
			this.pageSize = GlobalValues.DefaultPageSize;
			BaseValues();
		}
		
		
		void BaseValues()
		{
			
//			this.UseStandardPrinter = true;
//			this.GraphicsUnit = GraphicsUnit.Pixel;
//			this.Padding = new Padding(5);
//			this.DefaultFont = GlobalValues.DefaultFont;
//			this.ReportType = ReportType.FormSheet;
//			
			this.DataModel = PushPullModel.FormSheet;
//			
//			this.CommandType =  System.Data.CommandType.Text;
//			this.ConnectionString = String.Empty;
//			this.CommandText = String.Empty;
//			
			this.TopMargin = GlobalValues.DefaultPageMargin.Left;
			this.BottomMargin = GlobalValues.DefaultPageMargin.Bottom;
			this.LeftMargin = GlobalValues.DefaultPageMargin.Left;
			this.RightMargin = GlobalValues.DefaultPageMargin.Right;
//			
//			this.availableFields = new AvailableFieldsCollection();
//			this.groupingsCollection = new GroupColumnCollection();
			this.SortColumnsCollection = new SortColumnCollection();
			this.GroupColumnsCollection = new GroupColumnCollection();
//			this.sqlParameters = new SqlParameterCollection();
			ParameterCollection = new ParameterCollection();
//			this.NoDataMessage = "No Data for this Report";
		}
		
		
		string reportName;
		
		[Category("Base Settings")]
		public string ReportName
		{
			get {
				if (string.IsNullOrEmpty(reportName)) {
					reportName = GlobalValues.DefaultReportName;
				}
				return reportName;
			}
			set {
				if (reportName != value) {
					reportName = value;
				}
			}
		}
		
		
		string fileName;
		[Category("Base Settings")]
//		[XmlIgnoreAttribute]
		public string FileName
		{
			get {
				if (String.IsNullOrEmpty(fileName)) {
					fileName = GlobalValues.PlainFileName;
				}
				// A report that was not saved yet has a name only, and is in no folder.
				return Path.IsPathRooted(fileName) ? Path.GetFullPath(fileName) : fileName;
			}
			set {
				fileName = value;
			}
		}
		
		
//		[Browsable(true), Category("Base Settings")]
//		public ReportType ReportType {get;set;}
//		
		
		[Category("Page Settings")]
		public int BottomMargin {get;set;}
			
		
		[Category("Page Settings")]
		public int TopMargin  {get;set;}
		
		
		[Category("Page Settings")]
		public int LeftMargin {get;set;}
		
		
		[Category("Page Settings")]
		public int RightMargin  {get;set;}
			
		Size pageSize;
		
		[Category("Page Settings")]
		public Size PageSize {
			get {
				// The file of a landscape report holds the size already turned.
				return Landscape && pageSize.Height > pageSize.Width ? new Size(pageSize.Height, pageSize.Width) : pageSize;
			}
			set {
				pageSize = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageSize)));
			}
		}
		

		
		[Category("Page Settings")]
		public bool Landscape {
			get { return landscape; }
			set {
				if (landscape && !value && pageSize.Width > pageSize.Height)
					pageSize = new Size(pageSize.Height, pageSize.Width);
				landscape = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PageSize)));
			}
		}

		bool landscape;

		/// <summary>For the row of PageSize in the Properties pad, which follows Landscape with it. The pad does not make its rows anew
		/// while the focus is in one of them.</summary>
		[Browsable(false)]
		public event PropertyChangedEventHandler PropertyChanged;
		
		[Category("Data")]
		public PushPullModel DataModel {get;set;}
		
		
//		[Category("Parameters")]
//		[EditorAttribute ( typeof(ParameterCollectionEditor),
//		                  typeof(System.Drawing.Design.UITypeEditor) )]
		
		public ParameterCollection ParameterCollection {get; private set;}
	
		[Category("Sorting/Grouping")]
		[EditorAttribute(typeof(SortingCollectionEditor), typeof(ITypeEditor))]
		public SortColumnCollection SortColumnsCollection {get;private set;}
		
		[Category("Sorting/Grouping")]
		[EditorAttribute(typeof(GroupingCollectionEditor), typeof(ITypeEditor))]
		public GroupColumnCollection GroupColumnsCollection {get;private set;}

		[Browsable(false)]
		[System.Xml.Serialization.XmlIgnore]
		public string UnknownElements {get;set;}
		
	}
}

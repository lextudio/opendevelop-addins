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
using System.Drawing;
using System.Linq;

using ICSharpCode.Reporting.DataManager.Listhandling;
using ICSharpCode.Reporting.Exporter.Visitors;
using ICSharpCode.Reporting.Interfaces;
using ICSharpCode.Reporting.Interfaces.Export;
using ICSharpCode.Reporting.Items;
using ICSharpCode.Reporting.PageBuilder.Converter;
using ICSharpCode.Reporting.PageBuilder.ExportColumns;

namespace ICSharpCode.Reporting.PageBuilder
{
	/// <summary>
	/// Description of DataPageBuilder.
	/// </summary>
	
	public class DataPageBuilder:BasePageBuilder{
	
		public DataPageBuilder(IReportModel reportModel,IEnumerable list):base(reportModel){
			List = list;
		}
		
		
		public override void BuildExportList(){
			CreateDataSource();
			SetupExpressionRunner(ReportModel.ReportSettings,DataSource);
			base.BuildExportList();
			BuildDetail();
			ExpressionRunner.Visitor.SetCurrentDataSource(DataSource.CurrentList);
			// Without room below the rows the footer gets a page of its own, as in SharpDevelop 4.
			if (ReportModel.ReportFooter.Items.Any() && detailBottom > ReportFooterTop)
				PerformPageBreak();
			BuildReportFooter();
			AddPage(CurrentPage);
			UpdatePageInfo();
			ExpressionRunner.Run();
			var formatVisitor = new FormatVisitor();
			formatVisitor.Run(Pages);
			var dv = new DebugVisitor();
			dv.Run(Pages);
		}
		
		
		void BuildDetail(){
			CurrentSection = ReportModel.DetailSection;
			if(DataSourceContainsData()) {
				CurrentLocation = DetailStart;
				var converter = new ContainerConverter(DetailStart);
				if (IsGrouped()) {
					BuildGroupedDetails(converter,DetailStart);
				} else {
					BuildSortedDetails(converter,DetailStart);
				}
			}
		}

		void BuildGroupedDetails (IContainerConverter converter,Point startPosition) {
			var groupHeader = CurrentSection.Items.OfType<GroupHeader>().FirstOrDefault();
			if (groupHeader == null) {
				BuildSortedDetails(converter,startPosition);
				return;
			}
			
			var rowItems = CurrentSection.Items.Where(item => !(item is GroupHeader)).ToList();
			// The rows begin where they are in the designer, or below the header if they are beside it.
			var headerBottom = groupHeader.Location.Y + groupHeader.Size.Height + 3;
			var rowTop = rowItems.Any() ? rowItems.Min(item => item.Location.Y) : 0;
			var headerHeight = Math.Max(headerBottom, rowTop);
			var rowHeight = rowItems.Any() ? rowItems.Max(item => item.Location.Y + item.Size.Height) - rowTop + 5 : 0;

			var exportRows = new List<IExportContainer>();
			var pagePosition = startPosition;
			var groups = DataSource.GroupedList.ToList();
			foreach (var grouping in groups) {
				var headerContainer = CreateGroupHeaderContainer(converter,groupHeader,grouping,new Size(CurrentSection.Size.Width,headerHeight));
				// A header does not stay alone at the end of a page.
				if (exportRows.Any() && pagePosition.Y + headerContainer.DesiredSize.Height + rowHeight > DetailEnds.Y)
					pagePosition = StartNextPage(exportRows);
				pagePosition = AddToPage(exportRows,headerContainer,pagePosition);
				
				if (rowItems.Any()) {
					foreach (var child in grouping) {
						var rowContainer = CreateContainerForSection(CurrentPage,pagePosition);
						rowContainer.Size = new Size(CurrentSection.Size.Width,rowHeight);
						var convertedItems = FillAndConvert(rowContainer,child,rowItems,converter);
						convertedItems.ForEach(item => item.Location = new Point(item.Location.X,item.Location.Y - rowTop));
						rowContainer.ExportedItems.AddRange(convertedItems);
						EvaluateExpressionsInRow(rowContainer);
						MeasureAndArrangeContainer(rowContainer);
						if (PageFull(rowContainer))
							pagePosition = StartNextPage(exportRows);
						pagePosition = AddToPage(exportRows,rowContainer,pagePosition);
					}
				}

				if (groupHeader.PageBreakOnGroupChange && grouping != groups.Last())
					pagePosition = StartNextPage(exportRows);
			}
			InsertExportRows(exportRows);
		}
		

		ExportContainer CreateGroupHeaderContainer(IContainerConverter converter,GroupHeader groupHeader,IGrouping<object, object> grouping,Size size)
		{
			var headerContainer = CreateContainerForSection(CurrentPage,DetailStart);
			headerContainer.Size = size;
			headerContainer.ExportedItems.AddRange(FillAndConvert(headerContainer,grouping.First(),new List<IPrintableObject> { groupHeader },converter));
			EvaluateExpressionsInGroups(headerContainer,grouping);
			MeasureAndArrangeContainer(headerContainer);
			return headerContainer;
		}


		Point StartNextPage(List<IExportContainer> exportRows)
		{
			InsertExportRows(exportRows);
			exportRows.Clear();
			PerformPageBreak();
			return DetailStart;
		}


		Point AddToPage(List<IExportContainer> exportRows,ExportContainer container,Point position)
		{
			container.Location = position;
			container.Parent = CurrentPage;
			exportRows.Add(container);
			return new Point(position.X,container.DisplayRectangle.Bottom);
		}


		void EvaluateExpressionsInGroups(ExportContainer sectionContainer, IGrouping<object, object> grouping){
			ExpressionRunner.Visitor.SetCurrentDataSource(grouping);
			ExpressionRunner.Visitor.Visit(sectionContainer);
		}

		
		// An aggregate function in a row is that of all the rows, as it is for the text of an item.
		void EvaluateExpressionsInRow(ExportContainer rowContainer){
			SetAllRows();
			ExpressionRunner.Visitor.EvaluateRow(rowContainer);
		}


		void SetAllRows(){
			ExpressionRunner.Visitor.SetCurrentDataSource(IsGrouped() ? DataSource.GroupedList : DataSource.SortedList);
		}


		void BuildSortedDetails(IContainerConverter converter,Point startPosition){
			
			var exportRows = new List<IExportContainer>();
			var pagePosition = startPosition;
			foreach (var element in IsGrouped() ? DataSource.GroupedList.SelectMany(grouping => grouping) : DataSource.SortedList) {
				var sectionContainer = CreateContainerForSection(CurrentPage, pagePosition);
				var convertedItems = FillAndConvert(sectionContainer,element,ReportModel.DetailSection.Items,converter);
				
				sectionContainer.ExportedItems.AddRange(convertedItems);
				EvaluateExpressionsInRow(sectionContainer);
				MeasureAndArrangeContainer(sectionContainer);
				
				if (PageFull(sectionContainer)) {
					InsertExportRows(exportRows);
					exportRows.Clear();
					PerformPageBreak();
					pagePosition = DetailStart;
					sectionContainer.Location = pagePosition;
				}

				exportRows.Add(sectionContainer);
				pagePosition = new Point(CurrentSection.Location.X, pagePosition.Y + sectionContainer.DesiredSize.Height + 1);
			}

			InsertExportRows(exportRows);
		}
		
		
		void PerformPageBreak(){
			CurrentPage.PageInfo.PageNumber = Pages.Count + 1;
			Pages.Add(CurrentPage);
			CurrentPage = CreateNewPage();
			// The page may begin with the header of a group, whose rows are not those of the page's sections.
			SetAllRows();
			WriteStandardSections();
			CurrentLocation = DetailStart;
		}

		
		bool IsGrouped(){
			return DataSource.OrderGroup == OrderGroup.Grouped;
		}

		
		List<IExportColumn> FillAndConvert(ExportContainer parent, object current, List<IPrintableObject> dataItems, IContainerConverter converter)
		{
			DataSource.Fill(dataItems, current);
			var convertedItems = converter.CreateConvertedList(dataItems.ToList());
			converter.SetParent(parent, convertedItems);
			SetRow(convertedItems, current);
			return convertedItems;
		}
		
		
		static void SetRow(IEnumerable<IExportColumn> items, object row)
		{
			foreach (var item in items) {
				var container = item as IExportContainer;
				if (container != null)
					SetRow(container.ExportedItems, row);
				var text = item as ExportText;
				if (text != null)
					text.Row = row;
			}
		}


		void CreateDataSource(){
			DataSource = new CollectionDataSource(List, ReportModel.ReportSettings);
			if (DataSourceContainsData()) {
				DataSource.Bind();
			}
		}
		
		
		bool DataSourceContainsData () {
			if (DataSource.Count > 0) {
				return true;
			}
			return false;
		}
		
		
		void MeasureAndArrangeContainer(IExportContainer container){
			container.DesiredSize = MeasureElement(container);
			ArrangeContainer(container);
		}

		
		ExportContainer CreateContainerForSection(ExportPage parent,Point location ){
			var detail = (ExportContainer)CurrentSection.CreateExportColumn();
			detail.Location = location;
			detail.Parent = parent;
			return detail;
		}
		
		
		/// <summary>Where the rows of the current page end.</summary>
		int detailBottom;

		void InsertExportRows(List<IExportContainer> list){
			detailBottom = list.Any() ? list.Max(row => row.DisplayRectangle.Bottom) : 0;
			if (Pages.Count == 0) {
				CurrentPage.ExportedItems.InsertRange(2, list);
			} else {
				CurrentPage.ExportedItems.InsertRange(1, list);
			}
		}
		
		
		internal CollectionDataSource DataSource {get; private set;}
		
		internal IEnumerable List {get; private set;}
		
		protected IReportContainer CurrentSection { get; private set; }
		
	}
}

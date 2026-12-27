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
using System.ComponentModel;
using System.Linq;

using ICSharpCode.Reporting.BaseClasses;
using ICSharpCode.Reporting.DataSource;
using ICSharpCode.Reporting.Interfaces;
using ICSharpCode.Reporting.Interfaces.Data;
using ICSharpCode.Reporting.Items;

namespace ICSharpCode.Reporting.DataManager.Listhandling
{
	/// <summary>
	/// Description of DataSource.
	/// </summary>
	public enum OrderGroup {
		AsIs,
		Sorted,
		Grouped
	}
	
	public class CollectionDataSource:IDataSource
	{
		readonly DataCollection<object> baseList;
		readonly IReportSettings reportSettings;
		readonly PropertyDescriptorCollection listProperties;

	
		public CollectionDataSource(IEnumerable list, IReportSettings reportSettings)
		{
			if (list == null)
				throw new ArgumentNullException("list");
			if (reportSettings == null)
				throw new ArgumentNullException("reportSettings");
			baseList = CreateBaseList(list);
			CurrentList = baseList;
			
			this.reportSettings = reportSettings;
			// The columns of a DataView are known only at run time.
			var typedList = list as ITypedList;
			this.listProperties = typedList != null ? typedList.GetItemProperties(null) : this.baseList.GetItemProperties(null);
			OrderGroup = OrderGroup.AsIs;
		}
	
		
		public Collection<AbstractColumn> AvailableFields {
			get {
				var availableFields = new Collection<AbstractColumn>();
				foreach (PropertyDescriptor p in this.listProperties){
					availableFields.Add (new AbstractColumn(p.Name,p.PropertyType));
				}
				return availableFields;
			}
		}
		
		
		public IList <object> CurrentList {get;private set;}
		
		
		public int Count {
			get {return baseList.Count;}	
		}
		
		public object Current {get; private set;}
		
		public OrderGroup OrderGroup {get; private set;}
		
		public IEnumerable<object> SortedList {get; private set;}
		
		public IEnumerable<IGrouping<object, object>> GroupedList {get;private set;}
		
		#region Sort
		
		void Sort()
		{
			if (reportSettings.SortColumnsCollection.Count > 0) {
				SortedList = SortInternal();
				OrderGroup = OrderGroup.Sorted;
			} else {
				OrderGroup = OrderGroup.AsIs;
				SortedList = CurrentList;
			}

		}
		
		
		IEnumerable<object> SortInternal (){
			return SortBy(reportSettings.SortColumnsCollection.Cast<SortColumn>());
		}


		/// <summary>The list sorted by all the columns. Entries with the same values stay as they are in the list.</summary>
		List<object> SortBy(IEnumerable<SortColumn> columns)
		{
			IOrderedEnumerable<object> sorted = null;
			foreach (var column in columns) {
				var property = FindProperty(column.ColumnName);
				Func<object, object> value = o => property.GetValue(o);
				var comparer = new SortColumnComparer(column);
				sorted = sorted == null ? baseList.OrderBy(value, comparer) : sorted.ThenBy(value, comparer);
			}
			return sorted == null ? baseList.ToList() : sorted.ToList();
		}


		PropertyDescriptor FindProperty(string columnName)
		{
			var property = listProperties.Find(columnName,true);
			if (property == null)
				throw new InvalidOperationException(String.Format("The report sorts or groups by the column '{0}', which its list does not have.",columnName));
			return property;
		}
		
		#endregion
		
		
		#region Grouping
		
		void Group()
		{
			OrderGroup = OrderGroup.Grouped;
			GroupedList = GroupInternal();
		}
	
		
		/// <summary>The first column makes the groups, the further ones only sort, as in SharpDevelop 4. The sort columns of the report order the rows in a group.</summary>
		IEnumerable<IGrouping<object, object>> GroupInternal () {
			var columns = reportSettings.GroupColumnsCollection.Cast<GroupColumn>().ToList();
			var groupProperty = FindProperty(columns[0].ColumnName);
			var sortColumns = columns.Cast<SortColumn>().Concat(columns.Select(column => column.GroupSortColumn).Where(column => column != null))
				.Concat(reportSettings.SortColumnsCollection.Cast<SortColumn>());
			return SortBy(sortColumns).GroupBy(o => groupProperty.GetValue(o)).ToList();
		}
		
		#endregion
		
		public void Bind()
		{
			if (reportSettings.GroupColumnsCollection.Any()) {
				Group();
			} else {
				Sort();
			}
		}
		
		
		#region Fill
		
		public void Fill (List<IPrintableObject> collection, object current) {
			Current = current;
			foreach (var element in collection) {
				var container = element as ReportContainer;
				if (container != null) {
					FillFromList(container.Items);
				} else {
					FillInternal(element);
				}
			}
		}
		
		void FillFromList(List<IPrintableObject> collection)
		{
			foreach (IPrintableObject item in collection) {
				FillInternal(item);
			}
		}


		void FillInternal(IPrintableObject item)
		{
			var dbItem = item as IDataItem;
			if (dbItem != null) {
				dbItem.DBValue = String.Empty;
				dbItem.DBValue = ReadValueFromProperty(dbItem.ColumnName);
				if (String.IsNullOrEmpty(dbItem.DataType)) {
					dbItem.DataType = SetTypeFromProperty(dbItem.ColumnName).ToString();
				}
			}
		}
		
		
		string ReadValueFromProperty (string columnName) {
			if (String.IsNullOrEmpty(columnName)) {
				return "Missing ColumnName";
			}
			var propertyPath = Current.ParsePropertyPath(columnName);
			try {
				var val = propertyPath.Evaluate(Current);
					return val == null ? String.Empty : val.ToString();
			} catch (Exception e) {
				Console.WriteLine(" Cant' find <{0}>",columnName);
//				throw e;
			}
			return String.Empty;
		}
		
		
		Type SetTypeFromProperty (string columnName) {
			var p = listProperties.Find(columnName,true);
			return p == null ? typeof(string) : p.PropertyType;
		}
		
		#endregion
		
		
		static DataCollection<object> CreateBaseList(IEnumerable source)
		{
			Type elementType = source is ITypedList ? typeof(object) : source.AsQueryable().ElementType;
			var list = new DataCollection<object>(elementType);
			list.AddRange(source);
			return list;
		}
	}
}

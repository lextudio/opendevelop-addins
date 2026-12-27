/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 29.05.2015
 * Time: 20:50
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System;
using System.ComponentModel;
using ICSharpCode.Reporting.Addin.XML;
using ICSharpCode.Reporting.BaseClasses;

namespace ICSharpCode.Reporting.Addin.DesignableItems
{
	/// <summary>
	/// Description of Group_SortColumns.
	/// </summary>
	public class SortColumn:ICSharpCode.Reporting.Items.SortColumn, IKeepsUnknownElements
	{
		[Browsable(false)]
		[System.Xml.Serialization.XmlIgnore]
		public string[] UnknownElements {get;set;}
	}
	
	public class GroupColumn:ICSharpCode.Reporting.Items.GroupColumn, IKeepsUnknownElements
	{
		[Browsable(false)]
		[System.Xml.Serialization.XmlIgnore]
		public string[] UnknownElements {get;set;}
	}
}

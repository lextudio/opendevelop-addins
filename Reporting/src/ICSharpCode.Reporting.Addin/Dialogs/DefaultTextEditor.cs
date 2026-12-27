/*
 * Created by SharpDevelop.
 * User: Peter Forstmeier
 * Date: 11.05.2014
 * Time: 18:06
 * 
 * To change this template use Tools | Options | Coding | Edit Standard Headers.
 */
using System.Windows.Forms;
using ICSharpCode.Reports.Core.Dialogs;
using Xceed.Wpf.Toolkit.PropertyGrid;

namespace ICSharpCode.Reporting.Addin.Dialogs
{
	/// <summary>
	/// Description of DefaultTextEditor.
	/// </summary>
	public class DefaultTextEditor:DialogButtonEditor
	{
		protected override string EditValue(PropertyItem propertyItem, string value)
		{
			using var ed = new TextEditorDialog(value, propertyItem.DisplayName);
			return ed.ShowDialog() == DialogResult.OK ? ed.TextValue : value;
		}
	}
}

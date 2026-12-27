// Copyright (c) AlphaSierraPapa for the SharpDevelop Team (for details please see \doc\copyright.txt)
// This code is distributed under the GNU LGPL (for details please see \doc\license.txt)

using System;
using System.Windows.Forms;
using ICSharpCode.Core;

using ICSharpCode.Reporting.Addin.Dialogs;

namespace ICSharpCode.Reports.Core.Dialogs
{
	/// <summary>
	/// Description of EditorDialog.
	/// </summary>
	/// 
	
	
	public partial class TextEditorDialog : Form,IStringBasedEditorDialog
	{
		string textValue;
	
		
		private TextEditorDialog()
		{
			InitializeComponent();
		}
		
		
		public TextEditorDialog(string text,string header):this()
		{
			this.textValue = text;
			// The box needs both characters of a line end, a report has one.
			this.textBox1.Text = this.textValue.ReplaceLineEndings("\r\n");
			this.okButton.Text = ResourceService.GetString("Global.OKButtonText");
			this.cancelButton.Text = ResourceService.GetString("Global.CancelButtonText");
			this.Text = String.IsNullOrEmpty(header) ? this.Name : header;
		}
		
		
		public string TextValue {
			get { 
				return textValue.Trim();
			}
		}
		
		
		void OkButtonClick(object sender, EventArgs e)
		{
			textValue = this.textBox1.Text;
		}
		
	}
}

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
using System.Collections.Generic;
using System.Linq;

using ICSharpCode.Core;

namespace ICSharpCode.FiletypeRegisterer
{
	public class FiletypeAssociation
	{
		string id;
		string icon;
		string text;
		
		public FiletypeAssociation(string id, string icon, string text)
		{
			this.id = id;
			this.icon = icon;
			this.text = text;
		}
		
		public string Extension {
			get {
				return id;
			}
		}
		
		public string Icon {
			get {
				return icon;
			}
		}
		
		public string Text {
			get {
				return text;
			}
		}
	}
	
	/// <summary>
	/// The file types the Register Filetypes options panel offers to associate with the IDE.
	/// </summary>
	public static class FiletypeAssociations
	{
		static FiletypeAssociation Create(string extension, string icon, string text)
			=> new FiletypeAssociation(extension,
			                               StringParser.Parse("${AddInPath:ICSharpCode.FiletypeRegisterer}/filetypes/" + icon),
			                               StringParser.Parse(text));
		
		/// <summary>
		/// Whether this IDE opens an add-in package: older versions have no opener for it, and a file type that opens with
		/// nothing must not be offered. The AddIn Manager contributes its opener under this id.
		/// </summary>
		static bool OpensAddInPackages
			=> AddInTree.GetTreeNode("/SharpDevelop/Workbench/DisplayBindings", false)?.Codons.Any(c => c.Id == "AddInManager") == true;

		public static List<FiletypeAssociation> GetList()
		{
			var list = new List<FiletypeAssociation> {
				Create("sln", "cmbx.ico", "${res:ICSharpCode.FiletypeRegisterer.SolutionFileAssozisation}"),
				Create("slnx", "cmbx.ico", "${res:ICSharpCode.FiletypeRegisterer.SolutionFileAssozisation}"),
				Create("csproj", "prjx.ico", "C# ${res:ICSharpCode.FiletypeRegisterer.Project}"),
				Create("vbproj", "prjx.ico", "VB ${res:ICSharpCode.FiletypeRegisterer.Project}"),
				Create("odaddin", "addin.ico", "OpenDevelop ${res:AddInManager.FileAssociation}"),
				Create("cs", "cs.ico", "${res:ICSharpCode.FiletypeRegisterer.CSharpSourceFileAssozisation}"),
				Create("vb", "vb.ico", "${res:ICSharpCode.FiletypeRegisterer.VBNetSourceFileAssozisation}"),
				Create("resx", "resx.ico", "${res:ICSharpCode.FiletypeRegisterer.ResXResourceFilesFileAssozisation}"),
				Create("resources", "resx.ico", "${res:ICSharpCode.FiletypeRegisterer.BinaryResourceFilesFileAssozisation}"),
				Create("xml", "xml.ico", "${res:ICSharpCode.FiletypeRegisterer.XmlFileAssozisation}"),
			};
			if (!OpensAddInPackages)
				list.RemoveAll(type => type.Extension == "odaddin");
			return list;
		}
	}
}

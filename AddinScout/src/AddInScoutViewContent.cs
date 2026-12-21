// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team

using ICSharpCode.SharpDevelop.Workbench;

namespace AddInScout
{
	/// <summary>The document that hosts <see cref="AddInScoutView"/>.</summary>
	public class AddInScoutViewContent : AbstractViewContent
	{
		readonly AddInScoutView view = new AddInScoutView();

		public AddInScoutViewContent()
		{
			this.TitleName = "AddIn Scout";
		}

		public override object Control => view;

		public override object InitiallyFocusedControl => view.SearchBox;

		public override bool IsViewOnly => true;
	}
}

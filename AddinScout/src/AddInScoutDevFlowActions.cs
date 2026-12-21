using System.Linq;
using System.Text.Json;
using ICSharpCode.SharpDevelop;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace AddInScout
{
	/// <summary>Integration-test probes: they select in the open AddIn Scout as a click does and report what it shows.</summary>
	[DevFlowUIThread]
	public static class AddInScoutDevFlowActions
	{
		[DevFlowAction("od.addin-scout.select-add-in", Description = "Select an add-in by name in the open AddIn Scout and report what it shows; with a path, select that path below it")]
		public static string SelectAddIn(string name, string path = "") => Report(view => view.SelectAddIn(name, path));

		[DevFlowAction("od.addin-scout.select-path", Description = "Select an extension path in the open AddIn Scout's path tree and report what it shows")]
		public static string SelectPath(string path) => Report(view => view.SelectPath(path));

		[DevFlowAction("od.addin-scout.search", Description = "Type a search text in the open AddIn Scout and report what it shows")]
		public static string Search(string text) => Report(view => { view.SearchBox.Text = text; return true; });

		static string Report(System.Func<AddInScoutView, bool> act)
		{
			var view = SD.Workbench.ViewContentCollection.OfType<AddInScoutViewContent>().Select(c => (AddInScoutView)c.Control).FirstOrDefault();
			if (view == null)
				return JsonSerializer.Serialize(new { success = false, error = "AddIn Scout is not open." });
			bool found = act(view);
			view.UpdateLayout();
			return JsonSerializer.Serialize(new {
				success = found,
				addIn = view.AddInName.Text,
				path = view.PathText.Text,
				codons = view.CodonList.Items.Cast<CodonRow>().Select(c => new { type = c.Type, id = c.Id, addIn = c.AddInName }),
				realizedRows = Enumerable.Range(0, view.CodonList.Items.Count).Count(i => view.CodonList.ItemContainerGenerator.ContainerFromIndex(i) != null),
				visibleAddIns = view.AddInTreeView.Items.Cast<ScoutNode>().Where(n => n.IsVisible).Select(n => n.Name),
			});
		}
	}
}

// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using ICSharpCode.Core;
using ICSharpCode.SharpDevelop;

namespace AddInScout
{
	/// <summary>
	/// Browses the AddInTree: the add-ins or the merged extension paths on the left, the selected add-in and the codons of
	/// the selected path on the right.
	/// </summary>
	public partial class AddInScoutView : UserControl
	{
		readonly List<ScoutNode> addInNodes, pathNodes;
		AddIn currentAddIn;

		public AddInScoutView()
		{
			InitializeComponent();
			var addIns = SD.AddInTree.AddIns;
			addInNodes = ScoutModel.BuildAddIns(addIns);
			pathNodes = ScoutModel.BuildPaths(addIns);
			AddInTreeView.ItemsSource = addInNodes;
			PathTreeView.ItemsSource = pathNodes;

			int disabled = addIns.Count(a => !a.Enabled);
			SummaryText.Text = addIns.Count + " add-ins" + (disabled > 0 ? ", " + disabled + " disabled" : "");
			ShowAddIn(null);
			ShowPath(null, null);
			if (addInNodes.Count > 0)
				addInNodes[0].IsSelected = true;
		}

		/// <summary>Selects an add-in by its name, or a path below it, as a click in the list does.</summary>
		internal bool SelectAddIn(string name, string path)
		{
			var node = addInNodes.FirstOrDefault(n => n.Name == name);
			if (node != null && !string.IsNullOrEmpty(path)) {
				node.IsExpanded = true;
				node = node.Children.FirstOrDefault(n => n.Path == path);
			}
			if (node == null)
				return false;
			Tabs.SelectedIndex = 0;
			AddInTreeView.UpdateLayout();
			node.IsSelected = true;
			return true;
		}

		/// <summary>Selects an extension path in the merged tree, as a click there does.</summary>
		internal bool SelectPath(string path)
		{
			var siblings = pathNodes;
			ScoutNode node = null;
			foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
				if (node != null)
					node.IsExpanded = true;
				node = siblings.FirstOrDefault(n => n.Name == part);
				if (node == null)
					return false;
				siblings = node.Children;
			}
			if (node == null)
				return false;
			Tabs.SelectedIndex = 1;
			PathTreeView.UpdateLayout();
			node.IsSelected = true;
			return true;
		}

		void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
		{
			if (e.NewValue is ScoutNode node)
				ShowNode(node);
		}

		void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			// Selections inside the tabs bubble up to here too.
			if (e.OriginalSource != Tabs || AddInTreeView == null || PathTreeView == null)
				return;
			var tree = Tabs.SelectedIndex == 0 ? AddInTreeView : PathTreeView;
			if (tree.SelectedItem is ScoutNode node)
				ShowNode(node);
		}

		void ShowNode(ScoutNode node)
		{
			if (node.AddIn != null)
				ShowAddIn(node.AddIn);
			// Below an add-in only what it adds itself is listed (for the add-in, at its first path); the Paths tab lists all.
			ShowPath(node.Path ?? node.Children.FirstOrDefault()?.Path, node.AddIn);
		}

		void ShowAddIn(AddIn addIn)
		{
			currentAddIn = addIn;
			DetailsPanel.Visibility = addIn != null ? Visibility.Visible : Visibility.Collapsed;
			if (addIn == null)
				return;

			AddInName.Text = ScoutModel.DisplayName(addIn);
			SetText(AddInAuthor, ScoutModel.Property(addIn.Properties, "author"));
			SetText(AddInDescription, ScoutModel.Property(addIn.Properties, "description"));
			VersionText.Text = addIn.Version?.ToString() ?? "";
			VersionBadge.Visibility = VersionText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

			DisabledBadge.Visibility = addIn.Enabled ? Visibility.Collapsed : Visibility.Visible;
			SetText(ErrorText, addIn.CustomErrorMessage);

			FileText.Text = addIn.FileName ?? "";
			FileLine.Visibility = FileText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
			UrlText.Text = ScoutModel.Property(addIn.Properties, "url");
			UrlLine.Visibility = WebAddress(UrlText.Text) != null ? Visibility.Visible : Visibility.Collapsed;
			DetailsList.ItemsSource = ScoutModel.GetDetails(addIn);
			DetailsPanel.ScrollToTop();
		}

		void ShowPath(string path, AddIn addIn)
		{
			var codons = path == null ? new List<CodonRow>() : ScoutModel.GetCodons(path, addIn);
			PathText.Text = path ?? "No extension path selected";
			CodonCount.Text = path == null ? "" : codons.Count == 1 ? "1 codon" : codons.Count + " codons";
			CodonList.ItemsSource = codons;
			CodonList.Visibility = codons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
			EmptyText.Visibility = path != null && codons.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
		}

		void CodonList_SelectionChanged(object sender, SelectionChangedEventArgs e)
		{
			if (CodonList.SelectedItem is CodonRow row && row.AddIn != null && row.AddIn != currentAddIn)
				ShowAddIn(row.AddIn);
		}

		void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
		{
			string text = SearchBox.Text.Trim();
			SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
			foreach (var node in addInNodes.Concat(pathNodes)) {
				if (text.Length == 0)
					node.ClearFilter();
				else
					node.Filter(text);
			}
		}

		void SearchBox_KeyDown(object sender, KeyEventArgs e)
		{
			if (e.Key == Key.Escape && SearchBox.Text.Length > 0) {
				SearchBox.Clear();
				e.Handled = true;
			}
		}

		void OpenFile_Click(object sender, RoutedEventArgs e)
		{
			if (!string.IsNullOrEmpty(currentAddIn?.FileName))
				SD.FileService.OpenFile(FileName.Create(currentAddIn.FileName));
		}

		void OpenUrl_Click(object sender, RoutedEventArgs e)
		{
			var address = WebAddress(UrlText.Text);
			if (address == null)
				return;
			try {
				Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose();
			} catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) {
				SD.MessageService.ShowError(ex.Message);
			}
		}

		/// <summary>A manifest is not trusted to name something to start: only a web address is a link.</summary>
		static Uri WebAddress(string text)
			=> Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

		static void SetText(TextBlock block, string text)
		{
			block.Text = text ?? "";
			block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
		}
	}
}

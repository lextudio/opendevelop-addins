// Copyright (c) 2014 AlphaSierraPapa for the SharpDevelop Team

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;

using ICSharpCode.Core;
using ICSharpCode.Core.Presentation;

namespace AddInScout
{
	/// <summary>A node of either tree: an add-in, an extension path, or a folder on the way to one.</summary>
	public sealed class ScoutNode : INotifyPropertyChanged
	{
		bool isVisible = true, isExpanded, isSelected;
		bool? expandedBeforeSearch;

		public ScoutNode(string name, string iconKey)
		{
			Name = name;
			Icon = PresentationResourceService.GetImageSource(iconKey);
		}

		public string Name { get; }
		public ImageSource Icon { get; }
		public List<ScoutNode> Children { get; } = new List<ScoutNode>();

		/// <summary>The add-in this node is, or the one the extension below it belongs to; null in the merged tree.</summary>
		public AddIn AddIn { get; init; }

		/// <summary>The extension path, or null for an add-in.</summary>
		public string Path { get; init; }

		/// <summary>Drawn dimmed: an add-in that is not enabled.</summary>
		public bool IsDimmed { get; init; }

		public string ToolTip => Path ?? AddIn?.FileName;

		public bool IsVisible {
			get => isVisible;
			set => Set(ref isVisible, value, nameof(IsVisible));
		}

		public bool IsExpanded {
			get => isExpanded;
			set => Set(ref isExpanded, value, nameof(IsExpanded));
		}

		public bool IsSelected {
			get => isSelected;
			set => Set(ref isSelected, value, nameof(IsSelected));
		}

		/// <summary>
		/// Shows the nodes whose name contains the text, with their ancestors and everything below them, and expands down to
		/// them. It never collapses a node: WPF moves the selection out of a node that collapses.
		/// </summary>
		public bool Filter(string text)
		{
			expandedBeforeSearch ??= isExpanded;
			bool matches = Name.Contains(text, StringComparison.OrdinalIgnoreCase);
			bool childMatches = false;
			foreach (var child in Children)
				childMatches |= child.Filter(matches ? "" : text);
			IsVisible = matches || childMatches;
			if (!matches && childMatches)
				IsExpanded = true;
			return IsVisible;
		}

		/// <summary>Shows every node again, expanded as before the search, except that the selected node stays in view.</summary>
		/// <returns>Whether the selected node is this one or below it.</returns>
		public bool ClearFilter()
		{
			bool selectedBelow = false;
			foreach (var child in Children)
				selectedBelow |= child.ClearFilter();
			IsVisible = true;
			if (expandedBeforeSearch is bool expanded)
				IsExpanded = expanded || selectedBelow;
			expandedBeforeSearch = null;
			return selectedBelow || IsSelected;
		}

		public override string ToString() => Name;

		public event PropertyChangedEventHandler PropertyChanged;

		void Set(ref bool field, bool value, string name)
		{
			if (field == value)
				return;
			field = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
		}
	}

	/// <summary>One line of the add-in's details.</summary>
	public sealed record DetailRow(string Label, string Value);

	/// <summary>One codon of the selected extension path.</summary>
	public sealed class CodonRow
	{
		public CodonRow(Codon codon)
		{
			AddIn = codon.AddIn;
			Type = codon.Name;
			Id = codon.Id;
			AddInName = ScoutModel.DisplayName(codon.AddIn);
			Class = ScoutModel.Property(codon.Properties, "class");
			LabelSource = ScoutModel.Property(codon.Properties, "label");
			Label = StringParser.Parse(LabelSource);
			Conditions = string.Join("; ", codon.Conditions.Select(c => c.Name + ": " + c.Action));
		}

		public AddIn AddIn { get; }
		public string Type { get; }
		public string Id { get; }
		public string AddInName { get; }
		public string Class { get; }
		public string Label { get; }

		/// <summary>The label as the manifest has it, for example a ${res:...} key.</summary>
		public string LabelSource { get; }

		/// <summary>Each condition with what happens to the codon when it is not met.</summary>
		public string Conditions { get; }

		/// <summary>What a screen reader says for the row.</summary>
		public override string ToString() => Type + " " + Id;
	}

	/// <summary>Reads the AddInTree into what the view shows.</summary>
	public static class ScoutModel
	{
		const string FolderIcon = "Icons.16x16.FolderClosed";

		public static string Property(Properties properties, string name)
			=> properties.Contains(name) ? properties[name] ?? "" : "";

		public static string DisplayName(AddIn addIn)
		{
			if (addIn == null)
				return "";
			string name = Property(addIn.Properties, "name");
			return name.Length > 0 ? name : addIn.Manifest.PrimaryIdentity ?? System.IO.Path.GetFileNameWithoutExtension(addIn.FileName) ?? "";
		}

		/// <summary>Every add-in, with the extension paths it adds to when it is enabled.</summary>
		public static List<ScoutNode> BuildAddIns(IEnumerable<AddIn> addIns)
		{
			var nodes = new List<ScoutNode>();
			foreach (var addIn in addIns) {
				var node = new ScoutNode(DisplayName(addIn), "Icons.16x16.Extension") { AddIn = addIn, IsDimmed = !addIn.Enabled };
				if (addIn.Enabled) {
					foreach (string path in addIn.Paths.Keys.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
						node.Children.Add(new ScoutNode(path, FolderIcon) { AddIn = addIn, Path = path });
				}
				nodes.Add(node);
			}
			return nodes.OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
		}

		/// <summary>The extension paths of all enabled add-ins as one tree of folders.</summary>
		public static List<ScoutNode> BuildPaths(IEnumerable<AddIn> addIns)
		{
			var roots = new List<ScoutNode>();
			var byPath = new Dictionary<string, ScoutNode>();
			foreach (string path in addIns.Where(a => a.Enabled).SelectMany(a => a.Paths.Keys).Distinct().OrderBy(p => p, StringComparer.OrdinalIgnoreCase)) {
				var siblings = roots;
				string current = "";
				foreach (string part in path.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
					current += "/" + part;
					if (!byPath.TryGetValue(current, out var node)) {
						node = new ScoutNode(part, FolderIcon) { Path = current };
						byPath.Add(current, node);
						siblings.Add(node);
					}
					siblings = node.Children;
				}
			}
			return roots;
		}

		/// <summary>The codons of a path in the order the IDE uses them: those of one add-in, or of all when it is null.</summary>
		public static List<CodonRow> GetCodons(string path, AddIn addIn)
			=> AddInTree.GetTreeNode(path, false)?.Codons.Where(c => addIn == null || c.AddIn == addIn).Select(c => new CodonRow(c)).ToList()
				?? new List<CodonRow>();

		/// <summary>A range that ends at "any minor version" has the largest number there: 1.0-1.*, not 1.0-1.2147483647.</summary>
		static string Reference(AddInReference reference) => reference.ToString().Replace("." + int.MaxValue, ".*");

		public static List<DetailRow> GetDetails(AddIn addIn)
		{
			var rows = new List<DetailRow>();
			void Add(string label, IEnumerable<string> values)
			{
				string text = string.Join(Environment.NewLine, values.Where(v => !string.IsNullOrEmpty(v)));
				if (text.Length > 0)
					rows.Add(new DetailRow(label, text));
			}
			Add("Identity", addIn.Manifest.Identities.Select(i => i.Key + " " + i.Value));
			Add("Dependencies", addIn.Manifest.Dependencies.Select(Reference));
			Add("Conflicts", addIn.Manifest.Conflicts.Select(Reference));
			Add("Assemblies", addIn.Runtimes.Select(r => r.Assembly));
			Add("Copyright", new[] { Property(addIn.Properties, "copyright") });
			return rows;
		}
	}
}

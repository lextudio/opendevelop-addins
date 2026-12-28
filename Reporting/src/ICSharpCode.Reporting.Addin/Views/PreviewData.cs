using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using ICSharpCode.Reporting.BaseClasses;
using ICSharpCode.Reporting.Interfaces;
using ICSharpCode.Reporting.Items;
using Microsoft.VisualBasic.FileIO;

namespace ICSharpCode.Reporting.Addin.Views
{
	/// <summary>
	/// The rows that the preview shows for a report with data, which only the user's program has: made from the report's columns, or read from a JSON or CSV file.
	/// </summary>
	static class PreviewData
	{
		internal const int SampleRows = 30;

		// The column of an aggregate function, with or without quotes. count takes any column, the others calculate with it.
		static readonly Regex aggregated = new Regex(@"\b(?:(count)|sum|avg|average|max|maximum|min|minimum)\s*\(\s*(?:['""](?<column>[^'""]+)['""]|(?<column>[^\W\d]\w*))\s*[,)]", RegexOptions.IgnoreCase);

		static readonly Regex field = new Regex(@"\bfields\s*!\s*(\w+)", RegexOptions.IgnoreCase);
		// A field that is multiplied, divided, subtracted or raised is a number.
		static readonly Regex number = new Regex(@"\bfields\s*!\s*(\w+)\b(?:(?=\s*[-*/%^])|(?<=[-*/%^]\s*fields\s*!\s*\w+))", RegexOptions.IgnoreCase);

		/// <summary>Rows with a value of its type in each column. The column that makes the groups has a few values only.</summary>
		public static DataTable Sample(IReportModel model)
		{
			var table = Columns(model);
			var group = model.ReportSettings.GroupColumnsCollection.OfType<GroupColumn>().Select(column => column.ColumnName).FirstOrDefault();
			for (int row = 0; row < SampleRows; row++) {
				table.Rows.Add(table.Columns.Cast<DataColumn>().Select(column => SampleValue(column,
					string.Equals(column.ColumnName, group, StringComparison.OrdinalIgnoreCase) ? row % 3 + 1 : row + 1)).ToArray());
			}
			return table;
		}

		/// <summary>The rows of a file. A column of the report that the file does not have is empty and in <paramref name="missing"/>.</summary>
		/// <exception cref="InvalidDataException">The file has no rows, or a value that is not of the column's type.</exception>
		public static DataTable Load(IReportModel model, string path, Func<string, string> getString, out IReadOnlyList<string> missing)
		{
			var rows = string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase) ? ReadJson(path) : ReadCsv(path);
			if (rows == null || rows.Count == 0)
				throw new InvalidDataException(getString("SharpReport.Preview.NoRows"));
			var table = Columns(model);
			var names = new HashSet<string>(rows.SelectMany(row => row.Keys), StringComparer.OrdinalIgnoreCase);
			missing = table.Columns.Cast<DataColumn>().Select(column => column.ColumnName).Where(name => !names.Contains(name)).ToList();
			foreach (var values in rows) {
				var row = table.NewRow();
				foreach (DataColumn column in table.Columns) {
					if (!values.TryGetValue(column.ColumnName, out var text) || string.IsNullOrEmpty(text))
						continue;
					row[column] = Parse(text, column.DataType)
						?? throw new InvalidDataException(string.Format(getString("SharpReport.Preview.WrongValue"), column.ColumnName, text, column.DataType.Name));
				}
				table.Rows.Add(row);
			}
			return table;
		}

		/// <summary>An empty table with the columns that the report shows, sorts, groups and sums.</summary>
		static DataTable Columns(IReportModel model)
		{
			var table = new DataTable { Locale = CultureInfo.CurrentCulture };
			var items = model.SectionCollection.SelectMany(section => Items(section)).ToList();
			var settings = model.ReportSettings;
			var ordering = settings.GroupColumnsCollection.OfType<SortColumn>().Concat(settings.SortColumnsCollection.OfType<SortColumn>())
				.Concat(settings.GroupColumnsCollection.OfType<GroupColumn>().Select(column => column.GroupSortColumn).OfType<SortColumn>());
			var texts = items.OfType<BaseTextItem>().Select(item => string.IsNullOrEmpty(item.Expression) ? item.Text ?? "" : item.Expression).ToList();
			var aggregates = texts.SelectMany(text => aggregated.Matches(text)).Select(match => (match.Groups["column"].Value, match.Groups[1].Success ? "System.String" : "System.Decimal"))
				.Where(aggregate => settings.ParameterCollection.Find(aggregate.Value) == null).ToList();
			var expressions = items.OfType<BaseTextItem>().Where(item => !string.IsNullOrEmpty(item.Expression) || item.Text?.StartsWith('=') == true)
				.Select(item => string.IsNullOrEmpty(item.Expression) ? item.Text : item.Expression).ToList();
			var numbers = expressions.SelectMany(expression => number.Matches(expression)).Select(match => match.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
			var fields = expressions.SelectMany(expression => field.Matches(expression)).Select(match => match.Groups[1].Value)
				.Select(name => (name, numbers.Contains(name) ? "System.Decimal" : "System.String"));

			// The report's items come first, since the wizard writes their types; a column for sorting often says only String.
			foreach (var (name, type) in items.OfType<IDataItem>().Select(item => (item.ColumnName, item.DataType))
				.Concat(ordering.Cast<AbstractColumn>().Select(column => (column.ColumnName, column.DataTypeName))).Concat(aggregates).Concat(fields)) {
				if (string.IsNullOrEmpty(name))
					continue;
				var column = table.Columns[name] ?? table.Columns.Add(name, typeof(string));
				if (column.DataType == typeof(string))
					column.DataType = TypeOf(type);
			}
			return table;
		}

		static IEnumerable<IPrintableObject> Items(IReportContainer container)
			=> container.Items.SelectMany(item => item is IReportContainer inner ? Items(inner).Prepend(item) : new[] { item });

		// Only simple types can come from a file or be made up.
		static Type TypeOf(string name)
		{
			var type = string.IsNullOrEmpty(name) ? null : Type.GetType(name);
			return type != null && (type == typeof(TimeSpan) || !type.IsEnum && Type.GetTypeCode(type) > TypeCode.DBNull) ? type : typeof(string);
		}

		static object SampleValue(DataColumn column, int number)
		{
			var type = column.DataType;
			if (type == typeof(string))
				return column.ColumnName + " " + number;
			// Not in order, so that a sorted report shows it.
			int mixed = number * 7 % (SampleRows + 1);
			return type == typeof(DateTime) ? DateTime.Today.AddDays(-mixed)
				: type == typeof(TimeSpan) ? TimeSpan.FromMinutes(15 * mixed)
				: type == typeof(bool) ? number % 2 == 0
				: type == typeof(char) ? (char)('A' + number % 26)
				: Convert.ChangeType(mixed, type, CultureInfo.InvariantCulture);
		}

		// A file is written with the rules of no language or those of the user's.
		static object Parse(string text, Type type)
		{
			foreach (var culture in new[] { CultureInfo.InvariantCulture, CultureInfo.CurrentCulture }) {
				try {
					if (type == typeof(TimeSpan))
						return TimeSpan.Parse(text, culture);
					// "1,5" is no 15.
					if (type == typeof(decimal))
						return decimal.Parse(text, NumberStyles.Float, culture);
					if (type == typeof(double) || type == typeof(float))
						return Convert.ChangeType(double.Parse(text, NumberStyles.Float, culture), type, culture);
					return Convert.ChangeType(text, type, culture);
				} catch (Exception ex) when (ex is FormatException or OverflowException) {
				}
			}
			return null;
		}

		/// <summary>The first line has the names. The values are separated by commas, semicolons or tabs, whatever that line has.</summary>
		static List<Dictionary<string, string>> ReadCsv(string path)
		{
			var header = File.ReadLines(path).FirstOrDefault() ?? "";
			var separator = new[] { ",", ";", "\t" }.MaxBy(candidate => header.Split(candidate).Length);
			var rows = new List<Dictionary<string, string>>();
			using (var parser = new TextFieldParser(path) { Delimiters = new[] { separator } }) {
				var names = parser.ReadFields();
				while (!parser.EndOfData) {
					var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					foreach (var (name, value) in names.Zip(parser.ReadFields()))
						row[name] = value;
					rows.Add(row);
				}
			}
			return rows;
		}

		/// <summary>A list of objects, alone or in an object. The report calls the value of an object in a row by a path: Address.City.</summary>
		static List<Dictionary<string, string>> ReadJson(string path)
		{
			using (var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })) {
				var root = document.RootElement;
				if (root.ValueKind == JsonValueKind.Object)
					root = root.EnumerateObject().Select(property => property.Value).FirstOrDefault(value => value.ValueKind == JsonValueKind.Array);
				if (root.ValueKind != JsonValueKind.Array)
					return null;
				var rows = new List<Dictionary<string, string>>();
				foreach (var element in root.EnumerateArray().Where(element => element.ValueKind == JsonValueKind.Object)) {
					var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					Add(row, "", element);
					rows.Add(row);
				}
				return rows;
			}

			static void Add(Dictionary<string, string> row, string prefix, JsonElement element)
			{
				foreach (var property in element.EnumerateObject()) {
					if (property.Value.ValueKind == JsonValueKind.Object)
						Add(row, prefix + property.Name + ".", property.Value);
					else
						row[prefix + property.Name] = property.Value.ToString();
				}
			}
		}
	}
}

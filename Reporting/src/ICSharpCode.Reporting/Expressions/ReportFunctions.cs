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
using System.Globalization;
using System.Linq;
using ICSharpCode.Reporting.DataSource;
using ICSharpCode.Reporting.Expressions.Irony.Ast;
using Irony.Interpreter;
using Irony.Interpreter.Ast;

namespace ICSharpCode.Reporting.Expressions.Irony.Imports
{
	/// <summary>The functions of the reports of SharpDevelop 4. They are found only where a function is called, so a column may have the same name.</summary>
	static class ReportFunctions
	{
		const string current = "current";

		public static void AddTo(BindingSourceTable functions, BindingSourceTable builtIns)
		{
			Add(functions, 1, 2, ImportAggregates.Sum, "sum");
			Add(functions, 0, 2, Count, "count");
			Add(functions, 1, 2, Average, "average", "avg");
			Add(functions, 1, 2, (thread, nodes) => Numbers(thread, nodes).DefaultIfEmpty().Max(), "maximum");
			Add(functions, 1, 2, (thread, nodes) => Numbers(thread, nodes).DefaultIfEmpty().Min(), "minimum");
			AddLargestOrSmallest(functions, builtIns, "max", "maximum");
			AddLargestOrSmallest(functions, builtIns, "min", "minimum");

			Add(functions, 0, 0, (thread, nodes) => DateTime.Now, "now");
			Add(functions, 0, 0, (thread, nodes) => DateTime.Today, "today");
			Add(functions, 3, 3, DateAdd, "dateAdd");
			Add(functions, 2, 2, (thread, nodes) => Date(nodes[0].Evaluate(thread)).Subtract(Date(nodes[1].Evaluate(thread))), "dateSubtract");
			Add(functions, 1, 3, Substring, "substring");
			Add(functions, 1, Int32.MaxValue, Format, "toString");

			Add(functions, 0, 0, (thread, nodes) => thread.GetPageInfo().PageNumber, "PageNumber");
			Add(functions, 0, 0, (thread, nodes) => thread.GetPageInfo().TotalPages, "TotalPages");
			Add(functions, 0, 0, (thread, nodes) => thread.GetPageInfo().ReportName, "ReportName");
			Add(functions, 0, 0, (thread, nodes) => thread.GetPageInfo().ReportFileName, "ReportFileName");
			Add(functions, 0, 0, (thread, nodes) => thread.GetPageInfo().ReportFolder, "ReportFolder");
			Add(functions, 0, 0, (thread, nodes) => thread.GetPageInfo().ExecutionTime, "ExecutionTime");
			Add(functions, 0, 0, (thread, nodes) => UserNode.UserId, "UserId");
			Add(functions, 0, 0, (thread, nodes) => UserNode.Language, "Language");
		}


		static void Add(BindingSourceTable functions, int minimum, int maximum, SpecialForm function, params string[] names)
		{
			foreach (var name in names) {
				functions.AddSpecialForm((thread, nodes) => {
					if (nodes.Length < minimum || nodes.Length > maximum)
						throw new ArgumentException("Wrong number of Arguments in " + name);
					return function(thread, nodes);
				}, name);
			}
		}


		// max(3, 5) is the function of System.Math. With one column, or a value calculated from "current", it is that of all rows.
		static void AddLargestOrSmallest(BindingSourceTable functions, BindingSourceTable builtIns, string name, string aggregate)
		{
			var math = (ICallTarget)builtIns[name];
			var ofRows = (SpecialForm)((SpecialFormBindingInfo)functions[aggregate]).Binding.Target;
			functions.AddSpecialForm((thread, nodes) => nodes.Length == 1 || nodes.Length == 2 && UsesCurrent(nodes[1])
				? ofRows(thread, nodes) : math.Call(thread, nodes.Select(node => node.Evaluate(thread)).ToArray()), name);
		}


		static bool UsesCurrent(AstNode node)
		{
			return IsName(node, current) || node.ChildNodes.Any(UsesCurrent);
		}


		static bool IsName(AstNode node, string name)
		{
			var identifier = node as IdentifierNode;
			return identifier != null && String.Equals(identifier.Symbol, name, StringComparison.OrdinalIgnoreCase);
		}

		#region Rows

		/// <summary>The rows an aggregate function is for: those of the group, or all.</summary>
		internal static IEnumerable<object> Rows(ScriptThread thread)
		{
			object source;
			if (!thread.App.Globals.TryGetValue("DataSource", out source) || source == null) {
				// A report without data has no rows. Before its pages are complete there may still be some, so it is an error until then.
				if (thread.GetPageInfo() == null)
					throw new InvalidOperationException("The rows are not known yet.");
				return Enumerable.Empty<object>();
			}
			var rows = thread.GetDataSource();
			var grouped = ImportAggregateHelper.IsGrouped(rows);
			return grouped == null ? rows : grouped.SelectMany(group => group);
		}


		/// <summary>The column an aggregate function is for. Its name is a text, as in sum('Amount'), or stands for itself, as in sum(Amount).</summary>
		internal static string ColumnName(ScriptThread thread, AstNode node)
		{
			var identifier = node as IdentifierNode;
			if (identifier == null)
				return node.Evaluate(thread).ToString();
			var row = Rows(thread).FirstOrDefault();
			if (row == null || row.ParsePropertyPath(identifier.Symbol) != null)
				return identifier.Symbol;
			var parameter = thread.GetParametersCollection().Find(identifier.Symbol);
			if (parameter == null)
				throw NotFound(identifier.Symbol);
			return parameter.ParameterValue;
		}


		/// <summary>The value of the column in each row, or what the second argument makes of it, which calls it "current".</summary>
		static IEnumerable<object> Values(ScriptThread thread, AstNode[] nodes)
		{
			var name = ColumnName(thread, nodes[0]);
			foreach (var row in Rows(thread)) {
				var column = row.ParsePropertyPath(name);
				if (column == null)
					throw NotFound(name);
				var value = column.Evaluate(row);
				if (nodes.Length > 1) {
					object outer;
					thread.App.Globals.TryGetValue(CurrentValue, out outer);
					thread.App.Globals[CurrentValue] = new[] { value };
					try {
						value = nodes[1].Evaluate(thread);
					} finally {
						thread.App.Globals[CurrentValue] = outer;
					}
				}
				yield return value;
			}
		}


		static Exception NotFound(string name)
		{
			return new ArgumentException(String.Format(CultureInfo.CurrentCulture, "<{0}> not found", name));
		}


		internal static IEnumerable<double> Numbers(ScriptThread thread, AstNode[] nodes)
		{
			return Values(thread, nodes).Select(value => value is TimeSpan ? ((TimeSpan)value).Ticks : TypeNormalizer.EnsureType<double>(value is DBNull ? null : value));
		}


		static object Count(ScriptThread thread, AstNode[] nodes)
		{
			if (nodes.Length == 0)
				return Rows(thread).Count();
			return Values(thread, nodes).Count(value => nodes.Length == 1 || TypeNormalizer.EnsureType<bool>(value));
		}


		static object Average(ScriptThread thread, AstNode[] nodes)
		{
			return Numbers(thread, nodes).DefaultIfEmpty().Average();
		}

		#endregion

		#region Names

		// The value an aggregate function is at, in an array, or null outside of one.
		const string CurrentValue = "CurrentValue";
		const string RowOfNames = "RowOfNames";

		/// <summary>The row in which a name without Fields! is a column, or null outside of the rows.</summary>
		public static void SetRowOfNames(this ReportingExpressionEvaluator app, object row)
		{
			app.Globals[RowOfNames] = row;
		}


		/// <summary>What a name means that stands for itself: a constant, a parameter or a column of the row. Null for an unknown name.</summary>
		public static Binding BindName(BindingRequest request)
		{
			var thread = request.Thread;
			EvaluateMethod value = null;
			switch (request.Symbol.ToLowerInvariant()) {
				case "true":
					value = _ => true;
					break;
				case "false":
					value = _ => false;
					break;
				case "null":
				case "nothing":
					value = _ => null;
					break;
				default:
					var parameter = thread.GetParametersCollection().Find(request.Symbol);
					object row;
					thread.App.Globals.TryGetValue(RowOfNames, out row);
					var column = row.ParsePropertyPath(request.Symbol);
					object inRows;
					thread.App.Globals.TryGetValue(CurrentValue, out inRows);
					if (inRows != null && IsName(request.FromNode, current))
						value = other => ((object[])other.App.Globals[CurrentValue])[0];
					else if (parameter != null)
						value = _ => parameter.ParameterValue ?? String.Empty;
					else if (column != null)
						value = _ => column.Evaluate(row);
					break;
			}
			return value == null ? null : new Binding(request.Symbol, BindingTargetType.BuiltInObject) { GetValueRef = value };
		}

		#endregion

		#region Dates and texts

		static DateTime Date(object value)
		{
			var date = value == null ? DateTime.Today : TypeNormalizer.EnsureType<DateTime>(value);
			return date == DateTime.MinValue ? DateTime.Today : date;
		}


		// The period is d for days, w for weeks, m for months or y for years, with or without quotes.
		static object DateAdd(ScriptThread thread, AstNode[] nodes)
		{
			var start = Date(nodes[0].Evaluate(thread));
			var isPeriod = new[] { "d", "w", "m", "y" }.Any(name => IsName(nodes[1], name));
			var period = isPeriod ? ((IdentifierNode)nodes[1]).Symbol : Convert.ToString(nodes[1].Evaluate(thread), CultureInfo.CurrentCulture);
			var distance = TypeNormalizer.EnsureType<int>(nodes[2].Evaluate(thread));
			switch (period.ToUpperInvariant()) {
				case "D":
					return start.AddDays(distance);
				case "W":
					return start.AddDays(distance * 7);
				case "M":
					return start.AddMonths(distance);
				case "Y":
					return start.AddYears(distance);
				default:
					throw new ArgumentException("The second argument in DateAdd must be one of the following (case insensitive): d,w,m,y");
			}
		}


		static object Substring(ScriptThread thread, AstNode[] nodes)
		{
			var args = nodes.Select(node => node.Evaluate(thread)).ToArray();
			var text = Convert.ToString(args[0], CultureInfo.CurrentCulture);
			if (args.Length == 1)
				return text;
			var start = Convert.ToInt32(args[1], CultureInfo.CurrentCulture);
			return args.Length == 2 ? text.Substring(start) : text.Substring(start, Convert.ToInt32(args[2], CultureInfo.CurrentCulture));
		}


		static object Format(ScriptThread thread, AstNode[] nodes)
		{
			var args = nodes.Select(node => node.Evaluate(thread)).ToArray();
			var text = Convert.ToString(args[0], CultureInfo.CurrentCulture);
			return args.Length == 1 ? text : String.Format(CultureInfo.CurrentCulture, text, args.Skip(1).ToArray());
		}

		#endregion
	}
}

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
using System.ComponentModel;
using System.Globalization;
using ICSharpCode.Reporting.Items;

namespace ICSharpCode.Reporting.DataManager.Listhandling
{
	/// <summary>
	/// Compares two values of a column, with the rules of SharpDevelop's SortComparer: missing values are the smallest.
	/// </summary>
	class SortColumnComparer : IComparer<object>
	{
		readonly SortColumn column;

		public SortColumnComparer(SortColumn column)
		{
			this.column = column;
		}


		public int Compare(object leftValue, object rightValue)
		{
			var compare = CompareAscending(leftValue, rightValue);
			return column.SortDirection == ListSortDirection.Descending ? -Math.Sign(compare) : compare;
		}


		int CompareAscending(object leftValue, object rightValue)
		{
			bool leftMissing = leftValue == null || leftValue == DBNull.Value;
			bool rightMissing = rightValue == null || rightValue == DBNull.Value;
			if (leftMissing || rightMissing)
				return rightMissing.CompareTo(leftMissing);

			var leftText = leftValue as string;
			var rightText = rightValue as string;
			if (leftText != null && rightText != null)
				return String.Compare(leftText, rightText, !column.CaseSensitive, CultureInfo.CurrentCulture);

			var comparable = leftValue as IComparable;
			if (comparable == null)
				throw new InvalidOperationException(String.Format("The report cannot sort by the column '{0}': the type {1} has no order.", column.ColumnName, leftValue.GetType()));
			return comparable.CompareTo(rightValue);
		}
	}
}

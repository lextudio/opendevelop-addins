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
using System.Collections;
using System.Linq.Expressions;
using System.Numerics;
using Irony.Ast;
using Irony.Interpreter;
using Irony.Interpreter.Ast;
using Irony.Parsing;

namespace ICSharpCode.Reporting.Expressions.Irony.Ast
{
	/// <summary>
	/// An operator between two values. Irony calculates what it knows. The rest, such as a text compared with a text
	/// or a date after a text, is calculated as in SharpDevelop 4.
	/// </summary>
	public class OperatorNode: BinaryOperationNode
	{
		OperatorImplementation lastUsed;

		public override void Init(AstContext context, ParseTreeNode treeNode)
		{
			base.Init(context, treeNode);
			switch (OpSymbol.ToLowerInvariant()) {
				case "=":
				case "is":
					Op = ExpressionType.Equal;
					break;
				case "<>":
					Op = ExpressionType.NotEqual;
					break;
				case "and":
					Op = ExpressionType.AndAlso;
					break;
				case "or":
					Op = ExpressionType.OrElse;
					break;
				case "%":
					Op = ExpressionType.Modulo;
					break;
				case "^":
					Op = ExpressionType.Power;
					break;
				default:
					return;
			}
			AsString = Op + "(operator)";
		}


		protected override object DoEvaluate(ScriptThread thread)
		{
			if (Op == ExpressionType.AndAlso || Op == ExpressionType.OrElse)
				return base.DoEvaluate(thread);
			thread.CurrentNode = this;
			var left = Left.Evaluate(thread);
			var right = Right.Evaluate(thread);
			var result = IsKnown(thread.Runtime, left, right) ? thread.Runtime.ExecuteBinaryOperator(Op, left, right, ref lastUsed)
				: Calculate(Op, left is DBNull ? null : left, right is DBNull ? null : right);
			thread.CurrentNode = Parent;
			return result;
		}


		bool IsKnown(LanguageRuntime runtime, object left, object right)
		{
			if (left == null || right == null)
				return false;
			// Irony divides whole numbers without their remainder; 5 / 2 is 2.5.
			if (Op == ExpressionType.Divide && IsWhole(left) && IsWhole(right))
				return false;
			// Irony says that it can add a text and a double, and fails.
			if (Op == ExpressionType.AddChecked && left is string != right is string)
				return false;
			return runtime.OperatorImplementations.ContainsKey(new OperatorDispatchKey(Op, left.GetType(), right.GetType()));
		}


		static bool IsWhole(object value)
		{
			var type = Type.GetTypeCode(value.GetType());
			return type >= TypeCode.SByte && type <= TypeCode.UInt64 || value is BigInteger;
		}


		static object Calculate(ExpressionType op, object left, object right)
		{
			switch (op) {
				case ExpressionType.AddChecked:
					return Add(left, right);
				case ExpressionType.SubtractChecked:
					if (left is DateTime && right is DateTime)
						return (DateTime)left - (DateTime)right;
					return Number(left) - Number(right);
				case ExpressionType.MultiplyChecked:
					return Number(left) * Number(right);
				case ExpressionType.Divide:
					return (left is BigInteger ? (double)(BigInteger)left : Number(left)) / (right is BigInteger ? (double)(BigInteger)right : Number(right));
				case ExpressionType.Modulo:
					return Number(left) % Number(right);
				case ExpressionType.Power:
					return Math.Pow(Number(left), Number(right));
				case ExpressionType.And:
					return TypeNormalizer.EnsureType<bool>(left) && TypeNormalizer.EnsureType<bool>(right);
				case ExpressionType.Or:
					return TypeNormalizer.EnsureType<bool>(left) || TypeNormalizer.EnsureType<bool>(right);
				case ExpressionType.Equal:
					return AreEqual(left, right);
				case ExpressionType.NotEqual:
					return !AreEqual(left, right);
				case ExpressionType.LessThan:
					return left != null && right != null && Compare(left, right) < 0;
				case ExpressionType.LessThanOrEqual:
					return left != null && right != null && Compare(left, right) <= 0;
				case ExpressionType.GreaterThan:
					return left != null && right != null && Compare(left, right) > 0;
				case ExpressionType.GreaterThanOrEqual:
					return left != null && right != null && Compare(left, right) >= 0;
				default:
					throw new InvalidOperationException(op + " is not a valid operator");
			}
		}


		static double Number(object value)
		{
			return TypeNormalizer.EnsureType<double>(value);
		}


		static object Add(object left, object right)
		{
			if (left == null)
				return right;
			if (right == null)
				return left;
			if (left is string || right is string)
				return left.ToString() + right;
			if (left is DateTime && right is TimeSpan)
				return (DateTime)left + (TimeSpan)right;
			if (left is DateTime)
				return ((DateTime)left).AddDays(Number(right));
			return Number(left) + Number(right);
		}


		static bool AreEqual(object left, object right)
		{
			return left == null || right == null ? left == right : Compare(left, right) == 0;
		}


		// Texts are compared without the case of their letters. A text and another value are compared as the type of the other value, if it can be one.
		static int Compare(object left, object right)
		{
			if (left.GetType() != right.GetType()) {
				if (left is string)
					Normalize(ref left, ref right);
				else
					Normalize(ref right, ref left);
			}
			if (left is string || right is string)
				return StringComparer.CurrentCultureIgnoreCase.Compare(left.ToString(), right.ToString());
			return Comparer.Default.Compare(left, right);
		}


		static void Normalize(ref object convert, ref object other)
		{
			var converted = TypeNormalizer.EnsureType(convert, other.GetType());
			if (converted is string)
				other = other.ToString();
			convert = converted;
		}
	}
}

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
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using ICSharpCode.Reporting.Expressions.Irony.Imports;
using Irony.Interpreter;
using Irony.Interpreter.Ast;
using Irony.Parsing;

namespace ICSharpCode.Reporting.Expressions.Irony
{
	/// <summary>
	/// Description of ReportingLanguageRuntime.
	/// </summary>
	public class ReportingLanguageRuntime:LanguageRuntime
	{
		public ReportingLanguageRuntime(LanguageData language):base(language)
		{
		}
		
		public override void Init()
		{
			base.Init();
			//add built-in methods, special form IIF, import Math and Environment methods
//			BuiltIns.AddMethod(BuiltInPrintMethod, "print");
//			BuiltIns.AddMethod(BuiltInFormatMethod, "format");	
			BuiltIns.AddSpecialForm(SpecialFormsLibrary.Iif, "iif", 3, 3);
			BuiltIns.ImportStaticMembers(typeof(System.Math));
			BuiltIns.ImportStaticMembers(typeof(Environment));
			BuiltIns.ImportStaticMembers(typeof(System.DateTime));
			functions = new BindingSourceTable(Language.Grammar.CaseSensitive);
			ReportFunctions.AddTo(functions, BuiltIns);
		}

		#region Names of SharpDevelop 4

		BindingSourceTable functions;

		public override Binding BindSymbolForRead(BindingRequest request)
		{
			var isCalled = request.FromNode.UseType == NodeUseType.CallTarget;
			if (isCalled && functions.ContainsKey(request.Symbol))
				return functions.Bind(request);
			var known = base.BindSymbolForRead(request);
			// A function that is not called has no value, so the name can be that of a parameter or a column.
			if (isCalled || known != null && !(known.TargetInfo is ICallTarget) && !(known.TargetInfo is SpecialFormBindingInfo))
				return known;
			return ReportFunctions.BindName(request) ?? known;
		}

		#endregion
		
		#region Decimal

		// Irony does not calculate with decimal numbers, which most columns with prices have.
		static readonly Type[] numbers = {
			typeof(sbyte), typeof(byte), typeof(short), typeof(ushort), typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double)
		};


		// The shortest text of a double keeps the 0.1 of an expression exact.
		static object ToDecimal(object value)
		{
			return value is double || value is float
				? Decimal.Parse(((IFormattable)value).ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture)
				: Convert.ToDecimal(value);
		}


		public override void InitTypeConverters()
		{
			base.InitTypeConverters();
			foreach (var number in numbers) {
				AddConverter(number, typeof(decimal), ToDecimal);
			}
			AddConverter(typeof(decimal), typeof(string), value => value.ToString());
		}


		public override void InitBinaryOperatorImplementationsForMatchedTypes()
		{
			base.InitBinaryOperatorImplementationsForMatchedTypes();
			AddBinary(ExpressionType.AddChecked, typeof(decimal), (x, y) => (decimal)x + (decimal)y);
			AddBinary(ExpressionType.SubtractChecked, typeof(decimal), (x, y) => (decimal)x - (decimal)y);
			AddBinary(ExpressionType.MultiplyChecked, typeof(decimal), (x, y) => (decimal)x * (decimal)y);
			AddBinary(ExpressionType.Divide, typeof(decimal), (x, y) => (decimal)x / (decimal)y);
			AddBinary(ExpressionType.LessThan, typeof(decimal), (x, y) => (decimal)x < (decimal)y);
			AddBinary(ExpressionType.LessThanOrEqual, typeof(decimal), (x, y) => (decimal)x <= (decimal)y);
			AddBinary(ExpressionType.GreaterThan, typeof(decimal), (x, y) => (decimal)x > (decimal)y);
			AddBinary(ExpressionType.GreaterThanOrEqual, typeof(decimal), (x, y) => (decimal)x >= (decimal)y);
			AddBinary(ExpressionType.Equal, typeof(decimal), (x, y) => (decimal)x == (decimal)y);
			AddBinary(ExpressionType.NotEqual, typeof(decimal), (x, y) => (decimal)x != (decimal)y);
		}


		protected override Type GetCommonTypeForOperator(ExpressionType op, Type argType1, Type argType2)
		{
			if (argType1 == typeof(decimal) && numbers.Contains(argType2) || argType2 == typeof(decimal) && numbers.Contains(argType1)) {
				return typeof(decimal);
			}
			if (op == ExpressionType.AddChecked && (argType1 == typeof(decimal) && argType2 == typeof(string) || argType1 == typeof(string) && argType2 == typeof(decimal))) {
				return typeof(string);
			}
			return base.GetCommonTypeForOperator(op, argType1, argType2);
		}

		#endregion

		/*
		private object BuiltInPrintMethod(ScriptThread thread, object[] args) {
			string text = string.Empty;
			switch(args.Length) {
				case 1:
					text = string.Empty + args[0]; //compact and safe conversion ToString()
					break;
				case 0:
					break;
				default:
					text = string.Join(" ", args);
					break;
			}
			thread.App.WriteLine(text);
			return null;
		}
		*/
		
		/*
		private object BuiltInFormatMethod(ScriptThread thread, object[] args) {
			if (args == null || args.Length == 0) return null;
			var template = args[0] as string;
			if (template == null)
				this.ThrowScriptError("Format template must be a string.");
			if (args.Length == 1) return template;
			//create formatting args array
			var formatArgs = args.Skip(1).ToArray();
			var text = string.Format(template, formatArgs);
			return text;
			
		}
		*/
	}
}

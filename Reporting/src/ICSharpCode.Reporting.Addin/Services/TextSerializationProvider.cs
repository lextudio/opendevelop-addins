using System;
using System.CodeDom;
using System.ComponentModel.Design.Serialization;

namespace ICSharpCode.Reporting.Addin.Services
{
	/// <summary>
	/// Keeps every text of an item in the undo engine's record itself. By default a text of more than 200 characters is a resource there, which
	/// needs the BinaryFormatter that .NET removed, so an item with one could not be changed or deleted.
	/// </summary>
	sealed class TextSerializationProvider : CodeDomSerializer, IDesignerSerializationProvider
	{
		/// <summary>A manager takes the same provider only once, also when the report is loaded again.</summary>
		public static readonly TextSerializationProvider Instance = new TextSerializationProvider();

		TextSerializationProvider()
		{
		}

		object IDesignerSerializationProvider.GetSerializer(IDesignerSerializationManager manager, object currentSerializer, Type objectType, Type serializerType)
		{
			return objectType == typeof(string) && serializerType == typeof(CodeDomSerializer) ? this : null;
		}

		public override object Serialize(IDesignerSerializationManager manager, object value)
		{
			return new CodePrimitiveExpression(value);
		}
	}
}

namespace ICSharpCode.Reporting.Addin.XML
{
	/// <summary>
	/// Part of a report that keeps what the designer does not know from its file, so that saving does not remove it. SharpDevelop 4, for
	/// example, wrote properties and items that this designer does not have.
	/// </summary>
	interface IKeepsUnknownElements
	{
		/// <summary>
		/// XML, set by <see cref="ReportDefinitionParser"/> and written back by <see cref="MycroWriter"/>. Items of an unknown type are in an
		/// element with the name of their list. Null when there is nothing.
		/// Undo keeps the properties of an item, but a string of more than 200 characters would be a resource for it, which needs the
		/// BinaryFormatter that .NET removed. So the text is in parts.
		/// </summary>
		string[] UnknownElements {get;set;}
	}
}

using System;
using System.IO;
using ICSharpCode.Data.Core.DatabaseObjects;
using ICSharpCode.Data.Core.Interfaces;

namespace ICSharpCode.Data.Core.DatabaseDrivers.SQLite
{
	/// <summary>A SQLite database file; its name is the file's path, typed (or pasted) into the wizard's data source box.</summary>
	public class SQLiteDatasource : Datasource
	{
		public SQLiteDatasource(IDatabaseDriver databaseDriver)
			: base(databaseDriver)
		{
		}

		public override string ProviderName => "Microsoft.Data.Sqlite";

		/// <summary>The file this data source opens: its name with a leading ~ expanded and made absolute.</summary>
		public string FilePath {
			get {
				string name = (Name ?? string.Empty).Trim().Trim('"');
				if (name.StartsWith("~/", StringComparison.Ordinal) || name == "~")
					name = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name.Length > 1 ? name.Substring(2) : string.Empty);
				return name.Length == 0 ? name : Path.GetFullPath(name);
			}
		}

		protected override bool HandlePopulateDatabasesException(Exception exception)
		{
			throw exception;
		}
	}
}

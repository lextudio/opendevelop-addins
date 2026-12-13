using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using ICSharpCode.Data.Core.DatabaseObjects;
using ICSharpCode.Data.Core.Interfaces;
using Microsoft.Data.Sqlite;

namespace ICSharpCode.Data.Core.DatabaseDrivers.SQLite
{
	/// <summary>
	/// Browses a SQLite database file: its attached databases (main, and any ATTACHed), their tables and views with
	/// columns, primary keys and foreign keys. SQLite has no stored procedures. The file must exist; it is opened
	/// read-only, so browsing never creates or changes a file.
	/// </summary>
	public class SQLiteDatabaseDriver : DatabaseDriver<SQLiteDatasource>
	{
		static SQLiteDatabaseDriver()
		{
			// An add-in has no deps.json, so the runtime cannot find e_sqlite3 by itself: look beside this assembly, in
			// native/<rid>/ (the distribution package) or runtimes/<rid>/native/ (a development build).
			NativeLibrary.SetDllImportResolver(typeof(SQLitePCL.SQLite3Provider_e_sqlite3).Assembly, ResolveNative);
			SQLitePCL.Batteries_V2.Init();
		}

		static IntPtr ResolveNative(string name, Assembly assembly, DllImportSearchPath? searchPath)
		{
			if (name != "e_sqlite3")
				return IntPtr.Zero;
			string file = OperatingSystem.IsWindows() ? "e_sqlite3.dll" : OperatingSystem.IsMacOS() ? "libe_sqlite3.dylib" : "libe_sqlite3.so";
			string rid = (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : "linux-")
				+ RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
			string folder = Path.GetDirectoryName(typeof(SQLiteDatabaseDriver).Assembly.Location) ?? string.Empty;
			foreach (string candidate in new[] { Path.Combine(folder, "native", rid, file), Path.Combine(folder, "runtimes", rid, "native", file) }) {
				if (File.Exists(candidate))
					return NativeLibrary.Load(candidate);
			}
			return IntPtr.Zero;
		}

		public SQLiteDatabaseDriver()
		{
			Datasources = new DatabaseObjectsCollection<SQLiteDatasource>(null);
		}

		public override string Name => "SQLite";

		public override string ProviderName => "Microsoft.Data.Sqlite";

		public override string ODBCProviderName => "SQLite3 ODBC Driver";

		/// <summary>There is no server to discover: a data source is a file the user names.</summary>
		public override void PopulateDatasources()
		{
		}

		/// <summary>Opens <paramref name="datasource"/>'s file read-only. Throws when it does not exist or is not a SQLite database.</summary>
		public static SqliteConnection Open(IDatasource datasource)
		{
			string path = datasource is SQLiteDatasource sqlite ? sqlite.FilePath : datasource?.Name;
			if (string.IsNullOrEmpty(path))
				throw new ArgumentException("Type the path of a SQLite database file as the data source.");
			if (!File.Exists(path))
				throw new FileNotFoundException("The SQLite database file " + path + " does not exist.", path);
			var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
			var connection = new SqliteConnection(builder.ToString());
			try {
				connection.Open();
				// Opening is lazy about the header: read the schema now so a file that is not a database fails here.
				using var probe = connection.CreateCommand();
				probe.CommandText = "SELECT count(*) FROM sqlite_master";
				probe.ExecuteScalar();
				return connection;
			} catch {
				connection.Dispose();
				throw;
			}
		}

		public override void PopulateDatabases(IDatasource datasource)
		{
			var databases = new DatabaseObjectsCollection<IDatabase>(datasource);
			using (var connection = Open(datasource)) {
				foreach (var row in Query(connection, "PRAGMA database_list")) {
					string name = (string)row["name"];
					if (name != "temp")
						databases.Add(new Database(datasource) { Name = name });
				}
			}
			datasource.ProviderManifestToken = "SQLite";
			datasource.Databases = databases;
		}

		public override DatabaseObjectsCollection<ITable> LoadTables(IDatabase database)
		{
			var tables = new DatabaseObjectsCollection<ITable>(database);
			using var connection = Open(database.Datasource);
			foreach (string name in SchemaObjects(connection, database.Name, "table")) {
				var table = new Table { SchemaName = database.Name, TableName = name };
				LoadColumns(connection, database.Name, table);
				var constraints = LoadForeignKeys(connection, database.Name, name);
				foreach (var constraint in constraints)
					database.Constraints.Add(constraint);
				table.Constraints = constraints.Cast<IConstraint>().ToDatabaseObjectsCollection(table);
				tables.Add(table);
			}
			return tables;
		}

		public override DatabaseObjectsCollection<IView> LoadViews(IDatabase database)
		{
			var views = new DatabaseObjectsCollection<IView>(database);
			using var connection = Open(database.Datasource);
			foreach (string name in SchemaObjects(connection, database.Name, "view")) {
				var view = new View { SchemaName = database.Name, TableName = name };
				using (var command = connection.CreateCommand()) {
					command.CommandText = "SELECT sql FROM " + Quote(database.Name) + ".sqlite_master WHERE type = 'view' AND name = $name";
					command.Parameters.AddWithValue("$name", name);
					view.Query = command.ExecuteScalar() as string;
				}
				LoadColumns(connection, database.Name, view);
				views.Add(view);
			}
			return views;
		}

		/// <summary>SQLite has no stored procedures.</summary>
		public override DatabaseObjectsCollection<IProcedure> LoadProcedures(IDatabase database)
		{
			return new DatabaseObjectsCollection<IProcedure>(database);
		}

		static IEnumerable<string> SchemaObjects(SqliteConnection connection, string schema, string type)
		{
			using var command = connection.CreateCommand();
			command.CommandText = "SELECT name FROM " + Quote(schema) + ".sqlite_master WHERE type = $type AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\' ORDER BY name";
			command.Parameters.AddWithValue("$type", type);
			var names = new List<string>();
			using (var reader = command.ExecuteReader()) {
				while (reader.Read())
					names.Add(reader.GetString(0));
			}
			return names;
		}

		static void LoadColumns(SqliteConnection connection, string schema, Table table)
		{
			var rows = Query(connection, "PRAGMA " + Quote(schema) + ".table_info(" + Quote(table.TableName) + ")");
			// A single INTEGER PRIMARY KEY column is the rowid: SQLite assigns it, as an identity column would be.
			var keys = rows.Where(r => Convert.ToInt32(r["pk"]) > 0).ToList();
			foreach (var row in rows) {
				string declared = row["type"] as string ?? string.Empty;
				bool isKey = Convert.ToInt32(row["pk"]) > 0;
				var (type, length, precision, scale) = ParseType(declared);
				table.Items.Add(new Column(table) {
					ColumnId = Convert.ToInt32(row["cid"]) + 1,
					Name = (string)row["name"],
					DataType = declared.Length == 0 ? "BLOB" : declared,
					SystemType = type,
					Length = length,
					Precision = precision,
					Scale = scale,
					IsNullable = !isKey && Convert.ToInt32(row["notnull"]) == 0,
					IsPrimaryKey = isKey,
					IsIdentity = isKey && keys.Count == 1 && string.Equals(type, "INTEGER", StringComparison.OrdinalIgnoreCase),
				});
			}
		}

		static List<Constraint> LoadForeignKeys(SqliteConnection connection, string schema, string table)
		{
			var constraints = new List<Constraint>();
			foreach (var group in Query(connection, "PRAGMA " + Quote(schema) + ".foreign_key_list(" + Quote(table) + ")")
				.GroupBy(r => Convert.ToInt32(r["id"]))) {
				var constraint = new Constraint {
					Name = "FK_" + table + "_" + group.Key,
					FKTableName = table,
					PKTableName = (string)group.First()["table"],
				};
				foreach (var row in group.OrderBy(r => Convert.ToInt32(r["seq"]))) {
					constraint.FKColumnNames.Add((string)row["from"]);
					// A reference without columns points at the parent's primary key, which PRAGMA reports as null.
					constraint.PKColumnNames.Add(row["to"] as string ?? string.Empty);
				}
				constraints.Add(constraint);
			}
			return constraints;
		}

		/// <summary>The base type and size of a declared type such as VARCHAR(20) or DECIMAL(10,2).</summary>
		internal static (string Type, int Length, int Precision, int Scale) ParseType(string declared)
		{
			declared = (declared ?? string.Empty).Trim();
			int open = declared.IndexOf('(');
			if (open < 0 || !declared.EndsWith(")", StringComparison.Ordinal))
				return (declared.Length == 0 ? "BLOB" : declared, 0, 0, 0);
			string type = declared.Substring(0, open).Trim();
			string[] parts = declared.Substring(open + 1, declared.Length - open - 2).Split(',');
			int.TryParse(parts[0].Trim(), out int first);
			int second = 0;
			if (parts.Length > 1)
				int.TryParse(parts[1].Trim(), out second);
			return parts.Length > 1 ? (type, 0, first, second) : (type, first, 0, 0);
		}

		static List<Dictionary<string, object>> Query(SqliteConnection connection, string sql)
		{
			using var command = connection.CreateCommand();
			command.CommandText = sql;
			var rows = new List<Dictionary<string, object>>();
			using var reader = command.ExecuteReader();
			while (reader.Read()) {
				var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
				for (int i = 0; i < reader.FieldCount; i++)
					row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
				rows.Add(row);
			}
			return rows;
		}

		static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
	}
}

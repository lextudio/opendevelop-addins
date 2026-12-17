using System.Linq;
using System.Text.Json;
using ICSharpCode.Data.Core.DatabaseObjects;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace ICSharpCode.Data.Addin
{
	/// <summary>The od.data.* DevFlow actions the add-in's integration tests drive.</summary>
	public static class DataDevFlowActions
	{
		[DevFlowAction("od.data.browse", Description = "Connect to a data source through the named Data driver (as the connection wizard and Database Explorer do) and list its databases, tables, views and columns")]
		public static string Browse(string driverName, string datasourceName)
		{
			var driver = DatabaseDriver.DatabaseDrivers.FirstOrDefault(d => d.Name == driverName);
			if (driver == null)
				return JsonSerializer.Serialize(new { success = false, error = "No driver " + driverName, drivers = DatabaseDriver.DatabaseDrivers.Select(d => d.Name) });
			try {
				var datasource = driver.CreateNewIDatasource(datasourceName);
				driver.PopulateDatabases(datasource);
				// What expanding a database in the Database Explorer runs.
				var databases = datasource.Databases.Where(db => db.LoadDatabase()).Select(db => new {
					name = db.Name,
					tables = db.Tables.Select(t => new { name = t.TableName, columns = t.Items.Select(c => c.Name), keys = t.Items.Where(c => c.IsPrimaryKey).Select(c => c.Name), constraints = t.Constraints.Select(c => c.PKTableName) }),
					views = db.Views.Select(v => v.TableName),
				}).ToList();
				return JsonSerializer.Serialize(new { success = true, databases });
			} catch (System.Exception ex) {
				return JsonSerializer.Serialize(new { success = false, error = ex.ToString() });
			}
		}
	}
}

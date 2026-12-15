using System.Data;
using System.Text.Json;

namespace SoftwareWorker.BYO.SDK.Services
{
    public static class ExportService
    {
        private const string DefaultFileName = "export.json";

        /// <summary>
        /// Writes the tables to a JSON file in the current directory. <paramref name="fileName"/> is used as given,
        /// extension included: no extension is added, so pass "customers.json" to get a .json file.
        /// Without a name, the file is "export.json". The timestamp goes before the extension.
        /// </summary>
        public static Task<string?> ExportFile(IReadOnlyList<DataTable> dataTables, string fileName, bool includeTimestamp = true)
        {
            if (dataTables.Count == 0)
            {
                throw new InvalidOperationException("No DataTables were added to ExportSource. Add at least one DataTable before using --export.");
            }

            var filePath = Path.Combine(Directory.GetCurrentDirectory(), string.IsNullOrWhiteSpace(fileName) ? DefaultFileName : fileName);
            if (includeTimestamp)
            {
                filePath = GetTimestampedFilePath(filePath);
            }

            ExportAsJsonFile(dataTables, filePath);

            return Task.FromResult<string?>(filePath);
        }
        private static void ExportAsJsonFile(IReadOnlyList<DataTable> dataTables, string filePath)
        {
            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };

            var tableRows = new List<List<Dictionary<string, object?>>>(dataTables.Count);
            var totalRows = dataTables.Sum(table => table.Rows.Count);
            UserInterfaceService.ExecuteWithProgress(ctx =>
                {
                    var task = ctx.AddTask("Exporting JSON rows", maxValue: totalRows);
                    foreach (var dataTable in dataTables)
                    {
                        var rows = new List<Dictionary<string, object?>>(dataTable.Rows.Count);
                        foreach (DataRow row in dataTable.Rows)
                        {
                            var rowData = new Dictionary<string, object?>();
                            foreach (DataColumn column in dataTable.Columns)
                            {
                                var value = row[column];
                                rowData[column.ColumnName] = value == DBNull.Value ? null : value;
                            }

                            rows.Add(rowData);
                            task.Increment(1);
                        }

                        tableRows.Add(rows);
                    }
                });

            var exportData = new
            {
                Tables = dataTables.Select((table, index) => new
                {
                    DatabaseName = string.IsNullOrWhiteSpace(table.Namespace) ? null : table.Namespace,
                    TableName = string.IsNullOrWhiteSpace(table.TableName) ? GetTableDisplayName(table, index + 1) : table.TableName,
                    SchemaName = table.ExtendedProperties.ContainsKey("SchemaName")
                        ? table.ExtendedProperties["SchemaName"]?.ToString()
                        : null,
                    Columns = table.Columns.Cast<DataColumn>().Select(col => new
                    {
                        ColumnName = col.ColumnName,
                        DataType = col.DataType.FullName
                    }).ToArray(),
                    Data = tableRows[index].ToArray()
                }).ToArray()
            };

            var json = JsonSerializer.Serialize(exportData, jsonOptions);
            File.WriteAllText(filePath, json);

            UserInterfaceService.ShowMarkup($"[green]Exported to:[/] [bold]{filePath}[/]");
        }
        private static string GetTableDisplayName(DataTable dataTable, int index)
        {
            return string.IsNullOrWhiteSpace(dataTable.TableName) ? $"Table{index}" : dataTable.TableName;
        }

        private static string GetTimestampedFilePath(string filePath)
        {
            var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            var fileName = $"{Path.GetFileNameWithoutExtension(filePath)}_{timestamp}{Path.GetExtension(filePath)}";
            return Path.Combine(Path.GetDirectoryName(filePath)!, fileName);
        }
    }
}
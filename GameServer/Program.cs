using System.Text.Json;
using Maze.Server;

Console.OutputEncoding = System.Text.Encoding.UTF8;

var path = Path.Combine(AppContext.BaseDirectory, "dbsettings.json");
var settings = File.Exists(path)
    ? JsonSerializer.Deserialize<DbSettings>(File.ReadAllText(path))
    : new DbSettings();

var database = new Database(settings);
await database.InitAsync();
await new GameHost(database).RunAsync();

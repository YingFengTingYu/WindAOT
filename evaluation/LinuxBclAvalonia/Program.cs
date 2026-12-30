using AdvancedToDoList;
using AdvancedToDoList.Desktop.Services;
using AdvancedToDoList.Helper;
using AdvancedToDoList.Models;
using AdvancedToDoList.Services;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
static void Require(bool test, string name)
{
    if (!test) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
var services = new ServiceCollection();
services.AddSingleton<IDatabaseService,DesktopDbService>();
services.AddSingleton<ISettingsStorageService,DefaultSettingsStorageService>();
App.Services = services.BuildServiceProvider();
var storage = App.Services.GetRequiredService<ISettingsStorageService>();
const string title = "Todo QA";
const string categoryName = "Category QA";
string mode = args.Length == 1 ? args[0] : "write";
if (mode == "write")
{
    var cat = new Category { Name=categoryName,Description="Original SQLite model",Color="#FF0000FF" };
    Require(await cat.SaveAsync(), "category save");
    var todo = new ToDoItem { Title=title,Description="native regression",CategoryId=cat.Id,DueDate=new DateTime(2030,1,2),CreatedDate=new DateTime(2029,1,2),Priority=1 };
    Require(await todo.SaveAsync(), "todo save");
    Require((await DatabaseHelper.GetToDoItemsAsync()).Any(x=>x.Title==title&&x.Category?.Name==categoryName), "todo read category join");
    todo.Progress=100;
    todo.CompletedDate=new DateTime(2030,1,3);
    Require(await todo.SaveAsync(), "todo update");
    Require(!(await DatabaseHelper.GetToDoItemsAsync()).Any(x=>x.Title==title), "completed filter");
    Require((await DatabaseHelper.GetToDoItemsAsync(true)).Any(x=>x.Title==title&&x.Progress==100), "read completed");
    await storage.WriteAsync("{\"theme\":\"QA\"}");
    Require(await storage.ReadAsync()=="{\"theme\":\"QA\"}", "settings write/read");
}
else if(mode=="read")
{
    var todo=(await DatabaseHelper.GetToDoItemsAsync(true)).Single(x=>x.Title==title);
    Require(todo.Progress==100&&todo.Category?.Name==categoryName,"restart read SQLite");
    Require(await storage.ReadAsync()=="{\"theme\":\"QA\"}", "restart read settings");
    using var stream = new MemoryStream();
    await DatabaseHelper.ExportToJsonAsync(stream);
    var json=System.Text.Encoding.UTF8.GetString(stream.ToArray());
    Require(json.Contains(title)&&json.Contains(categoryName),"original source-generated JSON export");
    Require(await todo.DeleteAsync(),"todo delete");
    var cat=(await DatabaseHelper.GetCategoriesAsync()).Single(x=>x.Name==categoryName);
    Require(await cat.DeleteAsync(),"category delete");
    Require(!(await DatabaseHelper.GetToDoItemsAsync(true)).Any(x=>x.Title==title),"delete readback");
}
else throw new ArgumentException(mode);

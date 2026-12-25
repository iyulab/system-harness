#:project ../src/SystemHarness.Mcp/SystemHarness.Mcp.csproj
#:package Microsoft.ML.Tokenizers@3.0.0
#:package Microsoft.ML.Tokenizers.Data.O200kBase@3.0.0
#:package Microsoft.Bcl.Memory@11.0.1
#:property TargetFramework=net10.0-windows10.0.19041.0
#:property PublishAot=false

// How many tokens the tool definitions cost a model: every command as its own MCP tool, against the three dispatch tools.
// Run from the repository root: dotnet run scripts/measure-tool-tokens.cs
// It counts the JSON of each definition (name, description, input schema) as tools/list sends it, with the o200k_base
// tokenizer. Another model's tokenizer gives another number; the ratio is what carries over.

using System.Reflection;
using System.Text.Json;
using Microsoft.ML.Tokenizers;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SystemHarness.Mcp.Tools;

var tokenizer = TiktokenTokenizer.CreateForEncoding("o200k_base");
var methods = typeof(DispatchTools).Assembly.GetTypes()
    .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
    .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() is not null)
    .ToLookup(m => m.DeclaringType == typeof(DispatchTools));

Report("one tool per command", methods[false]);
Report("help / do / get", methods[true]);

void Report(string label, IEnumerable<MethodInfo> tools)
{
    var definitions = tools.Select(Definition).ToList();
    Console.WriteLine($"{label}: {definitions.Count} tools, {definitions.Sum(d => tokenizer.CountTokens(d)):N0} tokens");
}

static string Definition(MethodInfo method)
{
    var tool = method.IsStatic
        ? McpServerTool.Create(method, (object?)null)
        : McpServerTool.Create(method, _ => throw new NotSupportedException("definitions only"));
    var definition = tool.ProtocolTool;
    return JsonSerializer.Serialize(
        new Tool { Name = definition.Name, Description = definition.Description, InputSchema = definition.InputSchema },
        McpJsonUtilities.DefaultOptions);
}

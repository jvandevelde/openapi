using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;

// dotnet validate-jsonschema-net.dll cases.json results.json
//
// Reads the payload cases ([{id, schema, payloads}], written by test/payloads.mjs) and writes, per case id, whether
// each payload is valid, or "error: ..." when the schema doesn't load. Draft 2020-12, formats as annotations (the
// 2020-12 default), as the other validators run.

var cases = JsonNode.Parse(File.ReadAllText(args[0])).AsArray();
var results = new JsonObject();
// Each case schema declares "$schema": draft 2020-12.
var options = new EvaluationOptions { OutputFormat = OutputFormat.Flag };
foreach (var item in cases)
{
    var id = item["id"].GetValue<string>();
    try
    {
        var schema = JsonSchema.FromText(item["schema"].ToJsonString());
        var verdicts = new JsonArray();
        foreach (var payload in item["payloads"].AsArray())
        {
            using var instance = JsonDocument.Parse(payload?.ToJsonString() ?? "null");
            verdicts.Add(schema.Evaluate(instance.RootElement, options).IsValid);
        }
        results[id] = verdicts;
    }
    catch (Exception error)
    {
        results[id] = $"error: {error.Message}";
    }
}
File.WriteAllText(args[1], results.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

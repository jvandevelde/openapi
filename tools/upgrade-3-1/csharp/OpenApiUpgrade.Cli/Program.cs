using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenApiUpgrade;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

// openapi-upgrade [-o out.json] [--report report.json] [--quiet] <input.json|input.yaml|->
// openapi-upgrade --version
//
// Reads a 3.0 document as JSON or YAML, writes the 3.1 document as JSON. Notes go to stderr, and together with
// how often each rule fired, to --report as {rules, notes}. A document that is not 3.0.x is written back
// unchanged, with a note on stderr.

string input = null, output = null, report = null;
var quiet = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-o": case "--output": output = args[++i]; break;
        case "--report": report = args[++i]; break;
        case "-q": case "--quiet": quiet = true; break;
        case "-h": case "--help": Usage(); return 0;
        case "--version":
            // <Version> in the project file.
            Console.WriteLine(Assembly.GetEntryAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>().InformationalVersion);
            return 0;
        default:
            if (input != null) { Usage(); return 2; }
            input = args[i];
            break;
    }
}
if (input == null) { Usage(); return 2; }

var text = input == "-" ? Console.In.ReadToEnd() : File.ReadAllText(input);
// YAML is a superset of JSON for everything an OpenAPI document contains, so stdin goes through YAML.
var document = input.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? JsonNode.Parse(text) : Yaml.ToJson(text);

var notes = new List<UpgradeNote>();
// Seeded, so the report lists the rules that never fired too: those are the ones a house format can drop.
var rules = new Dictionary<string, int>();
foreach (var rule in UpgradeRule.All) rules[rule] = 0;
var upgraded = OpenApi31Upgrader.Upgrade(document, notes, rules);
if (ReferenceEquals(upgraded, document) && !quiet)
{
    Console.Error.WriteLine($"not an OpenAPI 3.0.x document (openapi: {document?["openapi"]?.ToJsonString() ?? "missing"}); written unchanged");
}

var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
var json = upgraded?.ToJsonString(options) ?? "null";
if (output == null) Console.Out.WriteLine(json);
else File.WriteAllText(output, json);

if (report != null)
{
    var rows = new JsonArray();
    foreach (var note in notes) rows.Add(new JsonObject { ["path"] = note.Path, ["kind"] = note.Kind, ["message"] = note.Message });
    var counts = new JsonObject();
    foreach (var rule in UpgradeRule.All) counts[rule] = rules[rule];
    File.WriteAllText(report, new JsonObject { ["rules"] = counts, ["notes"] = rows }.ToJsonString(options));
}
if (!quiet)
{
    foreach (var note in notes) Console.Error.WriteLine(note);
    var fired = UpgradeRule.All.Where(rule => rules[rule] > 0).Select(rule => $"{rule} {rules[rule]}").ToList();
    Console.Error.WriteLine($"rules fired: {(fired.Count == 0 ? "none" : string.Join(", ", fired))}");
}
return 0;

static void Usage() =>
    Console.Error.WriteLine("usage: openapi-upgrade [-o out.json] [--report report.json] [--quiet] <input.json|input.yaml|->\n"
        + "       openapi-upgrade --version");

/// <summary>
/// YAML to JsonNode, resolving plain scalars by the YAML 1.2 core schema. Aliases are followed; an alias that
/// contains itself has no JSON form and is an error. Merge keys (<c>&lt;&lt;</c>) are not applied.
/// </summary>
static class Yaml
{
    private static readonly Regex JsonNumber = new Regex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][-+]?[0-9]+)?$");
    private static readonly Regex CoreInt = new Regex(@"^[-+]?[0-9]+$");
    private static readonly Regex CoreFloat = new Regex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$");

    public static JsonNode ToJson(string text)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        if (stream.Documents.Count == 0) return null;
        return Convert(stream.Documents[0].RootNode, new HashSet<YamlNode>(ReferenceEqualityComparer.Instance));
    }

    private static JsonNode Convert(YamlNode node, HashSet<YamlNode> open)
    {
        switch (node)
        {
            case YamlScalarNode scalar:
                return Scalar(scalar);
            case YamlSequenceNode sequence:
            {
                Enter(node, open);
                var array = new JsonArray();
                foreach (var item in sequence.Children) array.Add(Convert(item, open));
                open.Remove(node);
                return array;
            }
            case YamlMappingNode mapping:
            {
                Enter(node, open);
                var map = new JsonObject();
                foreach (var entry in mapping.Children)
                {
                    if (!(entry.Key is YamlScalarNode key)) throw new YamlException(entry.Key.Start, entry.Key.End, "a mapping key that is not a scalar has no JSON form");
                    map[key.Value ?? ""] = Convert(entry.Value, open);
                }
                open.Remove(node);
                return map;
            }
            default:
                throw new YamlException(node.Start, node.End, $"unsupported YAML node {node.NodeType}");
        }
    }

    private static void Enter(YamlNode node, HashSet<YamlNode> open)
    {
        if (!open.Add(node)) throw new YamlException(node.Start, node.End, "an anchor that contains itself has no JSON form");
    }

    private static JsonNode Scalar(YamlScalarNode scalar)
    {
        var value = scalar.Value ?? "";
        if (scalar.Style != ScalarStyle.Plain) return JsonValue.Create(value);
        switch (value)
        {
            case "": case "~": case "null": case "Null": case "NULL": return null;
            case "true": case "True": case "TRUE": return JsonValue.Create(true);
            case "false": case "False": case "FALSE": return JsonValue.Create(false);
        }
        if (JsonNumber.IsMatch(value)) return JsonNode.Parse(value);
        if (CoreInt.IsMatch(value)) return JsonNode.Parse(decimal.Parse(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        if (CoreFloat.IsMatch(value)) return JsonValue.Create(double.Parse(value, CultureInfo.InvariantCulture));
        return JsonValue.Create(value);
    }
}

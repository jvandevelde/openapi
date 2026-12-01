using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenApiUpgrade;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

// openapi-upgrade [-o out.json|out.yaml] [--format json|yaml] [--report report.json] [--check] [--quiet] <input|->
// openapi-upgrade --verify upgraded.json [--quiet] <input|->
// openapi-upgrade --version
//
// Reads a 3.0 document as JSON or YAML and writes the 3.1 document as JSON, or as YAML when -o ends in
// .yaml/.yml or --format yaml says so. Notes go to stderr, and together with how often each rule fired, to
// --report as {rules, notes}. --check exits 1 when a nullable schema did not survive. --verify upgrades nothing:
// it checks a document another tool upgraded from the input. A document that is not 3.0.x is written back
// unchanged, with a note on stderr.

string input = null, output = null, report = null, format = null, verify = null;
bool quiet = false, check = false;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "-o": case "--output": output = Value(++i); break;
        case "--report": report = Value(++i); break;
        case "--format":
            format = Value(++i);
            if (format != "json" && format != "yaml") { Usage(); return 2; }
            break;
        case "--verify": verify = Value(++i); break;
        case "--check": check = true; break;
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
if (input == null || output == "\0" || report == "\0" || format == "\0" || verify == "\0") { Usage(); return 2; }

var document = Read(input);

if (verify != null)
{
    var lost = OpenApi31Upgrader.CheckNullable(document, Read(verify));
    if (!quiet)
    {
        foreach (var note in lost) Console.Error.WriteLine(note);
        Console.Error.WriteLine(lost.Count == 0
            ? "verify: every nullable schema still accepts null"
            : $"verify: {lost.Count} nullable schema(s) reject null");
    }
    return lost.Count == 0 ? 0 : 1;
}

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
format ??= output != null && Regex.IsMatch(output, @"\.ya?ml$", RegexOptions.IgnoreCase) ? "yaml" : "json";
var text = format == "yaml" ? YamlWriter.Write(upgraded) : (upgraded?.ToJsonString(options) ?? "null") + "\n";
if (output == null) Console.Out.Write(text);
else File.WriteAllText(output, format == "yaml" ? text : text.TrimEnd('\n'));

if (report != null)
{
    var rows = new JsonArray();
    foreach (var note in notes) rows.Add(new JsonObject { ["path"] = note.Path, ["kind"] = note.Kind, ["message"] = note.Message });
    var counts = new JsonObject();
    foreach (var rule in UpgradeRule.All) counts[rule] = rules[rule];
    File.WriteAllText(report, new JsonObject { ["rules"] = counts, ["notes"] = rows }.ToJsonString(options));
}
var problems = notes.Count(note => UpgradeNote.Problems.Contains(note.Kind));
if (!quiet)
{
    foreach (var note in notes) Console.Error.WriteLine(note);
    var fired = UpgradeRule.All.Where(rule => rules[rule] > 0).Select(rule => $"{rule} {rules[rule]}").ToList();
    Console.Error.WriteLine($"rules fired: {(fired.Count == 0 ? "none" : string.Join(", ", fired))}");
    if (check) Console.Error.WriteLine(problems == 0 ? "check: every nullable schema still accepts null" : $"check: {problems} problem(s)");
}
return check && problems > 0 ? 1 : 0;

string Value(int at) => at < args.Length ? args[at] : "\0";

// JSON or YAML, by the file name; stdin goes through YAML, a superset of JSON for any OpenAPI document.
static JsonNode Read(string file)
{
    var text = file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file);
    return file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? JsonNode.Parse(text) : Yaml.ToJson(text);
}

static void Usage() =>
    Console.Error.WriteLine("usage: openapi-upgrade [-o out.json|out.yaml] [--format json|yaml] [--report report.json] [--check] [--quiet] <input|->\n"
        + "       openapi-upgrade --verify upgraded.json [--quiet] <input|->\n"
        + "       openapi-upgrade --version");

/// <summary>
/// A YAML writer for a JSON tree, written to give the same bytes as the Java CLI's: block style, keys in the
/// tree's order, two-space indents. Strings are plain when nothing could read them as another type, multi-line
/// ones are literal blocks, and anything else is double-quoted with JSON escapes.
/// </summary>
static class YamlWriter
{
    // Plain only when it starts with a letter, '_', '/' or '$' and holds nothing YAML could read as syntax.
    private static readonly Regex Plain = new Regex(@"^[A-Za-z_/$][A-Za-z0-9_ ./$(),'+@=-]*$", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Reserved = new HashSet<string> { "null", "true", "false", "yes", "no", "on", "off", "y", "n" };

    public static string Write(JsonNode value)
    {
        var output = new StringBuilder();
        if (IsBlock(value)) Block(value, 0, true, output);
        else output.Append(Scalar(value)).Append('\n');
        return output.ToString();
    }

    private static bool IsBlock(JsonNode value) =>
        (value is JsonObject map && map.Count > 0) || (value is JsonArray list && list.Count > 0);

    // A non-empty map or list, one entry per line at indent; the first line unpadded when it follows "- ".
    private static void Block(JsonNode value, int indent, bool padFirst, StringBuilder output)
    {
        var first = true;
        if (value is JsonObject map)
        {
            foreach (var entry in map)
            {
                if (!first || padFirst) output.Append(' ', indent);
                first = false;
                output.Append(Scalar(JsonValue.Create(entry.Key))).Append(':');
                Child(entry.Value, indent + 2, output);
            }
        }
        else
        {
            foreach (var item in (JsonArray)value)
            {
                if (!first || padFirst) output.Append(' ', indent);
                first = false;
                output.Append('-');
                if (IsBlock(item))
                {
                    output.Append(' ');
                    Block(item, indent + 2, false, output);
                }
                else
                {
                    Child(item, indent + 2, output);
                }
            }
        }
    }

    // What follows "key:" or "-": a nested block on the next lines, a literal block, or " scalar".
    private static void Child(JsonNode value, int indent, StringBuilder output)
    {
        if (IsBlock(value))
        {
            output.Append('\n');
            Block(value, indent, true, output);
        }
        else if (AsString(value) is string text && IsLiteral(text))
        {
            Literal(text, indent, output);
        }
        else
        {
            output.Append(' ').Append(Scalar(value)).Append('\n');
        }
    }

    private static string AsString(JsonNode node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static string Scalar(JsonNode value)
    {
        if (value == null) return "null";
        if (value is JsonObject) return "{}";
        if (value is JsonArray) return "[]";
        var text = AsString(value);
        if (text == null) return value.ToJsonString(); // a number or a boolean
        if (Plain.IsMatch(text) && !text.EndsWith(" ", StringComparison.Ordinal) && !text.Contains("  ", StringComparison.Ordinal)
            && !Reserved.Contains(text.ToLowerInvariant()))
        {
            return text;
        }
        return Quoted(text);
    }

    private static string Quoted(string text)
    {
        var output = new StringBuilder("\"");
        foreach (var c in text)
        {
            switch (c)
            {
                case '"': output.Append("\\\""); break;
                case '\\': output.Append("\\\\"); break;
                case '\n': output.Append("\\n"); break;
                case '\r': output.Append("\\r"); break;
                case '\t': output.Append("\\t"); break;
                default:
                    if (c < 0x20 || (c >= 0x7f && c <= 0x9f) || c == '﻿') output.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else output.Append(c);
                    break;
            }
        }
        return output.Append('"').ToString();
    }

    // Multi-line text that a literal block holds exactly: no control characters, no leading space to misread.
    private static bool IsLiteral(string text)
    {
        if (text.IndexOf('\n') < 0 || string.IsNullOrWhiteSpace(text)) return false;
        foreach (var c in text)
        {
            if ((c < 0x20 && c != '\n' && c != '\t') || (c >= 0x7f && c <= 0x9f) || c == '﻿') return false;
        }
        foreach (var line in text.Split('\n'))
        {
            if (line.Length == 0) continue;
            return line[0] != ' ' && line[0] != '\t';
        }
        return false;
    }

    private static void Literal(string text, int indent, StringBuilder output)
    {
        var end = text.Length;
        while (end > 0 && text[end - 1] == '\n') end--;
        var trailing = text.Length - end;
        output.Append(" |").Append(trailing == 0 ? "-" : trailing == 1 ? "" : "+").Append('\n');
        foreach (var line in text.Substring(0, end).Split('\n'))
        {
            if (line.Length > 0) output.Append(' ', indent).Append(line);
            output.Append('\n');
        }
        for (var i = 1; i < trailing; i++) output.Append('\n');
    }
}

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

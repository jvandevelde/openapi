using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OpenApiUpgrade
{
    /// <summary>Something the upgrade did, or could not do, at a place in the document.</summary>
    public sealed class UpgradeNote
    {
        /// <summary>The two-item <c>allOf</c> idiom was rewritten.</summary>
        public const string NullableAllOf = "nullable-allof";
        /// <summary>The wrapper and a member of the idiom disagree about <c>nullable</c>; the wrapper won.</summary>
        public const string NullableDisputed = "nullable-disputed";
        /// <summary>
        /// <c>nullable: true</c> with nothing for it to attach to. It is left in place, where 3.1 ignores it, so
        /// the position is no longer nullable.
        /// </summary>
        public const string NullableIgnored = "nullable-ignored";

        public UpgradeNote(string path, string kind, string message)
        {
            Path = path;
            Kind = kind;
            Message = message;
        }

        /// <summary>A JSON Pointer into the upgraded document.</summary>
        public string Path { get; }
        public string Kind { get; }
        public string Message { get; }

        public override string ToString() => $"{Kind} at {Path}: {Message}";
    }

    /// <summary>
    /// Upgrades an OpenAPI 3.0.x document to 3.1.1.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A port of Scalar's <c>upgradeFromThreeToThreeOne</c> (<c>@scalar/openapi-upgrader</c> 0.4.6), rule for
    /// rule, plus one rule Scalar does not have: the two-item <c>allOf</c> that 3.0 documents use to make a
    /// referenced schema nullable,
    /// </para>
    /// <code>
    /// allOf:
    ///   - $ref: '#/components/schemas/Address'
    ///   - nullable: true
    ///     description: Address used for invoicing
    /// </code>
    /// <para>
    /// becomes <c>{description: ..., anyOf: [{$ref: ...}, {type: 'null'}]}</c>. Scalar leaves the member's
    /// <c>nullable</c> behind as a keyword 3.1 does not have, so the field silently stops being nullable.
    /// </para>
    /// <para>
    /// Depends only on System.Text.Json, in the box from .NET 8 (<c>JsonNode.GetValueKind</c>). The input is not modified; the
    /// result is a new tree. Copy this one file into a project as it is.
    /// </para>
    /// </remarks>
    public static class OpenApi31Upgrader
    {
        /// <summary>The version written into upgraded documents, as Scalar does.</summary>
        public const string TargetVersion = "3.1.1";

        /// <summary>
        /// Upgrades <paramref name="document"/>. A document that is not 3.0.x is returned as it is, the same
        /// instance.
        /// </summary>
        /// <param name="notes">
        /// Receives an <see cref="UpgradeNote"/> for each rewrite of the idiom and each <c>nullable</c> that could
        /// not be carried over; may be null.
        /// </param>
        public static JsonNode Upgrade(JsonNode document, ICollection<UpgradeNote> notes = null)
        {
            if (!(document is JsonObject root)) return document;
            var version = AsString(root["openapi"]);
            if (version == null || !version.StartsWith("3.0", StringComparison.Ordinal)) return document;

            var copy = (JsonObject)root.DeepClone();
            copy["openapi"] = TargetVersion;
            return Traverse(copy, new List<string>(), notes ?? new List<UpgradeNote>());
        }

        /// <summary>Parses, upgrades and serializes a JSON document.</summary>
        public static string Upgrade(string json, ICollection<UpgradeNote> notes = null)
        {
            var upgraded = Upgrade(JsonNode.Parse(json), notes);
            return upgraded?.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        // -- traversal ------------------------------------------------------------------------------

        /// <summary>
        /// Scalar's traverse: children first, then the node itself. The one addition is
        /// <see cref="RewriteNullableAllOf"/>, which has to run before the children so that the idiom's member is
        /// gone before anything visits it.
        /// </summary>
        private static JsonObject Traverse(JsonObject content, List<string> path, ICollection<UpgradeNote> notes)
        {
            var node = RewriteNullableAllOf(content, path, notes) ?? content;

            var result = new JsonObject();
            foreach (var entry in node)
            {
                var childPath = Append(path, entry.Key);
                switch (entry.Value)
                {
                    case JsonArray items:
                        var copy = new JsonArray();
                        for (var i = 0; i < items.Count; i++)
                        {
                            copy.Add(items[i] is JsonObject item
                                ? Traverse(item, Append(childPath, i.ToString()), notes)
                                : items[i]?.DeepClone());
                        }
                        result[entry.Key] = copy;
                        break;
                    case JsonObject child:
                        result[entry.Key] = Traverse(child, childPath, notes);
                        break;
                    default:
                        result[entry.Key] = entry.Value?.DeepClone();
                        break;
                }
            }
            return ApplyChanges(result, path, notes);
        }

        // -- the two-item allOf (not in Scalar) -----------------------------------------------------

        /// <summary>
        /// Rewrites <c>allOf: [X, {nullable: true, ...annotations}]</c> into the shape Scalar already upgrades,
        /// <c>{...annotations, nullable: true, allOf: [X]}</c>, which <see cref="ApplyChanges"/> then turns into
        /// <c>anyOf: [X, {type: 'null'}]</c>.
        /// </summary>
        /// <remarks>
        /// Only exactly that shape: one structural member, every other member a marker (nothing but
        /// <c>nullable</c>, a <c>type</c>, annotations and extensions), at least one marker saying
        /// <c>nullable</c>, and nothing on the wrapper but annotations, extensions and <c>nullable</c>. Two
        /// structural members are real composition and are left alone. A marker's <c>type</c> is dropped: the
        /// referenced schema already says what the value is. Annotations on the wrapper win over a member's, as
        /// they do in the explorer: prose written on the position is about this use. The same goes for
        /// <c>nullable</c>.
        /// </remarks>
        private static JsonObject RewriteNullableAllOf(JsonObject schema, List<string> path, ICollection<UpgradeNote> notes)
        {
            if (IsInsideDataValue(path)) return null;
            if (!(schema["allOf"] is JsonArray allOf)) return null;
            foreach (var entry in schema)
            {
                var key = entry.Key;
                if (key != "allOf" && key != "nullable" && !AnnotationKeywords.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal))
                    return null;
            }

            JsonObject structural = null;
            var markers = new List<JsonObject>();
            foreach (var member in allOf)
            {
                if (!(member is JsonObject map)) return null;
                if (IsMarker(map)) markers.Add(map);
                else if (structural == null) structural = map;
                else return null;
            }
            if (structural == null) return null;
            bool? memberNullable = null;
            foreach (var marker in markers)
            {
                var declared = AsBool(marker["nullable"]);
                if (declared != null) memberNullable = declared;
            }
            if (memberNullable == null) return null;

            var pointer = Pointer(path);
            var nullable = memberNullable.Value;
            var wrapperNullable = AsBool(schema["nullable"]);
            if (wrapperNullable != null)
            {
                nullable = wrapperNullable.Value;
                if (nullable != memberNullable.Value)
                {
                    notes.Add(new UpgradeNote(pointer, UpgradeNote.NullableDisputed,
                        $"the allOf wrapper says nullable: {Lower(nullable)} and a member says {Lower(memberNullable.Value)}; the wrapper wins"));
                }
            }

            var output = new JsonObject();
            foreach (var entry in schema)
            {
                if (entry.Key != "allOf" && entry.Key != "nullable") output[entry.Key] = entry.Value?.DeepClone();
            }
            var own = new HashSet<string>(output.Select(entry => entry.Key));
            foreach (var marker in markers)
            {
                foreach (var entry in marker)
                {
                    if (entry.Key == "nullable" || entry.Key == "type" || own.Contains(entry.Key)) continue;
                    output[entry.Key] = entry.Value?.DeepClone();
                }
            }
            if (nullable) output["nullable"] = true;
            output["allOf"] = new JsonArray(structural.DeepClone());

            notes.Add(new UpgradeNote(pointer, UpgradeNote.NullableAllOf, nullable
                ? "allOf with a nullable member rewritten as anyOf [member, {type: null}]"
                : "allOf member with nullable: false folded into the wrapper; not nullable"));
            return output;
        }

        /// <summary>A member that only annotates: <c>nullable</c>, at most a plain <c>type</c>, annotations and extensions.</summary>
        private static bool IsMarker(JsonObject member)
        {
            foreach (var entry in member)
            {
                var key = entry.Key;
                if (key == "type")
                {
                    if (AsString(entry.Value) == null) return false;
                }
                else if (key != "nullable" && !AnnotationKeywords.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal))
                {
                    return false;
                }
            }
            return true;
        }

        // -- Scalar's rules -------------------------------------------------------------------------

        private static JsonObject ApplyChanges(JsonObject schema, List<string> path, ICollection<UpgradeNote> notes)
        {
            // 0. Bail out inside data values (example, default, const, enum). These hold user data, not a schema.
            if (IsInsideDataValue(path)) return schema;

            // 1. Handle nullable types.
            if (schema.ContainsKey("type") && AsBool(schema["nullable"]) == true)
            {
                schema["type"] = new JsonArray(schema["type"]?.DeepClone(), "null");
                schema.Remove("nullable");
            }
            // 1b. Handle nullable `$ref` patterns: `nullable: true` beside a `$ref`, or beside an `allOf` wrapping one.
            else if (AsBool(schema["nullable"]) == true && !schema.ContainsKey("type"))
            {
                var reference = AsString(schema["$ref"]);
                if (reference != null)
                {
                    var output = Without(schema, "nullable", "$ref");
                    output["anyOf"] = NullUnion(new JsonObject { ["$ref"] = reference });
                    return output;
                }
                if (schema["allOf"] is JsonArray allOf)
                {
                    var output = Without(schema, "nullable", "allOf");
                    // A single-member `allOf` unwraps so the union reads `anyOf: [<member>, {type: 'null'}]`.
                    var baseSchema = allOf.Count == 1
                        ? allOf[0]?.DeepClone()
                        : new JsonObject { ["allOf"] = allOf.DeepClone() };
                    output["anyOf"] = NullUnion(baseSchema);
                    return output;
                }
                // A union arm that says nothing but `nullable: true` is how some 3.0 exporters spell "or null".
                if (IsUnionArm(path) && IsNullableOnly(schema))
                {
                    schema.Remove("nullable");
                    schema["type"] = "null";
                }
                else
                {
                    // Otherwise there is nothing for `nullable` to attach to, so leave the schema untouched.
                    notes.Add(new UpgradeNote(Pointer(path), UpgradeNote.NullableIgnored,
                        "nullable: true with no type, $ref or allOf beside it; 3.1 ignores it"));
                }
            }

            // 2. Handle exclusiveMinimum and exclusiveMaximum.
            ExclusiveBound(schema, "exclusiveMinimum", "minimum");
            ExclusiveBound(schema, "exclusiveMaximum", "maximum");

            // 3. Handle examples. Skip inside an examples map, and where `example` is a member name.
            var insideExamplesMap = false;
            for (var i = 1; i < path.Count; i++)
            {
                if (path[i] == "examples" && !IsNamedSchemaMap(path.GetRange(0, i)))
                {
                    insideExamplesMap = true;
                    break;
                }
            }
            if (schema.ContainsKey("example") && !insideExamplesMap && !IsNamedSchemaMap(path))
            {
                var example = schema["example"]?.DeepClone();
                schema["examples"] = IsSchemaPath(path)
                    ? (JsonNode)new JsonArray(example)
                    : new JsonObject { ["default"] = new JsonObject { ["value"] = example } };
                schema.Remove("example");
            }

            // 4. Handle older formats.
            var type = schema["type"];
            if (AsString(type) == "string" || (type is JsonArray types && types.Any(t => AsString(t) == "string")))
            {
                var format = AsString(schema["format"]);
                var rest = Without(schema, "format");
                if (format == "binary")
                {
                    // Raw binary is outside JSON Schema's types, including nullable type unions.
                    var binary = Without(rest, "type");
                    var size = path.Count;
                    var hasMediaType = size >= 3 && path[size - 1] == "schema" && path[size - 3] == "content";
                    if (hasMediaType) return binary;
                    var output = new JsonObject { ["contentMediaType"] = "application/octet-stream" };
                    foreach (var entry in binary) output[entry.Key] = entry.Value?.DeepClone();
                    return output;
                }
                if (format == "base64" || format == "byte")
                {
                    rest["contentEncoding"] = "base64";
                    return rest;
                }
            }

            // 5. Handle x-webhooks, at the document root only.
            if (schema.ContainsKey("x-webhooks") && path.Count == 0)
            {
                schema["webhooks"] = schema["x-webhooks"]?.DeepClone();
                schema.Remove("x-webhooks");
            }
            return schema;
        }

        private static void ExclusiveBound(JsonObject schema, string exclusive, string bound)
        {
            var flag = AsBool(schema[exclusive]);
            if (flag == true && schema.ContainsKey(bound))
            {
                schema[exclusive] = schema[bound]?.DeepClone();
                schema.Remove(bound);
            }
            else if (flag != null)
            {
                schema.Remove(exclusive);
            }
        }

        // -- Scalar's path predicates ---------------------------------------------------------------

        // Segments whose value is a map of *named* subschemas.
        private static readonly HashSet<string> NamedSchemaMapSegments = new HashSet<string> { "properties", "patternProperties", "$defs", "definitions" };
        // Keywords whose value is arbitrary data rather than a schema.
        private static readonly HashSet<string> DataKeywords = new HashSet<string> { "example", "default", "const", "enum" };
        // Keywords that only describe a schema.
        private static readonly HashSet<string> AnnotationKeywords = new HashSet<string>
        {
            "title", "description", "deprecated", "default", "example", "examples", "externalDocs", "readOnly", "writeOnly",
        };
        // From @scalar/helpers isSchemaPath.
        private static readonly HashSet<string> SchemaSegments = new HashSet<string>
        {
            "properties", "items", "allOf", "anyOf", "oneOf", "not", "additionalProperties", "schema", "schemas",
        };
        private static readonly HashSet<string> UserKeyedMaps = new HashSet<string>
        {
            "paths", "webhooks", "responses", "content", "headers", "examples", "links", "encoding", "variables",
            "parameters", "requestBodies", "securitySchemes", "pathItems", "scopes",
        };
        private static readonly Regex Index = new Regex(@"^\d+$", RegexOptions.CultureInvariant);

        private static bool IsNamedSchemaMap(List<string> path)
        {
            if (path.Count == 0) return false;
            var last = path[path.Count - 1];
            if (last == "schemas" && path.Count >= 2 && path[path.Count - 2] == "components") return true;
            return NamedSchemaMapSegments.Contains(last);
        }

        private static bool IsDefaultResponse(List<string> path, int index) =>
            path[index] == "default" && index >= 1 && path[index - 1] == "responses"
            && !IsNamedSchemaMap(path.GetRange(0, index - 1));

        private static bool IsInsideDataValue(List<string> path)
        {
            for (var index = 0; index < path.Count; index++)
            {
                var segment = path[index];
                if (DataKeywords.Contains(segment) && !IsNamedSchemaMap(path.GetRange(0, index)) && !IsDefaultResponse(path, index))
                    return true;
                if (segment == "value" && index >= 2 && path[index - 2] == "examples" && !IsNamedSchemaMap(path.GetRange(0, index - 2)))
                    return true;
            }
            return false;
        }

        private static bool IsSchemaPath(List<string> path)
        {
            var segments = path.Count >= 2 && path[0] == "x-ext" ? path.Skip(2) : path;
            var userKeySegments = 0;
            foreach (var segment in segments)
            {
                if (userKeySegments > 0)
                {
                    userKeySegments--;
                    continue;
                }
                if (SchemaSegments.Contains(segment) || segment.EndsWith("Schema", StringComparison.Ordinal)) return true;
                if (segment == "callbacks")
                {
                    userKeySegments = 2;
                    continue;
                }
                if (UserKeyedMaps.Contains(segment)) userKeySegments = 1;
            }
            return false;
        }

        private static bool IsUnionArm(List<string> path)
        {
            if (path.Count < 2 || !IsSchemaPath(path.GetRange(0, path.Count - 2))) return false;
            for (var index = 0; index < path.Count; index++)
            {
                var parent = path.GetRange(0, index);
                if (path[index].StartsWith("x-", StringComparison.Ordinal) && IsSchemaPath(parent) && !IsNamedSchemaMap(parent)) return false;
            }
            var keyword = path[path.Count - 2];
            return (keyword == "oneOf" || keyword == "anyOf") && Index.IsMatch(path[path.Count - 1]);
        }

        private static bool IsNullableOnly(JsonObject schema) =>
            schema.All(entry => entry.Key == "nullable" || AnnotationKeywords.Contains(entry.Key) || entry.Key.StartsWith("x-", StringComparison.Ordinal));

        // -- helpers --------------------------------------------------------------------------------

        private static JsonArray NullUnion(JsonNode baseSchema) => new JsonArray(baseSchema, new JsonObject { ["type"] = "null" });

        private static JsonObject Without(JsonObject map, params string[] keys)
        {
            var output = new JsonObject();
            foreach (var entry in map)
            {
                if (Array.IndexOf(keys, entry.Key) < 0) output[entry.Key] = entry.Value?.DeepClone();
            }
            return output;
        }

        private static List<string> Append(List<string> path, string segment) => new List<string>(path) { segment };

        /// <summary>RFC 6901.</summary>
        private static string Pointer(List<string> path)
        {
            var output = new StringBuilder();
            foreach (var segment in path) output.Append('/').Append(segment.Replace("~", "~0").Replace("/", "~1"));
            return output.ToString();
        }

        private static string AsString(JsonNode node) =>
            node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

        private static bool? AsBool(JsonNode node)
        {
            if (!(node is JsonValue value)) return null;
            var kind = value.GetValueKind();
            if (kind == JsonValueKind.True) return true;
            if (kind == JsonValueKind.False) return false;
            return null;
        }

        private static string Lower(bool value) => value ? "true" : "false";
    }
}

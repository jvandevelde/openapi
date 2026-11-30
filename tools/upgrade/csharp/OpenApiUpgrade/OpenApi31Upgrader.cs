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
    /// The rules, by the id each one's firings are counted under. Every rewrite of <see cref="NullableAllOf"/>
    /// also counts under <see cref="NullableAllOfWrapper"/>, the Scalar rule that finishes it.
    /// </summary>
    public static class UpgradeRule
    {
        /// <summary>Ours: a nullable <c>allOf</c> in any 3.0 spelling, folded into the shape Scalar's rule finishes.</summary>
        public const string NullableAllOf = "nullable-allof";
        /// <summary><c>nullable: true</c> beside a <c>type</c>, to <c>type: [X, 'null']</c>.</summary>
        public const string NullableType = "nullable-type";
        /// <summary><c>nullable: true</c> beside a bare <c>$ref</c>, to <c>anyOf: [$ref, null]</c>.</summary>
        public const string NullableRef = "nullable-ref";
        /// <summary><c>nullable: true</c> beside an untyped <c>allOf</c>, to <c>anyOf: [..., null]</c>.</summary>
        public const string NullableAllOfWrapper = "nullable-allof-wrapper";
        /// <summary>A <c>oneOf</c>/<c>anyOf</c> arm that is nothing but <c>nullable: true</c>, to <c>{type: 'null'}</c>.</summary>
        public const string NullableUnionArm = "nullable-union-arm";
        /// <summary>A boolean <c>exclusiveMinimum</c>/<c>exclusiveMaximum</c>, to a number or removed.</summary>
        public const string ExclusiveBound = "exclusive-bound";
        /// <summary><c>example</c>, to <c>examples</c>.</summary>
        public const string Example = "example";
        /// <summary><c>format: binary</c>, to <c>contentMediaType</c> or nothing.</summary>
        public const string FormatBinary = "format-binary";
        /// <summary><c>format: byte</c> or <c>base64</c>, to <c>contentEncoding: base64</c>.</summary>
        public const string FormatBase64 = "format-base64";
        /// <summary>A root <c>x-webhooks</c>, to <c>webhooks</c>.</summary>
        public const string XWebhooks = "x-webhooks";

        /// <summary>Every rule, in the order the report lists them.</summary>
        public static readonly IReadOnlyList<string> All = new[]
        {
            NullableAllOf, NullableType, NullableRef, NullableAllOfWrapper, NullableUnionArm, ExclusiveBound, Example,
            FormatBinary, FormatBase64, XWebhooks,
        };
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
    /// <c>nullable</c> behind as a keyword 3.1 does not have, so the field silently stops being nullable. The
    /// same rule covers <c>nullable</c> on a wrapper that also has a <c>type</c>, and on a wrapper whose prose is
    /// in a member: every nullable <c>allOf</c> comes out as <c>anyOf: [X, {type: 'null'}]</c>.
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
        /// <param name="rules">
        /// Incremented, by <see cref="UpgradeRule"/> id, each time a rule fires; may be null. A rule that never
        /// fires is not added, so seed it with <see cref="UpgradeRule.All"/> to see zeros.
        /// </param>
        public static JsonNode Upgrade(JsonNode document, ICollection<UpgradeNote> notes = null, IDictionary<string, int> rules = null)
        {
            if (!(document is JsonObject root)) return document;
            var version = AsString(root["openapi"]);
            if (version == null || !version.StartsWith("3.0", StringComparison.Ordinal)) return document;

            var copy = (JsonObject)root.DeepClone();
            copy["openapi"] = TargetVersion;
            return Traverse(copy, new List<string>(), new Context(notes ?? new List<UpgradeNote>(), rules));
        }

        /// <summary>Parses, upgrades and serializes a JSON document.</summary>
        public static string Upgrade(string json, ICollection<UpgradeNote> notes = null, IDictionary<string, int> rules = null)
        {
            var upgraded = Upgrade(JsonNode.Parse(json), notes, rules);
            return upgraded?.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }

        /// <summary>What one upgrade collects as it goes. <c>Rules</c> may be null.</summary>
        private sealed class Context
        {
            public Context(ICollection<UpgradeNote> notes, IDictionary<string, int> rules)
            {
                Notes = notes;
                Rules = rules;
            }

            public ICollection<UpgradeNote> Notes { get; }
            public IDictionary<string, int> Rules { get; }

            public void Fired(string rule)
            {
                if (Rules == null) return;
                Rules.TryGetValue(rule, out var count);
                Rules[rule] = count + 1;
            }
        }

        // -- traversal ------------------------------------------------------------------------------

        /// <summary>
        /// Scalar's traverse: children first, then the node itself. The one addition is
        /// <see cref="RewriteNullableAllOf"/>, which has to run before the children so that the idiom's member is
        /// gone before anything visits it.
        /// </summary>
        private static JsonObject Traverse(JsonObject content, List<string> path, Context context)
        {
            var node = RewriteNullableAllOf(content, path, context) ?? content;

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
                                ? Traverse(item, Append(childPath, i.ToString()), context)
                                : items[i]?.DeepClone());
                        }
                        result[entry.Key] = copy;
                        break;
                    case JsonObject child:
                        result[entry.Key] = Traverse(child, childPath, context);
                        break;
                    default:
                        result[entry.Key] = entry.Value?.DeepClone();
                        break;
                }
            }
            return ApplyChanges(result, path, context);
        }

        // -- nullable allOf (not in Scalar) ---------------------------------------------------------

        /// <summary>
        /// Rewrites every 3.0 spelling of a nullable <c>allOf</c> into the shape Scalar already upgrades,
        /// <c>{...annotations, nullable: true, allOf: [X]}</c>, which <see cref="ApplyChanges"/> then turns into
        /// <c>anyOf: [X, {type: 'null'}]</c>. The <c>nullable</c> may be on the wrapper or in a member:
        /// <code>
        /// allOf: [X, {nullable: true, description: ...}]           1B: in a member
        /// {type: object, nullable: true, allOf: [X]}               1A with a type on the wrapper (Redocly)
        /// {nullable: true, allOf: [X, {description: ...}]}         1A with the prose in a member
        /// </code>
        /// </summary>
        /// <remarks>
        /// <para>
        /// Scalar handles only an untyped wrapper over plain members. With a <c>type</c> on the wrapper its
        /// typed-nullable rule writes <c>type: [object, 'null']</c> beside the <c>allOf</c>, which still rejects null
        /// because X does; with <c>nullable</c> in a member it leaves the keyword behind, where 3.1 ignores it.
        /// </para>
        /// <para>
        /// Members split into structural ones and markers (nothing but <c>nullable</c>, a plain <c>type</c>,
        /// annotations and extensions). Markers fold into the wrapper and their <c>type</c> is dropped: the
        /// structural member already says what the value is. The wrapper may hold nothing but <c>allOf</c>,
        /// <c>nullable</c>, a plain <c>type</c>, annotations and extensions. Annotations on the wrapper win over a
        /// member's, as they do in the explorer: prose written on the position is about this use. The same goes for
        /// <c>nullable</c>.
        /// </para>
        /// <para>
        /// A wrapper <c>type</c> is dropped when the one structural member is a <c>$ref</c>, so the branch is the
        /// referenced type itself and generators reuse it; otherwise it moves into the non-null branch,
        /// <c>{type, allOf: [...]}</c>, where it still constrains the members.
        /// </para>
        /// <para>
        /// Left alone: several structural members with the <c>nullable</c> only in a member, which is composition
        /// and says nothing about which member it qualifies; and an untyped wrapper with no markers, which is
        /// Scalar's own 1A rule and needs nothing here.
        /// </para>
        /// </remarks>
        private static JsonObject RewriteNullableAllOf(JsonObject schema, List<string> path, Context context)
        {
            if (IsInsideDataValue(path)) return null;
            if (!(schema["allOf"] is JsonArray allOf)) return null;
            var type = AsString(schema["type"]);
            if (schema.ContainsKey("type") && type == null) return null;
            foreach (var entry in schema)
            {
                var key = entry.Key;
                if (key != "allOf" && key != "nullable" && key != "type"
                    && !AnnotationKeywords.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal))
                    return null;
            }

            var structural = new List<JsonObject>();
            var markers = new List<JsonObject>();
            foreach (var member in allOf)
            {
                if (!(member is JsonObject map)) return null;
                if (IsMarker(map)) markers.Add(map);
                else structural.Add(map);
            }
            if (structural.Count == 0) return null;
            var wrapperNullable = AsBool(schema["nullable"]);
            bool? memberNullable = null;
            foreach (var marker in markers)
            {
                var declared = AsBool(marker["nullable"]);
                if (declared != null) memberNullable = declared;
            }
            if (wrapperNullable == null && memberNullable == null) return null;
            if (wrapperNullable == null && structural.Count > 1) return null;
            if (markers.Count == 0 && type == null) return null;
            var nullable = wrapperNullable ?? memberNullable.Value;
            if (markers.Count == 0 && !nullable) return null;

            var pointer = Pointer(path);
            if (wrapperNullable != null && memberNullable != null && wrapperNullable != memberNullable)
            {
                context.Notes.Add(new UpgradeNote(pointer, UpgradeNote.NullableDisputed,
                    $"the allOf wrapper says nullable: {Lower(wrapperNullable.Value)} and a member says {Lower(memberNullable.Value)}; the wrapper wins"));
            }

            var output = new JsonObject();
            foreach (var entry in schema)
            {
                if (entry.Key == "allOf" || entry.Key == "nullable" || (nullable && entry.Key == "type")) continue;
                output[entry.Key] = entry.Value?.DeepClone();
            }
            var own = new HashSet<string>(output.Select(entry => entry.Key)) { "type" };
            foreach (var marker in markers)
            {
                foreach (var entry in marker)
                {
                    if (entry.Key == "nullable" || own.Contains(entry.Key)) continue;
                    output[entry.Key] = entry.Value?.DeepClone();
                }
            }

            var members = new JsonArray();
            foreach (var member in structural) members.Add(member.DeepClone());
            if (nullable && type != null && !(structural.Count == 1 && structural[0].ContainsKey("$ref")))
            {
                members = new JsonArray(new JsonObject { ["type"] = type, ["allOf"] = members });
            }
            if (nullable) output["nullable"] = true;
            output["allOf"] = members;
            context.Fired(UpgradeRule.NullableAllOf);

            context.Notes.Add(new UpgradeNote(pointer, UpgradeNote.NullableAllOf, nullable
                ? "nullable allOf rewritten as anyOf [member, {type: null}]"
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

        private static JsonObject ApplyChanges(JsonObject schema, List<string> path, Context context)
        {
            // 0. Bail out inside data values (example, default, const, enum). These hold user data, not a schema.
            if (IsInsideDataValue(path)) return schema;

            // 1. Handle nullable types.
            if (schema.ContainsKey("type") && AsBool(schema["nullable"]) == true)
            {
                schema["type"] = new JsonArray(schema["type"]?.DeepClone(), "null");
                schema.Remove("nullable");
                context.Fired(UpgradeRule.NullableType);
            }
            // 1b. Handle nullable `$ref` patterns: `nullable: true` beside a `$ref`, or beside an `allOf` wrapping one.
            else if (AsBool(schema["nullable"]) == true && !schema.ContainsKey("type"))
            {
                var reference = AsString(schema["$ref"]);
                if (reference != null)
                {
                    var output = Without(schema, "nullable", "$ref");
                    output["anyOf"] = NullUnion(new JsonObject { ["$ref"] = reference });
                    context.Fired(UpgradeRule.NullableRef);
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
                    context.Fired(UpgradeRule.NullableAllOfWrapper);
                    return output;
                }
                // A union arm that says nothing but `nullable: true` is how some 3.0 exporters spell "or null".
                if (IsUnionArm(path) && IsNullableOnly(schema))
                {
                    schema.Remove("nullable");
                    schema["type"] = "null";
                    context.Fired(UpgradeRule.NullableUnionArm);
                }
                else
                {
                    // Otherwise there is nothing for `nullable` to attach to, so leave the schema untouched.
                    context.Notes.Add(new UpgradeNote(Pointer(path), UpgradeNote.NullableIgnored,
                        "nullable: true with no type, $ref or allOf beside it; 3.1 ignores it"));
                }
            }

            // 2. Handle exclusiveMinimum and exclusiveMaximum.
            ExclusiveBound(schema, "exclusiveMinimum", "minimum", context);
            ExclusiveBound(schema, "exclusiveMaximum", "maximum", context);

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
                context.Fired(UpgradeRule.Example);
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
                    context.Fired(UpgradeRule.FormatBinary);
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
                    context.Fired(UpgradeRule.FormatBase64);
                    rest["contentEncoding"] = "base64";
                    return rest;
                }
            }

            // 5. Handle x-webhooks, at the document root only.
            if (schema.ContainsKey("x-webhooks") && path.Count == 0)
            {
                schema["webhooks"] = schema["x-webhooks"]?.DeepClone();
                schema.Remove("x-webhooks");
                context.Fired(UpgradeRule.XWebhooks);
            }
            return schema;
        }

        private static void ExclusiveBound(JsonObject schema, string exclusive, string bound, Context context)
        {
            var flag = AsBool(schema[exclusive]);
            if (flag == true && schema.ContainsKey(bound))
            {
                schema[exclusive] = schema[bound]?.DeepClone();
                schema.Remove(bound);
                context.Fired(UpgradeRule.ExclusiveBound);
            }
            else if (flag != null)
            {
                schema.Remove(exclusive);
                context.Fired(UpgradeRule.ExclusiveBound);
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

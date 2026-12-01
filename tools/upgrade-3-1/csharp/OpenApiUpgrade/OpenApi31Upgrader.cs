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
        /// <summary>A nullable <c>allOf</c> was rewritten; the same id as <see cref="UpgradeRule.NullableAllOf"/>.</summary>
        public const string NullableAllOf = "nullable-allof";
        /// <summary>The wrapper and a member of the idiom disagree about <c>nullable</c>; the wrapper won.</summary>
        public const string NullableDisputed = "nullable-disputed";
        /// <summary>
        /// <c>nullable: true</c> with nothing for it to attach to, such as a member of an <c>allOf</c> with several
        /// structural members. It has no effect in 3.0.3 or 3.1 and is removed; where <c>null</c> belongs is for a
        /// person to say.
        /// </summary>
        public const string NullableIgnored = "nullable-ignored";
        /// <summary>
        /// The 3.0 document marks this schema nullable and the 3.1 schema rejects <c>null</c>: found by
        /// <see cref="OpenApi31Upgrader.CheckNullable"/>.
        /// </summary>
        public const string NullableLost = "nullable-lost";
        /// <summary>The kinds a check fails on: nullable intent that did not survive the upgrade.</summary>
        public static readonly IReadOnlyCollection<string> Problems = new HashSet<string> { NullableIgnored, NullableLost };

        public UpgradeNote(string path, string kind, string message)
        {
            Path = path;
            Kind = kind;
            Message = message;
        }

        /// <summary>
        /// A JSON Pointer to the schema the note is about: the same place in the input and the output, except an
        /// <c>x-nullable</c> in an <c>allOf</c> member that the nullable <c>allOf</c> rule folds away.
        /// </summary>
        public string Path { get; }
        /// <summary>
        /// A <see cref="UpgradeRule"/> id for a rewrite that rule made, or <see cref="NullableDisputed"/>,
        /// <see cref="NullableIgnored"/> or <see cref="NullableLost"/>.
        /// </summary>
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
        /// <summary>Ours: <c>x-nullable</c>, read as <c>nullable</c> where there is none, and removed.</summary>
        public const string XNullable = "x-nullable";
        /// <summary><c>nullable: true</c> beside a <c>type</c>, to <c>type: [X, 'null']</c>.</summary>
        public const string NullableType = "nullable-type";
        /// <summary>Ours: <c>null</c> added to the <c>enum</c> of a nullable schema, which would otherwise reject it.</summary>
        public const string NullableEnum = "nullable-enum";
        /// <summary><c>nullable: true</c> beside a bare <c>$ref</c>, to <c>anyOf: [$ref, null]</c>.</summary>
        public const string NullableRef = "nullable-ref";
        /// <summary><c>nullable: true</c> beside an untyped <c>allOf</c>, to <c>anyOf: [..., null]</c>.</summary>
        public const string NullableAllOfWrapper = "nullable-allof-wrapper";
        /// <summary>A <c>oneOf</c>/<c>anyOf</c> arm that is nothing but <c>nullable: true</c>, to <c>{type: 'null'}</c>.</summary>
        public const string NullableUnionArm = "nullable-union-arm";
        /// <summary>A boolean <c>exclusiveMinimum</c>/<c>exclusiveMaximum</c>, to a number or removed.</summary>
        public const string ExclusiveBound = "exclusive-bound";
        /// <summary><c>example</c>, to <c>examples</c>; beside a nullable <c>$ref</c> too, which Scalar skips.</summary>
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
            NullableAllOf, XNullable, NullableType, NullableEnum, NullableRef, NullableAllOfWrapper, NullableUnionArm,
            ExclusiveBound, Example, FormatBinary, FormatBase64, XWebhooks,
        };
    }

    /// <summary>
    /// Upgrades an OpenAPI 3.0.x document to 3.1.1, carrying every schema the author marked nullable into a 3.1
    /// schema that accepts <c>null</c>, and checks that it did.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Built on Scalar's <c>upgradeFromThreeToThreeOne</c> (<c>@scalar/openapi-upgrader</c> 0.4.6), rule for
    /// rule. Scalar follows the letter of 3.0.3, where <c>nullable</c> only adds <c>null</c> to a sibling
    /// <c>type</c>; this follows what the author meant. So an <c>enum</c> gets <c>null</c> when the schema becomes
    /// nullable, <c>x-nullable</c> is read as <c>nullable</c>, an <c>example</c> beside a nullable <c>$ref</c>
    /// becomes <c>examples</c> like everywhere else, and a <c>nullable</c> with nothing to attach to is removed with
    /// a note. And one rule Scalar does not have: the two-item <c>allOf</c> that 3.0 documents use to make a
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
    /// Every upgrade ends with <see cref="CheckNullable"/>: each schema the 3.0 document marked nullable must accept
    /// <c>null</c> in the result, by JSON Schema's rules. It also checks a document another tool upgraded.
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
        /// Receives an <see cref="UpgradeNote"/> for each rewrite, each <c>nullable</c> that could not be carried
        /// over, and each nullable schema the result rejects <c>null</c> at (<see cref="UpgradeNote.Problems"/> are
        /// the last two); may be null.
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

            var context = new Context(notes ?? new List<UpgradeNote>(), rules);
            var copy = ReadXNullable(root, new List<string>(), context);
            copy["openapi"] = TargetVersion;
            var upgraded = Traverse(copy, new List<string>(), context);
            foreach (var note in CheckNullable(root, upgraded)) context.Notes.Add(note);
            return upgraded;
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

            /// <summary>Counts a firing of <paramref name="rule"/> and notes it, with the rule id as the note's kind.</summary>
            public void Fired(string rule, List<string> path, string message)
            {
                if (Rules != null)
                {
                    Rules.TryGetValue(rule, out var count);
                    Rules[rule] = count + 1;
                }
                Notes.Add(new UpgradeNote(Pointer(path), rule, message));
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

        // -- x-nullable (not in Scalar) -------------------------------------------------------------

        /// <summary>
        /// A copy of <paramref name="node"/> with every schema's <c>x-nullable</c> read as <c>nullable</c>, so the
        /// rules after it see one keyword. <c>x-nullable: true</c> becomes <c>nullable: true</c> in its place when
        /// there is no <c>nullable</c>; <c>x-nullable: false</c> goes, as does any <c>x-nullable</c> beside a
        /// <c>nullable</c>, which wins (with a <see cref="UpgradeNote.NullableDisputed"/> note when they disagree).
        /// Swagger 2 converters and some generators write it; 3.0 and 3.1 both ignore it.
        /// </summary>
        private static JsonObject ReadXNullable(JsonObject node, List<string> path, Context context)
        {
            var schema = IsSchemaPath(path) && !IsInsideDataValue(path) && !IsNamedSchemaMap(path);
            var output = new JsonObject();
            foreach (var entry in node)
            {
                var childPath = Append(path, entry.Key);
                var xNullable = entry.Key == "x-nullable" ? AsBool(entry.Value) : null;
                if (schema && xNullable != null)
                {
                    var nullable = AsBool(node["nullable"]);
                    if (nullable != null)
                    {
                        if (nullable != xNullable)
                        {
                            context.Notes.Add(new UpgradeNote(Pointer(path), UpgradeNote.NullableDisputed,
                                $"nullable: {Lower(nullable.Value)} and x-nullable: {Lower(xNullable.Value)} disagree; nullable wins"));
                        }
                        context.Fired(UpgradeRule.XNullable, path, "x-nullable removed beside nullable");
                    }
                    else if (xNullable == true)
                    {
                        output["nullable"] = true;
                        context.Fired(UpgradeRule.XNullable, path, "x-nullable: true read as nullable: true");
                    }
                    else
                    {
                        context.Fired(UpgradeRule.XNullable, path, "x-nullable: false removed");
                    }
                    continue;
                }
                switch (entry.Value)
                {
                    case JsonArray items:
                        var copy = new JsonArray();
                        for (var i = 0; i < items.Count; i++)
                        {
                            copy.Add(items[i] is JsonObject item
                                ? ReadXNullable(item, Append(childPath, i.ToString()), context)
                                : items[i]?.DeepClone());
                        }
                        output[entry.Key] = copy;
                        break;
                    case JsonObject child:
                        output[entry.Key] = ReadXNullable(child, childPath, context);
                        break;
                    default:
                        output[entry.Key] = entry.Value?.DeepClone();
                        break;
                }
            }
            return output;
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
            var idiom = FindIdiom(schema);
            if (idiom == null) return null;
            var structural = idiom.Structural;
            var markers = idiom.Markers;
            var wrapperNullable = idiom.WrapperNullable;
            var memberNullable = idiom.MemberNullable;
            var type = idiom.Type;
            var nullable = idiom.Nullable;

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
            context.Fired(UpgradeRule.NullableAllOf, path, nullable
                ? "nullable allOf rewritten as anyOf [member, {type: null}]"
                : "allOf member with nullable: false folded into the wrapper; not nullable");
            return output;
        }

        /// <summary>A nullable <c>allOf</c> the rule rewrites: its members split, and what each side says about nullable.</summary>
        private sealed class Idiom
        {
            public List<JsonObject> Structural { get; } = new List<JsonObject>();
            public List<JsonObject> Markers { get; } = new List<JsonObject>();
            public bool? WrapperNullable { get; set; }
            public bool? MemberNullable { get; set; }
            public string Type { get; set; }
            public bool Nullable { get; set; }
        }

        /// <summary>The nullable <c>allOf</c> in <paramref name="schema"/>, if the rule rewrites it; else null.</summary>
        private static Idiom FindIdiom(JsonObject schema)
        {
            if (!(schema["allOf"] is JsonArray allOf)) return null;
            var idiom = new Idiom { Type = AsString(schema["type"]) };
            if (schema.ContainsKey("type") && idiom.Type == null) return null;
            foreach (var entry in schema)
            {
                var key = entry.Key;
                if (key != "allOf" && key != "nullable" && key != "type"
                    && !AnnotationKeywords.Contains(key) && !key.StartsWith("x-", StringComparison.Ordinal))
                    return null;
            }

            foreach (var member in allOf)
            {
                if (!(member is JsonObject map)) return null;
                if (IsMarker(map)) idiom.Markers.Add(map);
                else idiom.Structural.Add(map);
            }
            if (idiom.Structural.Count == 0) return null;
            idiom.WrapperNullable = NullableOf(schema);
            // The last marker to declare it, as later members override earlier ones.
            foreach (var marker in idiom.Markers)
            {
                var declared = NullableOf(marker);
                if (declared != null) idiom.MemberNullable = declared;
            }
            if (idiom.WrapperNullable == null && idiom.MemberNullable == null) return null;
            if (idiom.WrapperNullable == null && idiom.Structural.Count > 1) return null;
            if (idiom.Markers.Count == 0 && idiom.Type == null) return null;
            idiom.Nullable = idiom.WrapperNullable ?? idiom.MemberNullable.Value;
            if (idiom.Markers.Count == 0 && !idiom.Nullable) return null;
            return idiom;
        }

        /// <summary><c>nullable</c>, or else <c>x-nullable</c>: what a 3.0 schema says.</summary>
        private static bool? NullableOf(JsonObject schema) => AsBool(schema["nullable"]) ?? AsBool(schema["x-nullable"]);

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

            // 1. Handle nullable types. An `enum` gets `null` too, or it still rejects it (not in Scalar).
            if (schema.ContainsKey("type") && AsBool(schema["nullable"]) == true)
            {
                schema["type"] = new JsonArray(schema["type"]?.DeepClone(), "null");
                schema.Remove("nullable");
                context.Fired(UpgradeRule.NullableType, path, "nullable: true moved into type as 'null'");
                if (schema["enum"] is JsonArray values && !values.Any(value => value == null))
                {
                    schema["enum"] = WithNull(values);
                    context.Fired(UpgradeRule.NullableEnum, path, "null added to enum, which would otherwise reject it");
                }
            }
            // 1b. Handle nullable `$ref` patterns: `nullable: true` beside a `$ref`, or beside an `allOf` wrapping one.
            // Scalar returns here, so the steps below miss these schemas; they carry on (not in Scalar).
            else if (AsBool(schema["nullable"]) == true && !schema.ContainsKey("type"))
            {
                var reference = AsString(schema["$ref"]);
                if (reference != null)
                {
                    var output = Without(schema, "nullable", "$ref");
                    output["anyOf"] = NullUnion(new JsonObject { ["$ref"] = reference });
                    context.Fired(UpgradeRule.NullableRef, path, "nullable $ref rewritten as anyOf [$ref, {type: null}]");
                    schema = output;
                }
                else if (schema["allOf"] is JsonArray allOf)
                {
                    var output = Without(schema, "nullable", "allOf");
                    // A single-member `allOf` unwraps so the union reads `anyOf: [<member>, {type: 'null'}]`.
                    var baseSchema = allOf.Count == 1
                        ? allOf[0]?.DeepClone()
                        : new JsonObject { ["allOf"] = allOf.DeepClone() };
                    output["anyOf"] = NullUnion(baseSchema);
                    context.Fired(UpgradeRule.NullableAllOfWrapper, path, "nullable allOf rewritten as anyOf [..., {type: null}]");
                    schema = output;
                }
                // A union arm that says nothing but `nullable: true` is how some 3.0 exporters spell "or null".
                else if (IsUnionArm(path) && IsNullableOnly(schema))
                {
                    schema.Remove("nullable");
                    schema["type"] = "null";
                    context.Fired(UpgradeRule.NullableUnionArm, path, "union arm with only nullable: true rewritten as {type: null}");
                }
                // An untyped `enum`: the list is the whole constraint, so `null` goes into it (not in Scalar).
                else if (schema["enum"] is JsonArray values)
                {
                    schema.Remove("nullable");
                    if (values.Any(value => value == null))
                    {
                        context.Fired(UpgradeRule.NullableEnum, path, "nullable: true removed; enum already lists null");
                    }
                    else
                    {
                        schema["enum"] = WithNull(values);
                        context.Fired(UpgradeRule.NullableEnum, path, "nullable: true read as null added to enum");
                    }
                }
                else
                {
                    // Otherwise there is nothing for `nullable` to attach to. It has no effect in 3.0.3 (no `type` beside
                    // it) or in 3.1 (an unknown keyword), so it goes; the note says the intent needs a person (not in Scalar).
                    schema.Remove("nullable");
                    context.Notes.Add(new UpgradeNote(Pointer(path), UpgradeNote.NullableIgnored,
                        "nullable: true with no type, $ref or allOf beside it removed; it has no effect, so say where null belongs by hand"));
                }
            }

            // 2. Handle exclusiveMinimum and exclusiveMaximum.
            ExclusiveBound(schema, "exclusiveMinimum", "minimum", path, context);
            ExclusiveBound(schema, "exclusiveMaximum", "maximum", path, context);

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
                var inSchema = IsSchemaPath(path);
                schema["examples"] = inSchema
                    ? (JsonNode)new JsonArray(example)
                    : new JsonObject { ["default"] = new JsonObject { ["value"] = example } };
                schema.Remove("example");
                context.Fired(UpgradeRule.Example, path, inSchema ? "example rewritten as examples: [example]" : "example rewritten as examples.default.value");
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
                    context.Fired(UpgradeRule.FormatBinary, path, hasMediaType
                        ? "type: string, format: binary removed; the media type says what the bytes are"
                        : "type: string, format: binary rewritten as contentMediaType: application/octet-stream");
                    if (hasMediaType) return binary;
                    var output = new JsonObject { ["contentMediaType"] = "application/octet-stream" };
                    foreach (var entry in binary) output[entry.Key] = entry.Value?.DeepClone();
                    return output;
                }
                if (format == "base64" || format == "byte")
                {
                    context.Fired(UpgradeRule.FormatBase64, path, $"format: {format} rewritten as contentEncoding: base64");
                    rest["contentEncoding"] = "base64";
                    return rest;
                }
            }

            // 5. Handle x-webhooks, at the document root only.
            if (schema.ContainsKey("x-webhooks") && path.Count == 0)
            {
                schema["webhooks"] = schema["x-webhooks"]?.DeepClone();
                schema.Remove("x-webhooks");
                context.Fired(UpgradeRule.XWebhooks, path, "x-webhooks renamed webhooks");
            }
            return schema;
        }

        private static void ExclusiveBound(JsonObject schema, string exclusive, string bound, List<string> path, Context context)
        {
            var flag = AsBool(schema[exclusive]);
            if (flag == true && schema.ContainsKey(bound))
            {
                schema[exclusive] = schema[bound]?.DeepClone();
                schema.Remove(bound);
                context.Fired(UpgradeRule.ExclusiveBound, path, $"{exclusive}: true rewritten as {exclusive} with the {bound}'s value");
            }
            else if (flag != null)
            {
                schema.Remove(exclusive);
                context.Fired(UpgradeRule.ExclusiveBound, path, $"{exclusive}: {Lower(flag.Value)} removed" + (flag.Value ? $" (no {bound} beside it)" : ""));
            }
        }

        // -- the nullable check (not in Scalar) -----------------------------------------------------

        /// <summary>
        /// Checks <paramref name="upgraded"/> (3.1) against <paramref name="original"/> (3.0): every schema the 3.0
        /// document marks nullable must accept <c>null</c> in the 3.1 one, by JSON Schema's rules (<c>type</c>,
        /// <c>enum</c>, <c>const</c>, <c>$ref</c>, <c>allOf</c>, <c>anyOf</c>, <c>oneOf</c>, <c>not</c>). A schema is
        /// marked nullable when it says <c>nullable: true</c> (or <c>x-nullable: true</c> with no <c>nullable</c>),
        /// or when it is a nullable <c>allOf</c> the rule rewrites. This is the author's intent, as this upgrader
        /// reads it: 3.0.3 itself makes <c>nullable</c> add <c>null</c> to a sibling <c>type</c> only, so by its letter
        /// several of these, such as a nullable <c>enum</c> or a nullable member of an <c>allOf</c>, never accepted
        /// <c>null</c>. <see cref="Upgrade(JsonNode, ICollection{UpgradeNote}, IDictionary{string, int})"/>
        /// runs this on its own result; it works on any upgrader's.
        /// </summary>
        /// <returns>A <see cref="UpgradeNote.NullableLost"/> note at each schema that lost it, at its place in <paramref name="upgraded"/>.</returns>
        public static IReadOnlyList<UpgradeNote> CheckNullable(JsonNode original, JsonNode upgraded)
        {
            var lost = new List<UpgradeNote>();
            if (!(original is JsonObject source) || !(upgraded is JsonObject result)) return lost;
            // The only rule that moves schemas: a root x-webhooks becomes webhooks.
            var webhooksMoved = source.ContainsKey("x-webhooks") && !result.ContainsKey("x-webhooks");
            NullableSchemas(source, new List<string>(), path =>
            {
                var at = path;
                if (webhooksMoved && at[0] == "x-webhooks") at = new List<string>(at) { [0] = "webhooks" };
                if (!TryResolve(result, at, out var node))
                    lost.Add(new UpgradeNote(Pointer(at), UpgradeNote.NullableLost, "marked nullable in 3.0, and missing from the upgraded document"));
                else if (!AcceptsNull(node, result, new HashSet<string>()))
                    lost.Add(new UpgradeNote(Pointer(at), UpgradeNote.NullableLost, "marked nullable in 3.0, and the 3.1 schema rejects null"));
            });
            return lost;
        }

        /// <summary>Calls <paramref name="found"/> with the path of each schema in <paramref name="node"/> that 3.0 marks nullable.</summary>
        private static void NullableSchemas(JsonObject node, List<string> path, Action<List<string>> found)
        {
            // The members a nullable allOf folds into its wrapper, which they no longer exist apart from.
            var folded = new List<JsonObject>();
            if (IsSchemaPath(path) && !IsInsideDataValue(path) && !IsNamedSchemaMap(path))
            {
                var idiom = FindIdiom(node);
                if (NullableOf(node) == true || (idiom != null && idiom.Nullable)) found(path);
                if (idiom != null) folded = idiom.Markers;
            }
            foreach (var entry in node)
            {
                var childPath = Append(path, entry.Key);
                if (entry.Value is JsonObject map)
                {
                    NullableSchemas(map, childPath, found);
                }
                else if (entry.Value is JsonArray items)
                {
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (items[i] is JsonObject item && !(entry.Key == "allOf" && folded.Any(marker => ReferenceEquals(marker, item))))
                            NullableSchemas(item, Append(childPath, i.ToString()), found);
                    }
                }
            }
        }

        /// <summary>Whether a 3.1 schema accepts <c>null</c>. A <c>$ref</c> outside the document, or in a cycle, counts as yes.</summary>
        private static bool AcceptsNull(JsonNode schema, JsonObject root, HashSet<string> following)
        {
            var accepts = AsBool(schema);
            if (accepts != null) return accepts.Value;
            if (!(schema is JsonObject map)) return true;
            var reference = AsString(map["$ref"]);
            if (reference != null && reference.StartsWith("#", StringComparison.Ordinal) && following.Add(reference))
            {
                var target = TryResolve(root, ParsePointer(reference.Substring(1)), out var found) ? found : null;
                var ok = target == null || AcceptsNull(target, root, following);
                following.Remove(reference);
                if (!ok) return false;
            }
            var type = map["type"];
            var name = AsString(type);
            if (name != null && name != "null") return false;
            if (type is JsonArray types && !types.Any(t => AsString(t) == "null")) return false;
            if (map["enum"] is JsonArray values && !values.Any(value => value == null)) return false;
            if (map.ContainsKey("const") && map["const"] != null) return false;
            if (map["allOf"] is JsonArray all && all.Any(member => !AcceptsNull(member, root, following))) return false;
            foreach (var union in new[] { "anyOf", "oneOf" })
            {
                if (map[union] is JsonArray arms && arms.Count > 0 && !arms.Any(arm => AcceptsNull(arm, root, following))) return false;
            }
            return !(map.ContainsKey("not") && AcceptsNull(map["not"], root, following));
        }

        /// <summary>The value at <paramref name="path"/> in <paramref name="root"/>, which may be JSON null.</summary>
        private static bool TryResolve(JsonObject root, List<string> path, out JsonNode node)
        {
            node = root;
            foreach (var segment in path)
            {
                if (node is JsonObject map && map.ContainsKey(segment))
                {
                    node = map[segment];
                }
                else if (node is JsonArray items && segment.Length < 10 && Index.IsMatch(segment) && int.Parse(segment, System.Globalization.CultureInfo.InvariantCulture) < items.Count)
                {
                    node = items[int.Parse(segment, System.Globalization.CultureInfo.InvariantCulture)];
                }
                else
                {
                    node = null;
                    return false;
                }
            }
            return true;
        }

        /// <summary>RFC 6901, the part after <c>#</c>.</summary>
        private static List<string> ParsePointer(string pointer)
        {
            var output = new List<string>();
            if (pointer.Length == 0) return output;
            foreach (var segment in pointer.Substring(1).Split('/')) output.Add(segment.Replace("~1", "/").Replace("~0", "~"));
            return output;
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

        private static JsonArray WithNull(JsonArray values)
        {
            var output = (JsonArray)values.DeepClone();
            output.Add(null);
            return output;
        }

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

package openapi.upgrade;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.regex.Pattern;

/**
 * Upgrades an OpenAPI 3.0.x document to 3.1.1.
 *
 * <p>A port of Scalar's {@code upgradeFromThreeToThreeOne} ({@code @scalar/openapi-upgrader} 0.4.6),
 * rule for rule, plus one rule Scalar does not have: the two-item {@code allOf} that 3.0 documents use
 * to make a referenced schema nullable,
 *
 * <pre>
 * allOf:
 *   - $ref: '#/components/schemas/Address'
 *   - nullable: true
 *     description: Address used for invoicing
 * </pre>
 *
 * becomes {@code {description: ..., anyOf: [{$ref: ...}, {type: 'null'}]}}. Scalar leaves the member's
 * {@code nullable} behind as a keyword 3.1 does not have, so the field silently stops being nullable. The same
 * rule covers {@code nullable} on a wrapper that also has a {@code type}, and on a wrapper whose prose is in a
 * member: every nullable {@code allOf} comes out as {@code anyOf: [X, {type: 'null'}]}.
 *
 * <p>Java 21; no dependencies. The document is a tree of {@code Map<String, Object>}, {@code List<Object>},
 * strings, numbers, booleans and nulls — what Jackson ({@code mapper.readValue(json, Map.class)}) and SnakeYAML
 * produce. Maps must not contain cycles (a recursive YAML anchor does). The input is not modified; the result is
 * built from mutable {@link LinkedHashMap}s and {@link ArrayList}s and shares none with the input, except lists
 * nested directly inside lists, which Scalar does not traverse either.
 *
 * <p>Copy this one file into a project as it is.
 */
public final class OpenApi31Upgrader {

  /** The version written into upgraded documents, as Scalar does. */
  public static final String TARGET_VERSION = "3.1.1";

  /**
   * Something the upgrade did, or could not do, at a place in the document.
   *
   * @param path a JSON Pointer into the upgraded document
   * @param kind one of {@link #NULLABLE_ALLOF}, {@link #NULLABLE_DISPUTED}, {@link #NULLABLE_IGNORED}
   */
  public record Note(String path, String kind, String message) {
    /** A nullable {@code allOf} was rewritten. */
    public static final String NULLABLE_ALLOF = "nullable-allof";
    /** The wrapper and a member of the idiom disagree about {@code nullable}; the wrapper won. */
    public static final String NULLABLE_DISPUTED = "nullable-disputed";
    /**
     * {@code nullable: true} with nothing for it to attach to. It is left in place, where 3.1 ignores it, so the
     * position is no longer nullable.
     */
    public static final String NULLABLE_IGNORED = "nullable-ignored";

    @Override
    public String toString() {
      return kind + " at " + path + ": " + message;
    }
  }

  /**
   * The rules, by the id each one's firings are counted under. Every rewrite of {@link #NULLABLE_ALLOF} also
   * counts under {@link #NULLABLE_ALLOF_WRAPPER}, the Scalar rule that finishes it.
   */
  public static final class Rule {
    /** Ours: a nullable {@code allOf} in any 3.0 spelling, folded into the shape Scalar's rule finishes. */
    public static final String NULLABLE_ALLOF = "nullable-allof";
    /** {@code nullable: true} beside a {@code type}, to {@code type: [X, 'null']}. */
    public static final String NULLABLE_TYPE = "nullable-type";
    /** {@code nullable: true} beside a bare {@code $ref}, to {@code anyOf: [$ref, null]}. */
    public static final String NULLABLE_REF = "nullable-ref";
    /** {@code nullable: true} beside an untyped {@code allOf}, to {@code anyOf: [..., null]}. */
    public static final String NULLABLE_ALLOF_WRAPPER = "nullable-allof-wrapper";
    /** A {@code oneOf}/{@code anyOf} arm that is nothing but {@code nullable: true}, to {@code {type: 'null'}}. */
    public static final String NULLABLE_UNION_ARM = "nullable-union-arm";
    /** A boolean {@code exclusiveMinimum}/{@code exclusiveMaximum}, to a number or removed. */
    public static final String EXCLUSIVE_BOUND = "exclusive-bound";
    /** {@code example}, to {@code examples}. */
    public static final String EXAMPLE = "example";
    /** {@code format: binary}, to {@code contentMediaType} or nothing. */
    public static final String FORMAT_BINARY = "format-binary";
    /** {@code format: byte} or {@code base64}, to {@code contentEncoding: base64}. */
    public static final String FORMAT_BASE64 = "format-base64";
    /** A root {@code x-webhooks}, to {@code webhooks}. */
    public static final String X_WEBHOOKS = "x-webhooks";

    /** Every rule, in the order the report lists them. */
    public static final List<String> ALL = List.of(NULLABLE_ALLOF, NULLABLE_TYPE, NULLABLE_REF,
        NULLABLE_ALLOF_WRAPPER, NULLABLE_UNION_ARM, EXCLUSIVE_BOUND, EXAMPLE, FORMAT_BINARY, FORMAT_BASE64, X_WEBHOOKS);

    private Rule() {}
  }

  /** What one upgrade collects as it goes. {@code rules} may be null. */
  private record Context(List<Note> notes, Map<String, Integer> rules) {
    void fired(String rule) {
      if (rules != null) rules.merge(rule, 1, Integer::sum);
    }
  }

  private OpenApi31Upgrader() {}

  /** Upgrades {@code document}, discarding notes. */
  public static Map<String, Object> upgrade(Map<String, Object> document) {
    return upgrade(document, null);
  }

  /**
   * Upgrades {@code document}. A document that is not 3.0.x is returned as it is, the same instance.
   *
   * @param notes receives a {@link Note} for each rewrite of the idiom and each {@code nullable} that could not be
   *     carried over; may be null
   */
  public static Map<String, Object> upgrade(Map<String, Object> document, List<Note> notes) {
    return upgrade(document, notes, null);
  }

  /**
   * Upgrades {@code document}, counting rule firings.
   *
   * @param notes as for {@link #upgrade(Map, List)}; may be null
   * @param rules incremented, by {@link Rule} id, each time a rule fires; may be null. A rule that never fires
   *     is not added, so seed it with {@link Rule#ALL} to see zeros.
   */
  public static Map<String, Object> upgrade(Map<String, Object> document, List<Note> notes, Map<String, Integer> rules) {
    if (document == null) return null;
    if (!(document.get("openapi") instanceof String version) || !version.startsWith("3.0")) return document;

    var root = new LinkedHashMap<>(document);
    root.put("openapi", TARGET_VERSION);
    return traverse(root, List.of(), new Context(notes == null ? new ArrayList<>() : notes, rules));
  }

  // -- traversal ---------------------------------------------------------------------------------

  /**
   * Scalar's traverse: children first, then the node itself. The one addition is {@link #rewriteNullableAllOf},
   * which has to run before the children so that the idiom's member is gone before anything visits it.
   */
  private static Map<String, Object> traverse(Map<String, Object> content, List<String> path, Context context) {
    var node = rewriteNullableAllOf(content, path, context).orElse(content);

    var result = new LinkedHashMap<String, Object>();
    node.forEach((key, value) -> {
      var childPath = append(path, key);
      result.put(key, switch (value) {
        case List<?> items -> {
          var copy = new ArrayList<>(items.size());
          for (int i = 0; i < items.size(); i++) {
            var item = items.get(i);
            copy.add(item instanceof Map<?, ?> ? traverse(asMap(item), append(childPath, Integer.toString(i)), context) : item);
          }
          yield copy;
        }
        case Map<?, ?> map -> traverse(asMap(map), childPath, context);
        case null, default -> value;
      });
    });
    return applyChanges(result, path, context);
  }

  // -- nullable allOf (not in Scalar) ------------------------------------------------------------

  /**
   * Rewrites every 3.0 spelling of a nullable {@code allOf} into the shape Scalar already upgrades,
   * {@code {...annotations, nullable: true, allOf: [X]}}, which {@link #applyChanges} then turns into
   * {@code anyOf: [X, {type: 'null'}]}. The {@code nullable} may be on the wrapper or in a member:
   *
   * <pre>
   * allOf: [X, {nullable: true, description: ...}]           1B: in a member
   * {type: object, nullable: true, allOf: [X]}               1A with a type on the wrapper (Redocly)
   * {nullable: true, allOf: [X, {description: ...}]}         1A with the prose in a member
   * </pre>
   *
   * <p>Scalar handles only an untyped wrapper over plain members. With a {@code type} on the wrapper its
   * typed-nullable rule writes {@code type: [object, 'null']} beside the {@code allOf}, which still rejects null
   * because X does; with {@code nullable} in a member it leaves the keyword behind, where 3.1 ignores it.
   *
   * <p>Members split into structural ones and markers (nothing but {@code nullable}, a plain {@code type},
   * annotations and extensions). Markers fold into the wrapper and their {@code type} is dropped: the structural
   * member already says what the value is. The wrapper may hold nothing but {@code allOf}, {@code nullable}, a
   * plain {@code type}, annotations and extensions. Annotations on the wrapper win over a member's, as they do in
   * the explorer: prose written on the position is about this use. The same goes for {@code nullable}.
   *
   * <p>A wrapper {@code type} is dropped when the one structural member is a {@code $ref}, so the branch is the
   * referenced type itself and generators reuse it; otherwise it moves into the non-null branch,
   * {@code {type, allOf: [...]}}, where it still constrains the members.
   *
   * <p>Left alone: several structural members with the {@code nullable} only in a member, which is composition
   * and says nothing about which member it qualifies; and an untyped wrapper with no markers, which is Scalar's
   * own 1A rule and needs nothing here.
   */
  private static Optional<Map<String, Object>> rewriteNullableAllOf(Map<String, Object> schema, List<String> path, Context context) {
    if (isInsideDataValue(path)) return Optional.empty();
    if (!(schema.get("allOf") instanceof List<?> allOf)) return Optional.empty();
    var type = optional(schema.get("type"), String.class);
    if (schema.containsKey("type") && type.isEmpty()) return Optional.empty();
    boolean wrapperOnly = schema.keySet().stream().allMatch(key -> switch (key) {
      case "allOf", "nullable", "type" -> true;
      default -> isAnnotationOrExtension(key);
    });
    if (!wrapperOnly) return Optional.empty();

    var structural = new ArrayList<Object>();
    var markers = new ArrayList<Map<String, Object>>();
    for (var member : allOf) {
      if (!(member instanceof Map<?, ?>)) return Optional.empty();
      var map = asMap(member);
      if (isMarker(map)) markers.add(map);
      else structural.add(map);
    }
    if (structural.isEmpty()) return Optional.empty();
    var wrapperNullable = optional(schema.get("nullable"), Boolean.class);
    // The last marker to declare it, as later members override earlier ones.
    var memberNullable = markers.stream()
        .flatMap(marker -> optional(marker.get("nullable"), Boolean.class).stream())
        .reduce((earlier, later) -> later);
    if (wrapperNullable.isEmpty() && memberNullable.isEmpty()) return Optional.empty();
    if (wrapperNullable.isEmpty() && structural.size() > 1) return Optional.empty();
    if (markers.isEmpty() && type.isEmpty()) return Optional.empty();
    boolean nullable = wrapperNullable.or(() -> memberNullable).orElseThrow();
    if (markers.isEmpty() && !nullable) return Optional.empty();

    var pointer = pointer(path);
    if (wrapperNullable.isPresent() && memberNullable.isPresent() && !wrapperNullable.equals(memberNullable)) {
      context.notes().add(new Note(pointer, Note.NULLABLE_DISPUTED, "the allOf wrapper says nullable: " + wrapperNullable.get()
          + " and a member says " + memberNullable.get() + "; the wrapper wins"));
    }

    var out = new LinkedHashMap<String, Object>();
    schema.forEach((key, value) -> {
      if (!key.equals("allOf") && !key.equals("nullable") && !(nullable && key.equals("type"))) out.put(key, value);
    });
    var own = new HashSet<>(out.keySet());
    own.add("type");
    for (var marker : markers) {
      marker.forEach((key, value) -> {
        if (!key.equals("nullable") && !own.contains(key)) out.put(key, value);
      });
    }

    List<Object> members = structural;
    boolean singleRef = structural.size() == 1 && asMap(structural.getFirst()).containsKey("$ref");
    if (nullable && type.isPresent() && !singleRef) members = list(map("type", type.get(), "allOf", structural));
    if (nullable) out.put("nullable", true);
    out.put("allOf", members);
    context.fired(Rule.NULLABLE_ALLOF);

    context.notes().add(new Note(pointer, Note.NULLABLE_ALLOF, nullable
        ? "nullable allOf rewritten as anyOf [member, {type: null}]"
        : "allOf member with nullable: false folded into the wrapper; not nullable"));
    return Optional.of(out);
  }

  /** A member that only annotates: {@code nullable}, at most a plain {@code type}, annotations and extensions. */
  private static boolean isMarker(Map<String, Object> member) {
    return member.entrySet().stream().allMatch(entry -> switch (entry.getKey()) {
      case "type" -> entry.getValue() instanceof String;
      case "nullable" -> true;
      default -> isAnnotationOrExtension(entry.getKey());
    });
  }

  // -- Scalar's rules ----------------------------------------------------------------------------

  private static Map<String, Object> applyChanges(Map<String, Object> schema, List<String> path, Context context) {
    // 0. Bail out inside data values (example, default, const, enum). These hold user data, not a schema.
    if (isInsideDataValue(path)) return schema;

    // 1. Handle nullable types.
    boolean nullableTrue = Boolean.TRUE.equals(schema.get("nullable"));
    if (nullableTrue && schema.containsKey("type")) {
      schema.put("type", list(schema.get("type"), "null"));
      schema.remove("nullable");
      context.fired(Rule.NULLABLE_TYPE);
    }
    // 1b. Handle nullable `$ref` patterns: `nullable: true` beside a `$ref`, or beside an `allOf` wrapping one.
    else if (nullableTrue) {
      if (schema.get("$ref") instanceof String ref) {
        var out = without(schema, "nullable", "$ref");
        out.put("anyOf", nullUnion(map("$ref", ref)));
        context.fired(Rule.NULLABLE_REF);
        return out;
      }
      if (schema.get("allOf") instanceof List<?> allOf) {
        var out = without(schema, "nullable", "allOf");
        // A single-member `allOf` unwraps so the union reads `anyOf: [<member>, {type: 'null'}]`.
        out.put("anyOf", nullUnion(allOf.size() == 1 ? allOf.getFirst() : map("allOf", allOf)));
        context.fired(Rule.NULLABLE_ALLOF_WRAPPER);
        return out;
      }
      // A union arm that says nothing but `nullable: true` is how some 3.0 exporters spell "or null".
      if (isUnionArm(path) && isNullableOnly(schema)) {
        schema.remove("nullable");
        schema.put("type", "null");
        context.fired(Rule.NULLABLE_UNION_ARM);
      } else {
        // Otherwise there is nothing for `nullable` to attach to, so leave the schema untouched.
        context.notes().add(new Note(pointer(path), Note.NULLABLE_IGNORED,
            "nullable: true with no type, $ref or allOf beside it; 3.1 ignores it"));
      }
    }

    // 2. Handle exclusiveMinimum and exclusiveMaximum.
    exclusiveBound(schema, "exclusiveMinimum", "minimum", context);
    exclusiveBound(schema, "exclusiveMaximum", "maximum", context);

    // 3. Handle examples. Skip inside an examples map, and where `example` is a member name.
    boolean insideExamplesMap = false;
    for (int i = 1; i < path.size() && !insideExamplesMap; i++) {
      insideExamplesMap = path.get(i).equals("examples") && !isNamedSchemaMap(path.subList(0, i));
    }
    if (schema.containsKey("example") && !insideExamplesMap && !isNamedSchemaMap(path)) {
      var example = schema.remove("example");
      schema.put("examples", isSchemaPath(path) ? list(example) : map("default", map("value", example)));
      context.fired(Rule.EXAMPLE);
    }

    // 4. Handle older formats.
    var type = schema.get("type");
    if ("string".equals(type) || (type instanceof List<?> types && types.contains("string"))) {
      var rest = without(schema, "format");
      switch (optional(schema.get("format"), String.class).orElse("")) {
        case "binary" -> {
          // Raw binary is outside JSON Schema's types, including nullable type unions.
          context.fired(Rule.FORMAT_BINARY);
          var binary = without(rest, "type");
          int size = path.size();
          boolean hasMediaType = size >= 3 && path.getLast().equals("schema") && path.get(size - 3).equals("content");
          if (hasMediaType) return binary;
          var out = map("contentMediaType", "application/octet-stream");
          out.putAll(binary);
          return out;
        }
        case "base64", "byte" -> {
          context.fired(Rule.FORMAT_BASE64);
          rest.put("contentEncoding", "base64");
          return rest;
        }
        default -> {}
      }
    }

    // 5. Handle x-webhooks, at the document root only.
    if (schema.containsKey("x-webhooks") && path.isEmpty()) {
      schema.put("webhooks", schema.remove("x-webhooks"));
      context.fired(Rule.X_WEBHOOKS);
    }
    return schema;
  }

  private static void exclusiveBound(Map<String, Object> schema, String exclusive, String bound, Context context) {
    if (Boolean.TRUE.equals(schema.get(exclusive)) && schema.containsKey(bound)) {
      schema.put(exclusive, schema.remove(bound));
      context.fired(Rule.EXCLUSIVE_BOUND);
    } else if (schema.get(exclusive) instanceof Boolean) {
      schema.remove(exclusive);
      context.fired(Rule.EXCLUSIVE_BOUND);
    }
  }

  // -- Scalar's path predicates ------------------------------------------------------------------

  // Segments whose value is a map of *named* subschemas.
  private static final Set<String> NAMED_SCHEMA_MAP_SEGMENTS = Set.of("properties", "patternProperties", "$defs", "definitions");
  // Keywords whose value is arbitrary data rather than a schema.
  private static final Set<String> DATA_KEYWORDS = Set.of("example", "default", "const", "enum");
  // Keywords that only describe a schema.
  private static final Set<String> ANNOTATION_KEYWORDS = Set.of(
      "title", "description", "deprecated", "default", "example", "examples", "externalDocs", "readOnly", "writeOnly");
  // From @scalar/helpers isSchemaPath.
  private static final Set<String> SCHEMA_SEGMENTS = Set.of(
      "properties", "items", "allOf", "anyOf", "oneOf", "not", "additionalProperties", "schema", "schemas");
  private static final Set<String> USER_KEYED_MAPS = Set.of(
      "paths", "webhooks", "responses", "content", "headers", "examples", "links", "encoding", "variables",
      "parameters", "requestBodies", "securitySchemes", "pathItems", "scopes");
  private static final Pattern INDEX = Pattern.compile("^\\d+$");

  private static boolean isAnnotationOrExtension(String key) {
    return ANNOTATION_KEYWORDS.contains(key) || key.startsWith("x-");
  }

  private static boolean isNamedSchemaMap(List<String> path) {
    if (path.isEmpty()) return false;
    var last = path.getLast();
    if (last.equals("schemas") && path.size() >= 2 && path.get(path.size() - 2).equals("components")) return true;
    return NAMED_SCHEMA_MAP_SEGMENTS.contains(last);
  }

  private static boolean isDefaultResponse(List<String> path, int index) {
    return path.get(index).equals("default") && index >= 1 && path.get(index - 1).equals("responses")
        && !isNamedSchemaMap(path.subList(0, index - 1));
  }

  private static boolean isInsideDataValue(List<String> path) {
    for (int index = 0; index < path.size(); index++) {
      var segment = path.get(index);
      if (DATA_KEYWORDS.contains(segment) && !isNamedSchemaMap(path.subList(0, index)) && !isDefaultResponse(path, index)) {
        return true;
      }
      if (segment.equals("value") && index >= 2 && path.get(index - 2).equals("examples")
          && !isNamedSchemaMap(path.subList(0, index - 2))) {
        return true;
      }
    }
    return false;
  }

  private static boolean isSchemaPath(List<String> path) {
    var segments = path.size() >= 2 && path.getFirst().equals("x-ext") ? path.subList(2, path.size()) : path;
    int userKeySegments = 0;
    for (var segment : segments) {
      if (userKeySegments > 0) {
        userKeySegments--;
        continue;
      }
      if (SCHEMA_SEGMENTS.contains(segment) || segment.endsWith("Schema")) return true;
      if (segment.equals("callbacks")) {
        userKeySegments = 2;
        continue;
      }
      if (USER_KEYED_MAPS.contains(segment)) userKeySegments = 1;
    }
    return false;
  }

  private static boolean isUnionArm(List<String> path) {
    if (path.size() < 2 || !isSchemaPath(path.subList(0, path.size() - 2))) return false;
    for (int index = 0; index < path.size(); index++) {
      var parent = path.subList(0, index);
      if (path.get(index).startsWith("x-") && isSchemaPath(parent) && !isNamedSchemaMap(parent)) return false;
    }
    var keyword = path.get(path.size() - 2);
    return (keyword.equals("oneOf") || keyword.equals("anyOf")) && INDEX.matcher(path.getLast()).matches();
  }

  private static boolean isNullableOnly(Map<String, Object> schema) {
    return schema.keySet().stream().allMatch(key -> key.equals("nullable") || isAnnotationOrExtension(key));
  }

  // -- helpers -----------------------------------------------------------------------------------

  private static List<Object> nullUnion(Object base) {
    return list(base, map("type", "null"));
  }

  /** A mutable map, in argument order. Unlike {@code Map.of}, values may be null. */
  private static Map<String, Object> map(Object... keysAndValues) {
    var out = new LinkedHashMap<String, Object>();
    for (int i = 0; i < keysAndValues.length; i += 2) out.put((String) keysAndValues[i], keysAndValues[i + 1]);
    return out;
  }

  /** A mutable list. Unlike {@code List.of}, items may be null ({@code example: null} is data). */
  private static List<Object> list(Object... items) {
    return new ArrayList<>(Arrays.asList(items));
  }

  private static Map<String, Object> without(Map<String, Object> map, String... keys) {
    var out = new LinkedHashMap<>(map);
    for (var key : keys) out.remove(key);
    return out;
  }

  private static List<String> append(List<String> path, String segment) {
    var out = new ArrayList<String>(path.size() + 1);
    out.addAll(path);
    out.add(segment);
    return out;
  }

  /** RFC 6901. */
  private static String pointer(List<String> path) {
    var out = new StringBuilder();
    for (var segment : path) out.append('/').append(segment.replace("~", "~0").replace("/", "~1"));
    return out.toString();
  }

  /** {@code value} if it is a {@code type}; an absent key and a JSON null are both empty. */
  private static <T> Optional<T> optional(Object value, Class<T> type) {
    return type.isInstance(value) ? Optional.of(type.cast(value)) : Optional.empty();
  }

  @SuppressWarnings("unchecked")
  private static Map<String, Object> asMap(Object value) {
    return (Map<String, Object>) value;
  }
}

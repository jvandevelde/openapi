package openapi.upgrade;

import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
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
 * {@code nullable} behind as a keyword 3.1 does not have, so the field silently stops being nullable.
 *
 * <p>This class has no dependencies. The document is a tree of {@code Map<String, Object>},
 * {@code List<Object>}, strings, numbers, booleans and nulls — what Jackson
 * ({@code mapper.readValue(json, Map.class)}) and SnakeYAML produce. Maps must not contain cycles
 * (a recursive YAML anchor does). The input is not modified; the result shares no maps or lists with it,
 * except lists nested directly inside lists, which Scalar does not traverse either.
 *
 * <p>Copy this one file into a project as it is.
 */
public final class OpenApi31Upgrader {

  /** The version written into upgraded documents, as Scalar does. */
  public static final String TARGET_VERSION = "3.1.1";

  /** Something the upgrade did, or could not do, at a place in the document. */
  public static final class Note {
    /** The two-item {@code allOf} idiom was rewritten. */
    public static final String NULLABLE_ALLOF = "nullable-allof";
    /** The wrapper and a member of the idiom disagree about {@code nullable}; the wrapper won. */
    public static final String NULLABLE_DISPUTED = "nullable-disputed";
    /**
     * {@code nullable: true} with nothing for it to attach to. It is left in place, where 3.1 ignores it, so the
     * position is no longer nullable.
     */
    public static final String NULLABLE_IGNORED = "nullable-ignored";

    /** A JSON Pointer into the upgraded document. */
    public final String path;
    public final String kind;
    public final String message;

    Note(String path, String kind, String message) {
      this.path = path;
      this.kind = kind;
      this.message = message;
    }

    @Override
    public String toString() {
      return kind + " at " + path + ": " + message;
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
    if (document == null) return null;
    Object version = document.get("openapi");
    if (!(version instanceof String) || !((String) version).startsWith("3.0")) return document;

    Map<String, Object> root = new LinkedHashMap<>(document);
    root.put("openapi", TARGET_VERSION);
    return traverse(root, new ArrayList<>(), notes == null ? new ArrayList<>() : notes);
  }

  // -- traversal ---------------------------------------------------------------------------------

  /**
   * Scalar's traverse: children first, then the node itself. The one addition is {@link #rewriteNullableAllOf},
   * which has to run before the children so that the idiom's member is gone before anything visits it.
   */
  private static Map<String, Object> traverse(Map<String, Object> content, List<String> path, List<Note> notes) {
    Map<String, Object> node = content;
    Map<String, Object> rewritten = rewriteNullableAllOf(content, path, notes);
    if (rewritten != null) node = rewritten;

    Map<String, Object> result = new LinkedHashMap<>();
    for (Map.Entry<String, Object> entry : node.entrySet()) {
      String key = entry.getKey();
      Object value = entry.getValue();
      List<String> childPath = append(path, key);
      if (value instanceof List) {
        List<?> items = (List<?>) value;
        List<Object> copy = new ArrayList<>(items.size());
        for (int i = 0; i < items.size(); i++) {
          Object item = items.get(i);
          copy.add(item instanceof Map ? traverse(asMap(item), append(childPath, Integer.toString(i)), notes) : item);
        }
        result.put(key, copy);
      } else if (value instanceof Map) {
        result.put(key, traverse(asMap(value), childPath, notes));
      } else {
        result.put(key, value);
      }
    }
    return applyChanges(result, path, notes);
  }

  // -- the two-item allOf (not in Scalar) --------------------------------------------------------

  /**
   * Rewrites {@code allOf: [X, {nullable: true, ...annotations}]} into the shape Scalar already upgrades,
   * {@code {...annotations, nullable: true, allOf: [X]}}, which {@link #applyChanges} then turns into
   * {@code anyOf: [X, {type: 'null'}]}.
   *
   * <p>Only exactly that shape: one structural member, every other member a marker (nothing but
   * {@code nullable}, a {@code type}, annotations and extensions), at least one marker saying
   * {@code nullable}, and nothing on the wrapper but annotations, extensions and {@code nullable}. Two
   * structural members are real composition and are left alone. A marker's {@code type} is dropped: the
   * referenced schema already says what the value is.
   *
   * <p>Annotations on the wrapper win over a member's, as they do in the explorer: prose written on the
   * position is about this use. The same goes for {@code nullable}.
   */
  private static Map<String, Object> rewriteNullableAllOf(Map<String, Object> schema, List<String> path, List<Note> notes) {
    if (isInsideDataValue(path)) return null;
    Object allOf = schema.get("allOf");
    if (!(allOf instanceof List)) return null;
    for (String key : schema.keySet()) {
      if (!key.equals("allOf") && !key.equals("nullable") && !ANNOTATION_KEYWORDS.contains(key) && !key.startsWith("x-")) {
        return null;
      }
    }

    Map<String, Object> structural = null;
    List<Map<String, Object>> markers = new ArrayList<>();
    for (Object member : (List<?>) allOf) {
      if (!(member instanceof Map)) return null;
      Map<String, Object> map = asMap(member);
      if (isMarker(map)) {
        markers.add(map);
      } else if (structural == null) {
        structural = map;
      } else {
        return null;
      }
    }
    if (structural == null) return null;
    Boolean memberNullable = null;
    for (Map<String, Object> marker : markers) {
      if (marker.get("nullable") instanceof Boolean) memberNullable = (Boolean) marker.get("nullable");
    }
    if (memberNullable == null) return null;

    String pointer = pointer(path);
    boolean nullable = memberNullable;
    if (schema.get("nullable") instanceof Boolean) {
      nullable = (Boolean) schema.get("nullable");
      if (nullable != memberNullable) {
        notes.add(new Note(pointer, Note.NULLABLE_DISPUTED,
            "the allOf wrapper says nullable: " + nullable + " and a member says " + memberNullable + "; the wrapper wins"));
      }
    }

    Map<String, Object> out = new LinkedHashMap<>();
    for (Map.Entry<String, Object> entry : schema.entrySet()) {
      if (!entry.getKey().equals("allOf") && !entry.getKey().equals("nullable")) out.put(entry.getKey(), entry.getValue());
    }
    Set<String> own = new LinkedHashSet<>(out.keySet());
    for (Map<String, Object> marker : markers) {
      for (Map.Entry<String, Object> entry : marker.entrySet()) {
        String key = entry.getKey();
        if (key.equals("nullable") || key.equals("type") || own.contains(key)) continue;
        out.put(key, entry.getValue());
      }
    }
    if (nullable) out.put("nullable", true);
    List<Object> single = new ArrayList<>();
    single.add(structural);
    out.put("allOf", single);

    notes.add(new Note(pointer, Note.NULLABLE_ALLOF, nullable
        ? "allOf with a nullable member rewritten as anyOf [member, {type: null}]"
        : "allOf member with nullable: false folded into the wrapper; not nullable"));
    return out;
  }

  /** A member that only annotates: {@code nullable}, at most a plain {@code type}, annotations and extensions. */
  private static boolean isMarker(Map<String, Object> member) {
    for (Map.Entry<String, Object> entry : member.entrySet()) {
      String key = entry.getKey();
      if (key.equals("type")) {
        if (!(entry.getValue() instanceof String)) return false;
      } else if (!key.equals("nullable") && !ANNOTATION_KEYWORDS.contains(key) && !key.startsWith("x-")) {
        return false;
      }
    }
    return true;
  }

  // -- Scalar's rules ----------------------------------------------------------------------------

  private static Map<String, Object> applyChanges(Map<String, Object> schema, List<String> path, List<Note> notes) {
    // 0. Bail out inside data values (example, default, const, enum). These hold user data, not a schema.
    if (isInsideDataValue(path)) return schema;

    // 1. Handle nullable types.
    if (schema.containsKey("type") && Boolean.TRUE.equals(schema.get("nullable"))) {
      List<Object> type = new ArrayList<>();
      type.add(schema.get("type"));
      type.add("null");
      schema.put("type", type);
      schema.remove("nullable");
    }
    // 1b. Handle nullable `$ref` patterns: `nullable: true` beside a `$ref`, or beside an `allOf` wrapping one.
    else if (Boolean.TRUE.equals(schema.get("nullable")) && !schema.containsKey("type")) {
      if (schema.get("$ref") instanceof String) {
        Map<String, Object> out = without(schema, "nullable", "$ref");
        Map<String, Object> ref = new LinkedHashMap<>();
        ref.put("$ref", schema.get("$ref"));
        out.put("anyOf", nullUnion(ref));
        return out;
      }
      if (schema.get("allOf") instanceof List) {
        List<?> allOf = (List<?>) schema.get("allOf");
        Map<String, Object> out = without(schema, "nullable", "allOf");
        // A single-member `allOf` unwraps so the union reads `anyOf: [<member>, {type: 'null'}]`.
        Object base = allOf;
        if (allOf.size() == 1) {
          base = allOf.get(0);
        } else {
          Map<String, Object> wrapped = new LinkedHashMap<>();
          wrapped.put("allOf", allOf);
          base = wrapped;
        }
        out.put("anyOf", nullUnion(base));
        return out;
      }
      // A union arm that says nothing but `nullable: true` is how some 3.0 exporters spell "or null".
      if (isUnionArm(path) && isNullableOnly(schema)) {
        schema.remove("nullable");
        schema.put("type", "null");
      } else {
        // Otherwise there is nothing for `nullable` to attach to, so leave the schema untouched.
        notes.add(new Note(pointer(path), Note.NULLABLE_IGNORED,
            "nullable: true with no type, $ref or allOf beside it; 3.1 ignores it"));
      }
    }

    // 2. Handle exclusiveMinimum and exclusiveMaximum.
    if (Boolean.TRUE.equals(schema.get("exclusiveMinimum")) && schema.containsKey("minimum")) {
      schema.put("exclusiveMinimum", schema.get("minimum"));
      schema.remove("minimum");
    } else if (schema.get("exclusiveMinimum") instanceof Boolean) {
      schema.remove("exclusiveMinimum");
    }
    if (Boolean.TRUE.equals(schema.get("exclusiveMaximum")) && schema.containsKey("maximum")) {
      schema.put("exclusiveMaximum", schema.get("maximum"));
      schema.remove("maximum");
    } else if (schema.get("exclusiveMaximum") instanceof Boolean) {
      schema.remove("exclusiveMaximum");
    }

    // 3. Handle examples. Skip inside an examples map, and where `example` is a member name.
    boolean insideExamplesMap = false;
    for (int i = 1; i < path.size(); i++) {
      if (path.get(i).equals("examples") && !isNamedSchemaMap(path.subList(0, i))) {
        insideExamplesMap = true;
        break;
      }
    }
    if (schema.containsKey("example") && !insideExamplesMap && !isNamedSchemaMap(path)) {
      Object example = schema.get("example");
      if (isSchemaPath(path)) {
        List<Object> examples = new ArrayList<>();
        examples.add(example);
        schema.put("examples", examples);
      } else {
        Map<String, Object> value = new LinkedHashMap<>();
        value.put("value", example);
        Map<String, Object> examples = new LinkedHashMap<>();
        examples.put("default", value);
        schema.put("examples", examples);
      }
      schema.remove("example");
    }

    // 4. Handle older formats.
    Object type = schema.get("type");
    if ("string".equals(type) || (type instanceof List && ((List<?>) type).contains("string"))) {
      Map<String, Object> rest = without(schema, "format");
      if ("binary".equals(schema.get("format"))) {
        // Raw binary is outside JSON Schema's types, including nullable type unions.
        Map<String, Object> binary = without(rest, "type");
        int size = path.size();
        boolean hasMediaType = size >= 3 && path.get(size - 1).equals("schema") && path.get(size - 3).equals("content");
        if (hasMediaType) return binary;
        Map<String, Object> out = new LinkedHashMap<>();
        out.put("contentMediaType", "application/octet-stream");
        out.putAll(binary);
        return out;
      }
      if ("base64".equals(schema.get("format")) || "byte".equals(schema.get("format"))) {
        rest.put("contentEncoding", "base64");
        return rest;
      }
    }

    // 5. Handle x-webhooks, at the document root only.
    if (schema.containsKey("x-webhooks") && path.isEmpty()) {
      schema.put("webhooks", schema.get("x-webhooks"));
      schema.remove("x-webhooks");
    }
    return schema;
  }

  // -- Scalar's path predicates ------------------------------------------------------------------

  // Segments whose value is a map of *named* subschemas.
  private static final Set<String> NAMED_SCHEMA_MAP_SEGMENTS = setOf("properties", "patternProperties", "$defs", "definitions");
  // Keywords whose value is arbitrary data rather than a schema.
  private static final Set<String> DATA_KEYWORDS = setOf("example", "default", "const", "enum");
  // Keywords that only describe a schema.
  private static final Set<String> ANNOTATION_KEYWORDS = setOf(
      "title", "description", "deprecated", "default", "example", "examples", "externalDocs", "readOnly", "writeOnly");
  // From @scalar/helpers isSchemaPath.
  private static final Set<String> SCHEMA_SEGMENTS = setOf(
      "properties", "items", "allOf", "anyOf", "oneOf", "not", "additionalProperties", "schema", "schemas");
  private static final Set<String> USER_KEYED_MAPS = setOf(
      "paths", "webhooks", "responses", "content", "headers", "examples", "links", "encoding", "variables",
      "parameters", "requestBodies", "securitySchemes", "pathItems", "scopes");
  private static final Pattern INDEX = Pattern.compile("^\\d+$");

  private static boolean isNamedSchemaMap(List<String> path) {
    if (path.isEmpty()) return false;
    String last = path.get(path.size() - 1);
    if (last.equals("schemas") && path.size() >= 2 && path.get(path.size() - 2).equals("components")) return true;
    return NAMED_SCHEMA_MAP_SEGMENTS.contains(last);
  }

  private static boolean isDefaultResponse(List<String> path, int index) {
    return path.get(index).equals("default") && index >= 1 && path.get(index - 1).equals("responses")
        && !isNamedSchemaMap(path.subList(0, index - 1));
  }

  private static boolean isInsideDataValue(List<String> path) {
    for (int index = 0; index < path.size(); index++) {
      String segment = path.get(index);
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
    List<String> segments = path.size() >= 2 && path.get(0).equals("x-ext") ? path.subList(2, path.size()) : path;
    int userKeySegments = 0;
    for (String segment : segments) {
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
      List<String> parent = path.subList(0, index);
      if (path.get(index).startsWith("x-") && isSchemaPath(parent) && !isNamedSchemaMap(parent)) return false;
    }
    String keyword = path.get(path.size() - 2);
    String index = path.get(path.size() - 1);
    return (keyword.equals("oneOf") || keyword.equals("anyOf")) && INDEX.matcher(index).matches();
  }

  private static boolean isNullableOnly(Map<String, Object> schema) {
    for (String key : schema.keySet()) {
      if (!key.equals("nullable") && !ANNOTATION_KEYWORDS.contains(key) && !key.startsWith("x-")) return false;
    }
    return true;
  }

  // -- helpers -----------------------------------------------------------------------------------

  private static List<Object> nullUnion(Object base) {
    Map<String, Object> nullType = new LinkedHashMap<>();
    nullType.put("type", "null");
    List<Object> anyOf = new ArrayList<>();
    anyOf.add(base);
    anyOf.add(nullType);
    return anyOf;
  }

  private static Map<String, Object> without(Map<String, Object> map, String... keys) {
    Map<String, Object> out = new LinkedHashMap<>(map);
    for (String key : keys) out.remove(key);
    return out;
  }

  private static List<String> append(List<String> path, String segment) {
    List<String> out = new ArrayList<>(path.size() + 1);
    out.addAll(path);
    out.add(segment);
    return out;
  }

  /** RFC 6901. */
  private static String pointer(List<String> path) {
    StringBuilder out = new StringBuilder();
    for (String segment : path) out.append('/').append(segment.replace("~", "~0").replace("/", "~1"));
    return out.toString();
  }

  @SuppressWarnings("unchecked")
  private static Map<String, Object> asMap(Object value) {
    return (Map<String, Object>) value;
  }

  private static Set<String> setOf(String... values) {
    Set<String> set = new LinkedHashSet<>();
    Collections.addAll(set, values);
    return Collections.unmodifiableSet(set);
  }
}

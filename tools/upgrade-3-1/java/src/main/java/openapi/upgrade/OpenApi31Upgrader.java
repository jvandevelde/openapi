package openapi.upgrade;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.function.Consumer;
import java.util.regex.Pattern;

/**
 * Upgrades an OpenAPI 3.0.x document to 3.1.1, carrying every schema the author marked nullable into a 3.1 schema
 * that accepts {@code null}, and checks that it did.
 *
 * <p>Built on Scalar's {@code upgradeFromThreeToThreeOne} ({@code @scalar/openapi-upgrader} 0.4.6), rule for
 * rule. Scalar follows the letter of 3.0.3, where {@code nullable} only adds {@code null} to a sibling
 * {@code type}; this follows what the author meant. So an {@code enum} gets {@code null} when the schema becomes
 * nullable, {@code x-nullable} is read as {@code nullable}, an {@code example} beside a nullable {@code $ref}
 * becomes {@code examples} like everywhere else, and a {@code nullable} with nothing to attach to is removed with
 * a note. And one rule Scalar does not have: the two-item {@code allOf} that 3.0 documents use to make a
 * referenced schema nullable,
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
 * <p>Every upgrade ends with {@link #checkNullable}: each schema the 3.0 document marked nullable must accept
 * {@code null} in the result, by JSON Schema's rules. It also checks a document another tool upgraded.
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
   * @param path a JSON Pointer to the schema the note is about: the same place in the input and the output, except
   *     an {@code x-nullable} in an {@code allOf} member that the nullable {@code allOf} rule folds away
   * @param kind a {@link Rule} id for a rewrite that rule made, or {@link #NULLABLE_DISPUTED},
   *     {@link #NULLABLE_IGNORED} or {@link #NULLABLE_LOST}
   */
  public record Note(String path, String kind, String message) {
    /** A nullable {@code allOf} was rewritten; the same id as {@link Rule#NULLABLE_ALLOF}. */
    public static final String NULLABLE_ALLOF = "nullable-allof";
    /** The wrapper and a member of the idiom disagree about {@code nullable}; the wrapper won. */
    public static final String NULLABLE_DISPUTED = "nullable-disputed";
    /**
     * {@code nullable: true} with nothing for it to attach to, such as a member of an {@code allOf} with several
     * structural members. It has no effect in 3.0.3 or 3.1 and is removed; where {@code null} belongs is for a
     * person to say.
     */
    public static final String NULLABLE_IGNORED = "nullable-ignored";
    /**
     * The 3.0 document marks this schema nullable and the 3.1 schema rejects {@code null}: found by
     * {@link #checkNullable}.
     */
    public static final String NULLABLE_LOST = "nullable-lost";
    /** The kinds a check fails on: nullable intent that did not survive the upgrade. */
    public static final Set<String> PROBLEMS = Set.of(NULLABLE_IGNORED, NULLABLE_LOST);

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
    /** Ours: {@code x-nullable}, read as {@code nullable} where there is none, and removed. */
    public static final String X_NULLABLE = "x-nullable";
    /** {@code nullable: true} beside a {@code type}, to {@code type: [X, 'null']}. */
    public static final String NULLABLE_TYPE = "nullable-type";
    /** Ours: {@code null} added to the {@code enum} of a nullable schema, which would otherwise reject it. */
    public static final String NULLABLE_ENUM = "nullable-enum";
    /** {@code nullable: true} beside a bare {@code $ref}, to {@code anyOf: [$ref, null]}. */
    public static final String NULLABLE_REF = "nullable-ref";
    /** {@code nullable: true} beside an untyped {@code allOf}, to {@code anyOf: [..., null]}. */
    public static final String NULLABLE_ALLOF_WRAPPER = "nullable-allof-wrapper";
    /** A {@code oneOf}/{@code anyOf} arm that is nothing but {@code nullable: true}, to {@code {type: 'null'}}. */
    public static final String NULLABLE_UNION_ARM = "nullable-union-arm";
    /** A boolean {@code exclusiveMinimum}/{@code exclusiveMaximum}, to a number or removed. */
    public static final String EXCLUSIVE_BOUND = "exclusive-bound";
    /** {@code example}, to {@code examples}; beside a nullable {@code $ref} too, which Scalar skips. */
    public static final String EXAMPLE = "example";
    /** {@code format: binary}, to {@code contentMediaType} or nothing. */
    public static final String FORMAT_BINARY = "format-binary";
    /** {@code format: byte} or {@code base64}, to {@code contentEncoding: base64}. */
    public static final String FORMAT_BASE64 = "format-base64";
    /** A root {@code x-webhooks}, to {@code webhooks}. */
    public static final String X_WEBHOOKS = "x-webhooks";

    /** Every rule, in the order the report lists them. */
    public static final List<String> ALL = List.of(NULLABLE_ALLOF, X_NULLABLE, NULLABLE_TYPE, NULLABLE_ENUM,
        NULLABLE_REF, NULLABLE_ALLOF_WRAPPER, NULLABLE_UNION_ARM, EXCLUSIVE_BOUND, EXAMPLE, FORMAT_BINARY,
        FORMAT_BASE64, X_WEBHOOKS);

    private Rule() {}
  }

  /** What one upgrade collects as it goes. {@code rules} may be null. */
  private record Context(List<Note> notes, Map<String, Integer> rules) {
    /** Counts a firing of {@code rule} and notes it, with the rule id as the note's kind. */
    void fired(String rule, List<String> path, String message) {
      if (rules != null) rules.merge(rule, 1, Integer::sum);
      notes.add(new Note(pointer(path), rule, message));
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
   * @param notes receives a {@link Note} for each rewrite, each {@code nullable} that could not be carried over,
   *     and each nullable schema the result rejects {@code null} at ({@link Note#PROBLEMS} are the last two); may be
   *     null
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

    var context = new Context(notes == null ? new ArrayList<>() : notes, rules);
    var root = readXNullable(document, List.of(), context);
    root.put("openapi", TARGET_VERSION);
    var upgraded = traverse(root, List.of(), context);
    context.notes().addAll(checkNullable(document, upgraded));
    return upgraded;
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

  // -- x-nullable (not in Scalar) ----------------------------------------------------------------

  /**
   * A copy of {@code node} with every schema's {@code x-nullable} read as {@code nullable}, so the rules after it
   * see one keyword. {@code x-nullable: true} becomes {@code nullable: true} in its place when there is no
   * {@code nullable}; {@code x-nullable: false} goes, as does any {@code x-nullable} beside a {@code nullable},
   * which wins (with a {@link Note#NULLABLE_DISPUTED} note when they disagree). Swagger 2 converters and some
   * generators write it; 3.0 and 3.1 both ignore it.
   */
  private static Map<String, Object> readXNullable(Map<String, Object> node, List<String> path, Context context) {
    boolean schema = isSchemaPath(path) && !isInsideDataValue(path) && !isNamedSchemaMap(path);
    var out = new LinkedHashMap<String, Object>();
    node.forEach((key, value) -> {
      var childPath = append(path, key);
      if (schema && key.equals("x-nullable") && value instanceof Boolean xNullable) {
        if (node.get("nullable") instanceof Boolean nullable) {
          if (!nullable.equals(xNullable)) {
            context.notes().add(new Note(pointer(path), Note.NULLABLE_DISPUTED,
                "nullable: " + nullable + " and x-nullable: " + xNullable + " disagree; nullable wins"));
          }
          context.fired(Rule.X_NULLABLE, path, "x-nullable removed beside nullable");
        } else if (xNullable) {
          out.put("nullable", true);
          context.fired(Rule.X_NULLABLE, path, "x-nullable: true read as nullable: true");
        } else {
          context.fired(Rule.X_NULLABLE, path, "x-nullable: false removed");
        }
        return;
      }
      out.put(key, switch (value) {
        case List<?> items -> {
          var copy = new ArrayList<>(items.size());
          for (int i = 0; i < items.size(); i++) {
            var item = items.get(i);
            copy.add(item instanceof Map<?, ?> ? readXNullable(asMap(item), append(childPath, Integer.toString(i)), context) : item);
          }
          yield copy;
        }
        case Map<?, ?> map -> readXNullable(asMap(map), childPath, context);
        case null, default -> value;
      });
    });
    return out;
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
    var found = idiom(schema);
    if (found.isEmpty()) return Optional.empty();
    var idiom = found.get();
    var structural = idiom.structural();
    var markers = idiom.markers();
    var wrapperNullable = idiom.wrapperNullable();
    var memberNullable = idiom.memberNullable();
    var type = idiom.type();
    boolean nullable = idiom.nullable();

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
    context.fired(Rule.NULLABLE_ALLOF, path, nullable
        ? "nullable allOf rewritten as anyOf [member, {type: null}]"
        : "allOf member with nullable: false folded into the wrapper; not nullable");
    return Optional.of(out);
  }

  /** A nullable {@code allOf} the rule rewrites: its members split, and what each side says about nullable. */
  private record Idiom(List<Object> structural, List<Map<String, Object>> markers, Optional<Boolean> wrapperNullable,
      Optional<Boolean> memberNullable, Optional<String> type, boolean nullable) {}

  /** The nullable {@code allOf} in {@code schema}, if the rule rewrites it. Shared with {@link #checkNullable}. */
  private static Optional<Idiom> idiom(Map<String, Object> schema) {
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
    var wrapperNullable = nullableOf(schema);
    // The last marker to declare it, as later members override earlier ones.
    var memberNullable = markers.stream()
        .flatMap(marker -> nullableOf(marker).stream())
        .reduce((earlier, later) -> later);
    if (wrapperNullable.isEmpty() && memberNullable.isEmpty()) return Optional.empty();
    if (wrapperNullable.isEmpty() && structural.size() > 1) return Optional.empty();
    if (markers.isEmpty() && type.isEmpty()) return Optional.empty();
    boolean nullable = wrapperNullable.or(() -> memberNullable).orElseThrow();
    if (markers.isEmpty() && !nullable) return Optional.empty();
    return Optional.of(new Idiom(structural, markers, wrapperNullable, memberNullable, type, nullable));
  }

  /** {@code nullable}, or else {@code x-nullable}: what a 3.0 schema says. */
  private static Optional<Boolean> nullableOf(Map<String, Object> schema) {
    return optional(schema.get("nullable"), Boolean.class).or(() -> optional(schema.get("x-nullable"), Boolean.class));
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

    // 1. Handle nullable types. An `enum` gets `null` too, or it still rejects it (not in Scalar).
    boolean nullableTrue = Boolean.TRUE.equals(schema.get("nullable"));
    if (nullableTrue && schema.containsKey("type")) {
      schema.put("type", list(schema.get("type"), "null"));
      schema.remove("nullable");
      context.fired(Rule.NULLABLE_TYPE, path, "nullable: true moved into type as 'null'");
      if (schema.get("enum") instanceof List<?> values && !values.contains(null)) {
        schema.put("enum", withNull(values));
        context.fired(Rule.NULLABLE_ENUM, path, "null added to enum, which would otherwise reject it");
      }
    }
    // 1b. Handle nullable `$ref` patterns: `nullable: true` beside a `$ref`, or beside an `allOf` wrapping one.
    // Scalar returns here, so the steps below miss these schemas; they carry on (not in Scalar).
    else if (nullableTrue) {
      if (schema.get("$ref") instanceof String ref) {
        var out = without(schema, "nullable", "$ref");
        out.put("anyOf", nullUnion(map("$ref", ref)));
        context.fired(Rule.NULLABLE_REF, path, "nullable $ref rewritten as anyOf [$ref, {type: null}]");
        schema = out;
      } else if (schema.get("allOf") instanceof List<?> allOf) {
        var out = without(schema, "nullable", "allOf");
        // A single-member `allOf` unwraps so the union reads `anyOf: [<member>, {type: 'null'}]`.
        out.put("anyOf", nullUnion(allOf.size() == 1 ? allOf.getFirst() : map("allOf", allOf)));
        context.fired(Rule.NULLABLE_ALLOF_WRAPPER, path, "nullable allOf rewritten as anyOf [..., {type: null}]");
        schema = out;
      }
      // A union arm that says nothing but `nullable: true` is how some 3.0 exporters spell "or null".
      else if (isUnionArm(path) && isNullableOnly(schema)) {
        schema.remove("nullable");
        schema.put("type", "null");
        context.fired(Rule.NULLABLE_UNION_ARM, path, "union arm with only nullable: true rewritten as {type: null}");
      }
      // An untyped `enum`: the list is the whole constraint, so `null` goes into it (not in Scalar).
      else if (schema.get("enum") instanceof List<?> values) {
        schema.remove("nullable");
        if (values.contains(null)) {
          context.fired(Rule.NULLABLE_ENUM, path, "nullable: true removed; enum already lists null");
        } else {
          schema.put("enum", withNull(values));
          context.fired(Rule.NULLABLE_ENUM, path, "nullable: true read as null added to enum");
        }
      } else {
        // Otherwise there is nothing for `nullable` to attach to. It has no effect in 3.0.3 (no `type` beside
        // it) or in 3.1 (an unknown keyword), so it goes; the note says the intent needs a person (not in Scalar).
        schema.remove("nullable");
        context.notes().add(new Note(pointer(path), Note.NULLABLE_IGNORED,
            "nullable: true with no type, $ref or allOf beside it removed; it has no effect, so say where null belongs by hand"));
      }
    }

    // 2. Handle exclusiveMinimum and exclusiveMaximum.
    exclusiveBound(schema, "exclusiveMinimum", "minimum", path, context);
    exclusiveBound(schema, "exclusiveMaximum", "maximum", path, context);

    // 3. Handle examples. Skip inside an examples map, and where `example` is a member name.
    boolean insideExamplesMap = false;
    for (int i = 1; i < path.size() && !insideExamplesMap; i++) {
      insideExamplesMap = path.get(i).equals("examples") && !isNamedSchemaMap(path.subList(0, i));
    }
    if (schema.containsKey("example") && !insideExamplesMap && !isNamedSchemaMap(path)) {
      var example = schema.remove("example");
      boolean inSchema = isSchemaPath(path);
      schema.put("examples", inSchema ? list(example) : map("default", map("value", example)));
      context.fired(Rule.EXAMPLE, path, inSchema ? "example rewritten as examples: [example]" : "example rewritten as examples.default.value");
    }

    // 4. Handle older formats.
    var type = schema.get("type");
    if ("string".equals(type) || (type instanceof List<?> types && types.contains("string"))) {
      var rest = without(schema, "format");
      switch (optional(schema.get("format"), String.class).orElse("")) {
        case "binary" -> {
          // Raw binary is outside JSON Schema's types, including nullable type unions.
          var binary = without(rest, "type");
          int size = path.size();
          boolean hasMediaType = size >= 3 && path.getLast().equals("schema") && path.get(size - 3).equals("content");
          context.fired(Rule.FORMAT_BINARY, path, hasMediaType
              ? "type: string, format: binary removed; the media type says what the bytes are"
              : "type: string, format: binary rewritten as contentMediaType: application/octet-stream");
          if (hasMediaType) return binary;
          var out = map("contentMediaType", "application/octet-stream");
          out.putAll(binary);
          return out;
        }
        case "base64", "byte" -> {
          context.fired(Rule.FORMAT_BASE64, path, "format: " + schema.get("format") + " rewritten as contentEncoding: base64");
          rest.put("contentEncoding", "base64");
          return rest;
        }
        default -> {}
      }
    }

    // 5. Handle x-webhooks, at the document root only.
    if (schema.containsKey("x-webhooks") && path.isEmpty()) {
      schema.put("webhooks", schema.remove("x-webhooks"));
      context.fired(Rule.X_WEBHOOKS, path, "x-webhooks renamed webhooks");
    }
    return schema;
  }

  private static void exclusiveBound(Map<String, Object> schema, String exclusive, String bound, List<String> path, Context context) {
    if (Boolean.TRUE.equals(schema.get(exclusive)) && schema.containsKey(bound)) {
      schema.put(exclusive, schema.remove(bound));
      context.fired(Rule.EXCLUSIVE_BOUND, path, exclusive + ": true rewritten as " + exclusive + " with the " + bound + "'s value");
    } else if (schema.get(exclusive) instanceof Boolean flag) {
      schema.remove(exclusive);
      context.fired(Rule.EXCLUSIVE_BOUND, path, exclusive + ": " + flag + " removed" + (flag ? " (no " + bound + " beside it)" : ""));
    }
  }

  // -- the nullable check (not in Scalar) --------------------------------------------------------

  /**
   * Checks {@code upgraded} (3.1) against {@code original} (3.0): every schema the 3.0 document marks nullable
   * must accept {@code null} in the 3.1 one, by JSON Schema's rules ({@code type}, {@code enum}, {@code const},
   * {@code $ref}, {@code allOf}, {@code anyOf}, {@code oneOf}, {@code not}). A schema is marked nullable when it says
   * {@code nullable: true} (or {@code x-nullable: true} with no {@code nullable}), or when it is a nullable
   * {@code allOf} the rule rewrites. This is the author's intent, as this upgrader reads it: 3.0.3 itself makes
   * {@code nullable} add {@code null} to a sibling {@code type} only, so by its letter several of these, such as a
   * nullable {@code enum} or a nullable member of an {@code allOf}, never accepted {@code null}. {@link #upgrade} runs this on its own result; it works on any upgrader's.
   *
   * @return a {@link Note#NULLABLE_LOST} note at each schema that lost it, at its place in {@code upgraded}
   */
  public static List<Note> checkNullable(Map<String, Object> original, Map<String, Object> upgraded) {
    var lost = new ArrayList<Note>();
    if (original == null || upgraded == null) return lost;
    // The only rule that moves schemas: a root x-webhooks becomes webhooks.
    boolean webhooksMoved = original.containsKey("x-webhooks") && !upgraded.containsKey("x-webhooks");
    nullableSchemas(original, List.of(), path -> {
      var at = path;
      if (webhooksMoved && at.getFirst().equals("x-webhooks")) {
        at = new ArrayList<>(at);
        at.set(0, "webhooks");
      }
      var node = resolve(upgraded, at);
      if (node == MISSING) {
        lost.add(new Note(pointer(at), Note.NULLABLE_LOST, "marked nullable in 3.0, and missing from the upgraded document"));
      } else if (!acceptsNull(node, upgraded, new HashSet<>())) {
        lost.add(new Note(pointer(at), Note.NULLABLE_LOST, "marked nullable in 3.0, and the 3.1 schema rejects null"));
      }
    });
    return lost;
  }

  /** Calls {@code found} with the path of each schema in {@code node} that 3.0 marks nullable. */
  private static void nullableSchemas(Map<String, Object> node, List<String> path, Consumer<List<String>> found) {
    // The members a nullable allOf folds into its wrapper, which they no longer exist apart from.
    List<Map<String, Object>> folded = List.of();
    if (isSchemaPath(path) && !isInsideDataValue(path) && !isNamedSchemaMap(path)) {
      var declared = nullableOf(node);
      var idiom = idiom(node);
      if (declared.orElse(false) || (idiom.isPresent() && idiom.get().nullable())) found.accept(path);
      if (idiom.isPresent()) folded = idiom.get().markers();
    }
    for (var entry : node.entrySet()) {
      var childPath = append(path, entry.getKey());
      if (entry.getValue() instanceof Map<?, ?> map) {
        nullableSchemas(asMap(map), childPath, found);
      } else if (entry.getValue() instanceof List<?> items) {
        for (int i = 0; i < items.size(); i++) {
          var item = items.get(i);
          if (item instanceof Map<?, ?> map && !(entry.getKey().equals("allOf") && containsSame(folded, map))) {
            nullableSchemas(asMap(map), append(childPath, Integer.toString(i)), found);
          }
        }
      }
    }
  }

  /** Whether a 3.1 schema accepts {@code null}. A {@code $ref} outside the document, or in a cycle, counts as yes. */
  private static boolean acceptsNull(Object schema, Map<String, Object> root, Set<String> following) {
    if (schema instanceof Boolean accepts) return accepts;
    if (!(schema instanceof Map<?, ?>)) return true;
    var map = asMap(schema);
    if (map.get("$ref") instanceof String ref && ref.startsWith("#") && following.add(ref)) {
      var target = resolve(root, parsePointer(ref.substring(1)));
      boolean accepts = target == MISSING || acceptsNull(target, root, following);
      following.remove(ref);
      if (!accepts) return false;
    }
    var type = map.get("type");
    if (type instanceof String name && !name.equals("null")) return false;
    if (type instanceof List<?> types && !types.contains("null")) return false;
    if (map.get("enum") instanceof List<?> values && !values.contains(null)) return false;
    if (map.containsKey("const") && map.get("const") != null) return false;
    if (map.get("allOf") instanceof List<?> all) {
      for (var member : all) if (!acceptsNull(member, root, following)) return false;
    }
    for (var union : List.of("anyOf", "oneOf")) {
      if (map.get(union) instanceof List<?> arms && !arms.isEmpty()) {
        boolean any = false;
        for (var arm : arms) any = any || acceptsNull(arm, root, following);
        if (!any) return false;
      }
    }
    return !(map.containsKey("not") && acceptsNull(map.get("not"), root, following));
  }

  private static final Object MISSING = new Object();

  /** The value at {@code path} in {@code root}, or {@link #MISSING}. */
  private static Object resolve(Map<String, Object> root, List<String> path) {
    Object node = root;
    for (var segment : path) {
      if (node instanceof Map<?, ?> map && map.containsKey(segment)) {
        node = map.get(segment);
      } else if (node instanceof List<?> items && segment.length() < 10 && INDEX.matcher(segment).matches()
          && Integer.parseInt(segment) < items.size()) {
        node = items.get(Integer.parseInt(segment));
      } else {
        return MISSING;
      }
    }
    return node;
  }

  /** RFC 6901, the part after {@code #}. */
  private static List<String> parsePointer(String pointer) {
    var out = new ArrayList<String>();
    if (pointer.isEmpty()) return out;
    for (var segment : pointer.substring(1).split("/", -1)) out.add(segment.replace("~1", "/").replace("~0", "~"));
    return out;
  }

  private static boolean containsSame(List<Map<String, Object>> maps, Object map) {
    for (var candidate : maps) if (candidate == map) return true;
    return false;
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

  private static List<Object> withNull(List<?> values) {
    var out = new ArrayList<Object>(values);
    out.add(null);
    return out;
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

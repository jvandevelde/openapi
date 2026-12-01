package openapi.upgrade;

import com.fasterxml.jackson.core.type.TypeReference;
import com.fasterxml.jackson.databind.DeserializationFeature;
import com.fasterxml.jackson.databind.ObjectMapper;
import com.fasterxml.jackson.databind.SerializationFeature;
import com.fasterxml.jackson.dataformat.yaml.YAMLFactory;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.regex.Pattern;

/**
 * {@code openapi-upgrade [-o out.json|out.yaml] [--format json|yaml] [--report report.json] [--check] [--quiet] <input|->}
 * <br>{@code openapi-upgrade --verify upgraded.json [--quiet] <input|->}
 * <br>{@code openapi-upgrade --version}
 *
 * <p>Reads a 3.0 document as JSON or YAML and writes the 3.1 document as JSON, or as YAML when {@code -o} ends in
 * {@code .yaml}/{@code .yml} or {@code --format yaml} says so. Notes go to stderr, and together with how often each
 * rule fired, to {@code --report} as {@code {rules, notes}}. {@code --check} exits 1 when a nullable schema did
 * not survive. {@code --verify} upgrades nothing: it checks a document another tool upgraded from the input. A
 * document that is not 3.0.x is written back unchanged, with a note on stderr.
 */
public final class Cli {
  private Cli() {}

  public static void main(String[] args) throws IOException {
    String input = null;
    String output = null;
    String report = null;
    String format = null;
    String verify = null;
    boolean quiet = false;
    boolean check = false;
    for (int i = 0; i < args.length; i++) {
      switch (args[i]) {
        case "-o", "--output" -> output = value(args, ++i);
        case "--report" -> report = value(args, ++i);
        case "--format" -> {
          format = value(args, ++i);
          if (!format.equals("json") && !format.equals("yaml")) exit();
        }
        case "--verify" -> verify = value(args, ++i);
        case "--check" -> check = true;
        case "-q", "--quiet" -> quiet = true;
        case "-h", "--help" -> {
          usage();
          return;
        }
        case "--version" -> {
          // Implementation-Version in the jar's manifest, from pom.xml.
          System.out.println(Cli.class.getPackage().getImplementationVersion());
          return;
        }
        default -> {
          if (input != null) exit();
          input = args[i];
        }
      }
    }
    if (input == null) exit();

    var json = new ObjectMapper()
        .enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS)
        .enable(SerializationFeature.INDENT_OUTPUT);
    Map<String, Object> document = read(input);

    if (verify != null) {
      var lost = OpenApi31Upgrader.checkNullable(document, read(verify));
      if (!quiet) {
        lost.forEach(System.err::println);
        System.err.println(lost.isEmpty()
            ? "verify: every nullable schema still accepts null"
            : "verify: " + lost.size() + " nullable schema(s) reject null");
      }
      System.exit(lost.isEmpty() ? 0 : 1);
    }

    var notes = new ArrayList<OpenApi31Upgrader.Note>();
    // Seeded, so the report lists the rules that never fired too: those are the ones a house format can drop.
    var rules = new LinkedHashMap<String, Integer>();
    OpenApi31Upgrader.Rule.ALL.forEach(rule -> rules.put(rule, 0));
    var upgraded = OpenApi31Upgrader.upgrade(document, notes, rules);
    if (upgraded == document && !quiet) {
      System.err.println("not an OpenAPI 3.0.x document (openapi: " + document.get("openapi") + "); written unchanged");
    }

    if (format == null) format = output != null && output.matches("(?i).*\\.ya?ml") ? "yaml" : "json";
    if (format.equals("yaml")) {
      var text = Yaml.write(upgraded);
      if (output == null) System.out.print(text);
      else Files.writeString(Path.of(output), text, StandardCharsets.UTF_8);
    } else if (output == null) {
      json.writeValue(System.out, upgraded);
      System.out.println();
    } else {
      json.writeValue(Path.of(output).toFile(), upgraded);
    }
    if (report != null) {
      // Ordered as the C# CLI writes it: path, kind, message.
      List<Map<String, String>> rows = notes.stream().map(note -> {
        Map<String, String> row = new LinkedHashMap<>();
        row.put("path", note.path());
        row.put("kind", note.kind());
        row.put("message", note.message());
        return row;
      }).toList();
      Map<String, Object> written = new LinkedHashMap<>();
      written.put("rules", rules);
      written.put("notes", rows);
      json.writeValue(Path.of(report).toFile(), written);
    }
    var problems = notes.stream().filter(note -> OpenApi31Upgrader.Note.PROBLEMS.contains(note.kind())).count();
    if (!quiet) {
      notes.forEach(System.err::println);
      System.err.println("rules fired: " + fired(rules));
      if (check) {
        System.err.println(problems == 0 ? "check: every nullable schema still accepts null" : "check: " + problems + " problem(s)");
      }
    }
    if (check && problems > 0) System.exit(1);
  }

  /** JSON or YAML, by the file name; stdin goes through YAML, a superset of JSON for any OpenAPI document. */
  private static Map<String, Object> read(String file) throws IOException {
    var reader = file.endsWith(".json")
        ? new ObjectMapper()
        : new ObjectMapper(new YAMLFactory());
    reader.enable(DeserializationFeature.USE_BIG_DECIMAL_FOR_FLOATS);
    try (InputStream in = file.equals("-") ? System.in : new FileInputStream(file)) {
      return reader.readValue(in, new TypeReference<LinkedHashMap<String, Object>>() {});
    }
  }

  private static String fired(Map<String, Integer> rules) {
    var fired = rules.entrySet().stream()
        .filter(rule -> rule.getValue() > 0)
        .map(rule -> rule.getKey() + " " + rule.getValue())
        .toList();
    return fired.isEmpty() ? "none" : String.join(", ", fired);
  }

  private static String value(String[] args, int i) {
    if (i >= args.length) exit();
    return args[i];
  }

  private static void exit() {
    usage();
    System.exit(2);
  }

  private static void usage() {
    System.err.println(
        "usage: openapi-upgrade [-o out.json|out.yaml] [--format json|yaml] [--report report.json] [--check] [--quiet] <input|->\n"
        + "       openapi-upgrade --verify upgraded.json [--quiet] <input|->\n"
        + "       openapi-upgrade --version");
  }

  /**
   * A YAML writer for a JSON tree, written to give the same bytes as the C# CLI's: block style, keys in the tree's
   * order, two-space indents. Strings are plain when nothing could read them as another type, multi-line ones are
   * literal blocks, and anything else is double-quoted with JSON escapes.
   */
  static final class Yaml {
    private Yaml() {}

    // Plain only when it starts with a letter, '_', '/' or '$' and holds nothing YAML could read as syntax.
    private static final Pattern PLAIN = Pattern.compile("^[A-Za-z_/$][A-Za-z0-9_ ./$(),'+@=-]*$");
    private static final Set<String> RESERVED = Set.of("null", "true", "false", "yes", "no", "on", "off", "y", "n");

    static String write(Object value) {
      var out = new StringBuilder();
      if (isBlock(value)) block(value, 0, true, out);
      else out.append(scalar(value)).append('\n');
      return out.toString();
    }

    private static boolean isBlock(Object value) {
      return (value instanceof Map<?, ?> map && !map.isEmpty()) || (value instanceof List<?> list && !list.isEmpty());
    }

    /** A non-empty map or list, one entry per line at {@code indent}; the first line unpadded when it follows "- ". */
    private static void block(Object value, int indent, boolean padFirst, StringBuilder out) {
      boolean first = true;
      if (value instanceof Map<?, ?> map) {
        for (var entry : map.entrySet()) {
          if (!first || padFirst) out.append(" ".repeat(indent));
          first = false;
          out.append(scalar(String.valueOf(entry.getKey()))).append(':');
          child(entry.getValue(), indent + 2, out);
        }
      } else {
        for (var item : (List<?>) value) {
          if (!first || padFirst) out.append(" ".repeat(indent));
          first = false;
          out.append('-');
          if (isBlock(item)) {
            out.append(' ');
            block(item, indent + 2, false, out);
          } else {
            child(item, indent + 2, out);
          }
        }
      }
    }

    /** What follows "key:" or "-": a nested block on the next lines, a literal block, or " scalar". */
    private static void child(Object value, int indent, StringBuilder out) {
      if (isBlock(value)) {
        out.append('\n');
        block(value, indent, true, out);
      } else if (value instanceof String text && isLiteral(text)) {
        literal(text, indent, out);
      } else {
        out.append(' ').append(scalar(value)).append('\n');
      }
    }

    private static String scalar(Object value) {
      if (value == null) return "null";
      if (value instanceof Map<?, ?>) return "{}";
      if (value instanceof List<?>) return "[]";
      if (value instanceof Boolean || value instanceof Number) return value.toString();
      var text = value.toString();
      if (PLAIN.matcher(text).matches() && !text.endsWith(" ") && !text.contains("  ")
          && !RESERVED.contains(text.toLowerCase(Locale.ROOT))) {
        return text;
      }
      return quoted(text);
    }

    private static String quoted(String text) {
      var out = new StringBuilder("\"");
      for (int i = 0; i < text.length(); i++) {
        char c = text.charAt(i);
        switch (c) {
          case '"' -> out.append("\\\"");
          case '\\' -> out.append("\\\\");
          case '\n' -> out.append("\\n");
          case '\r' -> out.append("\\r");
          case '\t' -> out.append("\\t");
          default -> {
            if (c < 0x20 || (c >= 0x7f && c <= 0x9f) || c == '﻿') out.append(String.format("\\u%04x", (int) c));
            else out.append(c);
          }
        }
      }
      return out.append('"').toString();
    }

    /** Multi-line text that a literal block holds exactly: no control characters, no leading space to misread. */
    private static boolean isLiteral(String text) {
      if (text.indexOf('\n') < 0 || text.isBlank()) return false;
      for (int i = 0; i < text.length(); i++) {
        char c = text.charAt(i);
        if ((c < 0x20 && c != '\n' && c != '\t') || (c >= 0x7f && c <= 0x9f) || c == '﻿') return false;
      }
      for (var line : text.split("\n", -1)) {
        if (line.isEmpty()) continue;
        return line.charAt(0) != ' ' && line.charAt(0) != '\t';
      }
      return false;
    }

    private static void literal(String text, int indent, StringBuilder out) {
      int end = text.length();
      while (end > 0 && text.charAt(end - 1) == '\n') end--;
      int trailing = text.length() - end;
      out.append(" |").append(trailing == 0 ? "-" : trailing == 1 ? "" : "+").append('\n');
      for (var line : text.substring(0, end).split("\n", -1)) {
        if (!line.isEmpty()) out.append(" ".repeat(indent)).append(line);
        out.append('\n');
      }
      for (int i = 1; i < trailing; i++) out.append('\n');
    }
  }
}

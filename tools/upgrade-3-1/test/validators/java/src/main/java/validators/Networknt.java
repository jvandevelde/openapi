package validators;

import com.networknt.schema.InputFormat;
import com.networknt.schema.SchemaRegistry;
import com.networknt.schema.SpecificationVersion;
import java.nio.file.Files;
import java.nio.file.Path;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.ObjectMapper;
import tools.jackson.databind.node.ArrayNode;
import tools.jackson.databind.node.ObjectNode;

/**
 * {@code java -jar validate-networknt.jar cases.json results.json}
 *
 * <p>Reads the payload cases ({@code [{id, schema, payloads}]}, written by test/payloads.mjs) and writes, per case
 * id, whether each payload is valid, or {@code "error: ..."} when the schema doesn't load. Draft 2020-12, formats as
 * annotations (the 2020-12 default), as the other validators run.
 */
public final class Networknt {
  private Networknt() {}

  public static void main(String[] args) throws Exception {
    var mapper = new ObjectMapper();
    var cases = mapper.readTree(Files.readString(Path.of(args[0])));
    var registry = SchemaRegistry.withDefaultDialect(SpecificationVersion.DRAFT_2020_12);
    ObjectNode results = mapper.createObjectNode();
    for (JsonNode c : cases) {
      var id = c.get("id").asString();
      try {
        var schema = registry.getSchema(mapper.writeValueAsString(c.get("schema")), InputFormat.JSON);
        ArrayNode verdicts = results.putArray(id);
        for (JsonNode payload : c.get("payloads")) {
          var errors = schema.validate(payload, context -> context.executionConfig(config -> config.formatAssertionsEnabled(false)));
          verdicts.add(errors.isEmpty());
        }
      } catch (Exception error) {
        results.put(id, "error: " + error.getMessage());
      }
    }
    Files.writeString(Path.of(args[1]), mapper.writerWithDefaultPrettyPrinter().writeValueAsString(results));
  }
}

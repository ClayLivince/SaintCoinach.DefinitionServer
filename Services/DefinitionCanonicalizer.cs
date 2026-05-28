using System.Security.Cryptography;
using System.Text;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using SaintCoinach.Ex.Relational.Definition;

namespace DefinitionServer.Services;

/// <summary>
/// Round-trips a submitted definition through SaintCoinach's parser and produces the
/// canonical text that the client also produces locally (matching ARealmReversed.SheetToJson:
/// <c>JsonConvert.SerializeObject(sheetDef.ToJson(), Formatting.Indented)</c>).
///
/// The manifest SHA-256 is computed over a *normalized* form (UTF-8, no BOM, LF newlines) so
/// the hash is stable regardless of how either side happened to write the bytes to disk.
/// The client hashes its local files the same way.
/// </summary>
public static class DefinitionCanonicalizer {
    public sealed class Result {
        public bool Ok { get; init; }
        public string? Error { get; init; }
        public string? CanonicalJson { get; init; }
        public string? SheetName { get; init; }
    }

    /// <summary>
    /// Validate + canonicalize a submitted sheet. <paramref name="expectedSheet"/> is the sheet
    /// name from the request path/field; the parsed document's name must match it.
    /// </summary>
    public static Result Canonicalize(string expectedSheet, string submittedJson) {
        if (string.IsNullOrWhiteSpace(submittedJson))
            return new Result { Ok = false, Error = "empty body" };

        JToken token;
        try {
            token = JToken.Parse(submittedJson);
        } catch (JsonException ex) {
            return new Result { Ok = false, Error = "invalid json: " + ex.Message };
        }

        SheetDefinition def;
        try {
            def = SheetDefinition.FromJson(token); // also resolves references
        } catch (Exception ex) {
            return new Result { Ok = false, Error = "not a valid definition document: " + ex.Message };
        }

        if (string.IsNullOrWhiteSpace(def.Name))
            return new Result { Ok = false, Error = "definition is missing 'sheet'" };

        if (!string.Equals(def.Name, expectedSheet, StringComparison.Ordinal))
            return new Result { Ok = false, Error = $"sheet name '{def.Name}' does not match target '{expectedSheet}'" };

        string canonical;
        try {
            canonical = Serialize(def);
        } catch (Exception ex) {
            return new Result { Ok = false, Error = "could not re-serialize: " + ex.Message };
        }

        return new Result { Ok = true, CanonicalJson = canonical, SheetName = def.Name };
    }

    /// <summary>Byte-stable serialization identical to the client's on-disk form.</summary>
    public static string Serialize(SheetDefinition def) =>
        JsonConvert.SerializeObject(def.ToJson(), Formatting.Indented);

    /// <summary>
    /// Normalize text for hashing: strip a leading BOM and collapse CRLF/CR to LF.
    /// Must match <c>DefinitionSyncClient.LocalHash</c> on the client.
    /// </summary>
    public static string Normalize(string text) {
        if (text.Length > 0 && text[0] == (char)0xFEFF)
            text = text.Substring(1);
        return text.Replace("\r\n", "\n").Replace("\r", "\n");
    }

    public static string HashText(string text) {
        var bytes = Encoding.UTF8.GetBytes(Normalize(text));
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

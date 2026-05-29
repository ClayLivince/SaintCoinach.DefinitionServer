using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace DefinitionServer.Services;

/// <summary>
/// Validation, canonical serialization, and the earliest-wins merge for the two icon resources:
/// <list type="bullet">
///   <item>remarks — <c>{ "&lt;setId&gt;": { "label": "...", "note": "..." } }</c> (authored; review pipeline)</item>
///   <item>icon versions — <c>{ "&lt;iconId&gt;": "&lt;gameVersion&gt;" }</c> (auto-merged earliest-wins)</item>
/// </list>
/// </summary>
public static class IconResources {

    // ---------- remarks ----------

    public static (bool ok, string? error, string? canonical) CanonicalizeRemark(string json) {
        JObject obj;
        try { obj = JObject.Parse(json); }
        catch (JsonException ex) { return (false, "invalid json: " + ex.Message, null); }

        var outObj = new JObject();
        foreach (var p in obj.Properties().OrderBy(p => p.Name, StringComparer.Ordinal)) {
            if (p.Value is not JObject entry)
                return (false, $"remark '{p.Name}' must be an object with label/note", null);

            var clean = new JObject();
            var label = (string?)entry["label"];
            var note = (string?)entry["note"];
            if (!string.IsNullOrEmpty(label)) clean["label"] = label;
            if (!string.IsNullOrEmpty(note)) clean["note"] = note;
            outObj[p.Name] = clean;
        }
        return (true, null, JsonConvert.SerializeObject(outObj, Formatting.Indented));
    }

    // ---------- icon versions ----------

    public static (bool ok, string? error, JObject? map) ParseVersionMap(string json) {
        JObject obj;
        try { obj = JObject.Parse(json); }
        catch (JsonException ex) { return (false, "invalid json: " + ex.Message, null); }

        foreach (var p in obj.Properties()) {
            if (!int.TryParse(p.Name, out _))
                return (false, $"icon id '{p.Name}' is not numeric", null);
            var v = (string?)p.Value;
            if (string.IsNullOrWhiteSpace(v) || !v.All(c => char.IsDigit(c) || c == '.'))
                return (false, $"version for icon '{p.Name}' is not a valid version string", null);
        }
        return (true, null, obj);
    }

    /// <summary>Stable serialization: entries ordered by numeric icon id.</summary>
    public static string SerializeVersionMap(JObject map) {
        var ordered = new JObject();
        foreach (var p in map.Properties().OrderBy(p => int.Parse(p.Name)))
            ordered[p.Name] = p.Value;
        return JsonConvert.SerializeObject(ordered, Formatting.Indented);
    }

    /// <summary>
    /// Merge <paramref name="incoming"/> into <paramref name="current"/> keeping the EARLIEST version
    /// per icon (ordinal string min works for the sortable <c>yyyy.mm.dd.bbbb.bbbb</c> format).
    /// </summary>
    public static (JObject merged, bool changed) MergeEarliest(JObject current, JObject incoming) {
        var merged = (JObject)current.DeepClone();
        var changed = false;
        foreach (var p in incoming.Properties()) {
            var incomingV = (string?)p.Value;
            if (string.IsNullOrEmpty(incomingV)) continue;
            var curV = (string?)merged[p.Name];
            if (curV == null || string.CompareOrdinal(incomingV, curV) < 0) {
                merged[p.Name] = incomingV;
                changed = true;
            }
        }
        return (merged, changed);
    }
}

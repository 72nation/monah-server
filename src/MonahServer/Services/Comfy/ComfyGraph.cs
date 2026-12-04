using System.Text.Json.Nodes;
using MonahServer.Core;

namespace MonahServer.Services.Comfy;

/// <summary>A model file a workflow needs (from the template's node properties.models).</summary>
public sealed record ComfyModelRef(string Name, string Url, string Directory);

/// <summary>Where the gateway puts request values in an API-format workflow.</summary>
public sealed class ComfySlots
{
    public List<(string node, string input)> Prompt { get; } = new();
    public List<(string node, string input)> Negative { get; } = new();
    public List<(string node, string input)> Seed { get; } = new();
    public List<(string node, string input)> Width { get; } = new();
    public List<(string node, string input)> Height { get; } = new();
    public List<(string node, string input)> Steps { get; } = new();
    public List<(string node, string input)> Batch { get; } = new();
    /// <summary>LoadImage-style inputs in graph order (first = main image, for edits and image-to-3D).</summary>
    public List<(string node, string input)> Images { get; } = new();
    public List<(string node, string input)> Mask { get; } = new();
    /// <summary>Output nodes and what they produce: image, 3d, video, audio.</summary>
    public List<(string node, string kind)> Outputs { get; } = new();

    public string Summary =>
        string.Join(" · ", new[] { ("prompt", Prompt.Count), ("negative", Negative.Count), ("seed", Seed.Count), ("size", Width.Count), ("image", Images.Count) }
            .Where(x => x.Item2 > 0).Select(x => x.Item1)) + $" → {string.Join(", ", Outputs.Select(o => o.kind).Distinct())}";
}

/// <summary>
/// Converts ComfyUI workflows to API format (the JSON /prompt accepts) and finds the slots for prompt, seed, size and images.
/// Handles UI-format files as the ComfyUI templates ship them: subgraphs (flattened as "outer:inner" ids), widget values
/// mapped through /object_info input order (including the hidden "control after generate" widget), Reroute and
/// PrimitiveNode pass-through, bypassed (mode 4) and muted (mode 2) nodes, and notes. API-format files pass through.
/// </summary>
public static class ComfyGraph
{
    static readonly HashSet<string> FrontendOnly = new(StringComparer.Ordinal) { "Reroute", "PrimitiveNode", "Note", "MarkdownNote", "Comfy.Note", "Label (rgthree)", "Fast Groups Bypasser (rgthree)" };
    static readonly HashSet<string> WidgetTypes = new(StringComparer.Ordinal) { "INT", "FLOAT", "STRING", "BOOLEAN", "COMBO" };
    static readonly HashSet<string> ControlValues = new(StringComparer.Ordinal) { "fixed", "increment", "decrement", "randomize" };

    public static bool IsApiFormat(JsonObject o) => o["nodes"] == null && o.Select(kv => kv.Value).OfType<JsonObject>().Any(n => n["class_type"] != null);

    /// <summary>Model files listed in the workflow (UI format only; API files carry none).</summary>
    public static List<ComfyModelRef> RequiredModels(JsonObject wf)
    {
        var list = new List<ComfyModelRef>();
        IEnumerable<JsonObject> All(JsonObject root)
        {
            foreach (var n in root["nodes"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>()) yield return n;
            foreach (var sg in root["definitions"]?["subgraphs"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                foreach (var n in sg["nodes"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>()) yield return n;
        }
        foreach (var n in All(wf))
            foreach (var m in n["properties"]?["models"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            {
                var name = m["name"]?.ToString();
                if (string.IsNullOrEmpty(name) || list.Any(x => x.Name == name)) continue;
                list.Add(new ComfyModelRef(name, m["url"]?.ToString() ?? "", m["directory"]?.ToString() ?? ""));
            }
        return list;
    }

    // ------------------------------------------------------------------ UI → API

    sealed class UNode
    {
        public required string Id;
        public required string Type;
        public int Mode;
        public required JsonObject Raw;
        public List<(string name, int? link, bool widget, string type)> Inputs = new();
        public List<string> OutputTypes = new();
    }

    sealed record ULink(int Id, string Origin, int OriginSlot, string Target, int TargetSlot);

    sealed class Scope
    {
        public required string Prefix;
        public Dictionary<string, UNode> Nodes = new();
        public Dictionary<int, ULink> Links = new();
        /// <summary>For a subgraph scope: outer source per subgraph input slot (null = not linked outside).</summary>
        public Dictionary<int, (string node, int slot)?> InputSources = new();
        public Scope? Parent;
    }

    /// <summary>Converts a UI- or API-format workflow to API format. objectInfo = GET /object_info.</summary>
    public static JsonObject ToApi(JsonObject wf, JsonObject objectInfo)
    {
        if (IsApiFormat(wf)) return (JsonObject)wf.DeepClone();
        var defs = (wf["definitions"]?["subgraphs"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
            .Where(s => s["id"] != null).ToDictionary(s => s["id"]!.ToString(), s => s);
        var api = new JsonObject();
        var root = BuildScope("", wf, null);
        Emit(root, defs, objectInfo, api);
        // drop links to nodes that did not make it (muted or missing)
        foreach (var (_, n) in api)
            if (n?["inputs"] is JsonObject ins)
                foreach (var k in ins.Select(kv => kv.Key).ToList())
                    if (ins[k] is JsonArray l && l.Count == 2 && l[0] is JsonValue v && !api.ContainsKey(v.ToString())) ins.Remove(k);
        return api;
    }

    static Scope BuildScope(string prefix, JsonObject container, Scope? parent)
    {
        var s = new Scope { Prefix = prefix, Parent = parent };
        foreach (var n in container["nodes"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
        {
            var u = new UNode { Id = n["id"]!.ToString(), Type = n["type"]?.ToString() ?? "", Mode = n["mode"].Int(), Raw = n };
            foreach (var i in n["inputs"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                u.Inputs.Add((i["name"]?.ToString() ?? "", i["link"].Num() is { } d ? (int)d : null, i["widget"] != null, i["type"]?.ToString() ?? ""));
            foreach (var o in n["outputs"]?.AsArray().OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>())
                u.OutputTypes.Add(o["type"]?.ToString() ?? "");
            s.Nodes[u.Id] = u;
        }
        foreach (var l in container["links"]?.AsArray() ?? new JsonArray())
        {
            ULink? link = l switch
            {
                JsonArray a when a.Count >= 5 => new ULink(a[0].Int(), a[1]!.ToString(), a[2].Int(), a[3]!.ToString(), a[4].Int()),
                JsonObject o => new ULink(o["id"].Int(), o["origin_id"]!.ToString(), o["origin_slot"].Int(), o["target_id"]!.ToString(), o["target_slot"].Int()),
                _ => null,
            };
            if (link != null) s.Links[link.Id] = link;
        }
        return s;
    }

    /// <summary>Resolves what feeds a link: (api node id, output slot) or a literal value, following reroutes, primitives, bypassed nodes and subgraph boundaries.</summary>
    static object? Resolve(Scope s, int linkId, Dictionary<string, JsonObject> defs, int depth = 0)
    {
        if (depth > 64 || !s.Links.TryGetValue(linkId, out var l)) return null;
        if (l.Origin == "-10") // subgraph input node
        {
            if (s.InputSources.TryGetValue(l.OriginSlot, out var src) && src is { } x)
                return x.node.StartsWith("=", StringComparison.Ordinal) ? Literal(x.node) : new JsonArray(x.node, x.slot);
            return null;
        }
        if (!s.Nodes.TryGetValue(l.Origin, out var n)) return null;
        if (n.Mode == 2) return null;
        if (n.Type == "Reroute")
        {
            var inL = n.Inputs.FirstOrDefault().link;
            return inL is int r ? Resolve(s, r, defs, depth + 1) : null;
        }
        if (n.Type == "PrimitiveNode") return n.Raw["widgets_values"] is JsonArray wv && wv.Count > 0 ? wv[0]?.DeepClone() : null;
        if (n.Mode == 4) // bypassed: pass the first input of the same type through
        {
            var type = l.OriginSlot < n.OutputTypes.Count ? n.OutputTypes[l.OriginSlot] : "";
            var pass = n.Inputs.FirstOrDefault(i => i.link != null && i.type == type);
            if (pass.link == null) pass = n.Inputs.FirstOrDefault(i => i.link != null);
            return pass.link is int p ? Resolve(s, p, defs, depth + 1) : null;
        }
        if (defs.TryGetValue(n.Type, out var def)) // output of a subgraph instance: follow into the subgraph's output node
        {
            var inner = SubScope(s, n, def, defs);
            var outLink = inner.Links.Values.FirstOrDefault(x => x.Target == "-20" && x.TargetSlot == l.OriginSlot);
            return outLink == null ? null : Resolve(inner, outLink.Id, defs, depth + 1);
        }
        return new JsonArray(s.Prefix + n.Id, l.OriginSlot);
    }

    static JsonNode? Literal(string encoded) => JsonNode.Parse(encoded[1..]);

    static readonly Dictionary<(Scope, string), Scope> SubScopes = new();

    static Scope SubScope(Scope outer, UNode instance, JsonObject def, Dictionary<string, JsonObject> defs)
    {
        lock (SubScopes)
        {
            if (SubScopes.TryGetValue((outer, instance.Id), out var cached)) return cached;
            var inner = BuildScope(outer.Prefix + instance.Id + ":", def, outer);
            var sgInputs = def["inputs"]?.AsArray().OfType<JsonObject>().ToList() ?? new();
            for (int i = 0; i < sgInputs.Count; i++)
            {
                var name = sgInputs[i]["name"]?.ToString();
                var inst = instance.Inputs.FirstOrDefault(x => x.name == name);
                if (inst.link is int lk)
                {
                    var r = Resolve(outer, lk, defs);
                    inner.InputSources[i] = r switch
                    {
                        JsonArray a => (a[0]!.ToString(), a[1].Int()),
                        JsonNode lit => ("=" + lit.ToJsonString(), 0),
                        _ => null,
                    };
                }
                else inner.InputSources[i] = null;
            }
            SubScopes[(outer, instance.Id)] = inner;
            return inner;
        }
    }

    static void Emit(Scope s, Dictionary<string, JsonObject> defs, JsonObject objectInfo, JsonObject api)
    {
        foreach (var n in s.Nodes.Values)
        {
            if (n.Mode is 2 or 4 || FrontendOnly.Contains(n.Type)) continue;
            if (defs.TryGetValue(n.Type, out var def))
            {
                Emit(SubScope(s, n, def, defs), defs, objectInfo, api);
                continue;
            }
            if (objectInfo[n.Type] is not JsonObject info)
                throw new InvalidOperationException($"This workflow needs the node '{n.Type}', which this ComfyUI does not have. Install the custom node pack or update ComfyUI.");
            var inputs = new JsonObject();
            var order = InputOrder(info);
            var wv = n.Raw["widgets_values"];
            int wi = 0;
            foreach (var (name, spec) in order)
            {
                bool isWidget = IsWidget(spec);
                var ui = n.Inputs.FirstOrDefault(x => x.name == name);
                JsonNode? value = null;
                if (isWidget)
                {
                    if (wv is JsonArray arr)
                    {
                        if (wi < arr.Count) value = arr[wi]?.DeepClone();
                        wi++;
                        if (HasControlWidget(name, spec) && wi < arr.Count && arr[wi] is JsonValue cv && cv.TryGetValue<string>(out var cs) && ControlValues.Contains(cs)) wi++;
                    }
                    else if (wv is JsonObject dict && dict[name] != null) value = dict[name]!.DeepClone();
                }
                if (ui.link is int lk)
                {
                    var r = Resolve(s, lk, defs);
                    if (r is JsonNode rn) value = rn;
                }
                if (value != null) inputs[name] = value;
            }
            api[s.Prefix + n.Id] = new JsonObject
            {
                ["class_type"] = n.Type,
                ["inputs"] = inputs,
                ["_meta"] = new JsonObject { ["title"] = n.Raw["title"]?.ToString() ?? info["display_name"]?.ToString() ?? n.Type },
            };
        }
    }

    static List<(string name, JsonNode? spec)> InputOrder(JsonObject info)
    {
        var list = new List<(string, JsonNode?)>();
        var input = info["input"] as JsonObject;
        foreach (var group in new[] { "required", "optional" })
        {
            var g = input?[group] as JsonObject;
            if (g == null) continue;
            var names = info["input_order"]?[group]?.AsArray().Select(x => x!.ToString()).ToList() ?? g.Select(kv => kv.Key).ToList();
            foreach (var name in names) list.Add((name, g[name]));
        }
        return list;
    }

    static bool IsWidget(JsonNode? spec)
    {
        if (spec is not JsonArray a || a.Count == 0) return false;
        var opts = a.Count > 1 ? a[1] as JsonObject : null;
        if (opts?["forceInput"]?.GetValueKind() == System.Text.Json.JsonValueKind.True) return false;
        if (a[0] is JsonArray) return true; // combo list
        var t = a[0]?.ToString() ?? "";
        return WidgetTypes.Contains(t);
    }

    static bool HasControlWidget(string name, JsonNode? spec)
    {
        var opts = spec is JsonArray a && a.Count > 1 ? a[1] as JsonObject : null;
        if (opts?["control_after_generate"] is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        var t = spec is JsonArray a2 ? a2[0]?.ToString() : null;
        return t == "INT" && (name == "seed" || name == "noise_seed");
    }

    // ------------------------------------------------------------------ slots

    static readonly string[] TextInputs = { "text", "prompt", "positive_prompt", "text_g", "text_l", "caption" };
    static readonly string[] OutputImage = { "SaveImage", "PreviewImage", "SaveImageWebsocket" };
    static readonly string[] Output3D = { "SaveGLB", "Save3DAdvanced", "MeshToFile3D", "SplatToFile3D", "Preview3D", "Preview3DAdvanced" };
    static readonly string[] OutputVideo = { "SaveVideo", "SaveWEBM", "SaveAnimatedWEBP", "SaveAnimatedPNG" };
    static readonly string[] OutputAudio = { "SaveAudio", "SaveAudioMP3", "SaveAudioOpus", "PreviewAudio" };

    /// <summary>Finds where prompt, negative prompt, seed, size, steps, batch, input images and outputs live in an API workflow.</summary>
    public static ComfySlots FindSlots(JsonObject api)
    {
        var s = new ComfySlots();
        // consumers: node id -> list of (consumer node, input name)
        var consumers = new Dictionary<string, List<(string node, string input)>>();
        foreach (var (id, n) in api)
            foreach (var (name, v) in n?["inputs"] as JsonObject ?? new JsonObject())
                if (v is JsonArray a && a.Count == 2)
                {
                    var src = a[0]!.ToString();
                    if (!consumers.TryGetValue(src, out var l)) consumers[src] = l = new();
                    l.Add((id, name));
                }

        string Polarity(string start)
        {
            var seen = new HashSet<string>();
            var q = new Queue<(string id, int d)>();
            q.Enqueue((start, 0));
            while (q.Count > 0)
            {
                var (id, d) = q.Dequeue();
                if (!seen.Add(id) || d > 6 || !consumers.TryGetValue(id, out var cs)) continue;
                foreach (var (c, input) in cs)
                {
                    if (input.Contains("negative", StringComparison.OrdinalIgnoreCase)) return "negative";
                    if (input.Contains("positive", StringComparison.OrdinalIgnoreCase)) return "positive";
                    var cls = api[c]?["class_type"]?.ToString() ?? "";
                    if (cls == "ConditioningZeroOut") return "negative";
                    q.Enqueue((c, d + 1));
                }
            }
            return "positive";
        }

        foreach (var (id, n) in api.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var cls = n?["class_type"]?.ToString() ?? "";
            if (n?["inputs"] is not JsonObject ins) continue;
            foreach (var (name, v) in ins)
            {
                bool literal = v is JsonValue;
                if (!literal) continue;
                if (TextInputs.Contains(name) && v!.GetValueKind() == System.Text.Json.JsonValueKind.String && !cls.StartsWith("Save", StringComparison.Ordinal) && !cls.Contains("Load", StringComparison.Ordinal))
                    (Polarity(id) == "negative" ? s.Negative : s.Prompt).Add((id, name));
                else if (name is "seed" or "noise_seed") s.Seed.Add((id, name));
                else if (name == "width" && ins["height"] is JsonValue) { s.Width.Add((id, "width")); s.Height.Add((id, "height")); }
                else if (name == "steps" && cls.Contains("Sampler", StringComparison.OrdinalIgnoreCase) || name == "steps" && cls.StartsWith("BasicScheduler", StringComparison.Ordinal)) s.Steps.Add((id, name));
                else if (name == "batch_size" && cls.Contains("Latent", StringComparison.OrdinalIgnoreCase)) s.Batch.Add((id, name));
                else if (name == "image" && cls is "LoadImage" or "LoadImageOutput") s.Images.Add((id, name));
                else if (name == "image" && cls == "LoadImageMask") s.Mask.Add((id, name));
            }
            if (OutputImage.Contains(cls)) s.Outputs.Add((id, "image"));
            else if (Output3D.Contains(cls)) s.Outputs.Add((id, "3d"));
            else if (OutputVideo.Contains(cls)) s.Outputs.Add((id, "video"));
            else if (OutputAudio.Contains(cls)) s.Outputs.Add((id, "audio"));
        }
        // PreviewImage next to a SaveImage is a duplicate output: prefer Save nodes
        if (s.Outputs.Any(o => api[o.node]?["class_type"]?.ToString() == "SaveImage"))
            s.Outputs.RemoveAll(o => api[o.node]?["class_type"]?.ToString() == "PreviewImage");
        return s;
    }

    /// <summary>The task a workflow performs, from its outputs and inputs: image, edit, 3d, video or audio.</summary>
    public static string TaskOf(ComfySlots s)
    {
        var kinds = s.Outputs.Select(o => o.kind).ToHashSet();
        if (kinds.Contains("3d")) return "3d";
        if (kinds.Contains("video")) return "video";
        if (kinds.Contains("audio")) return "audio";
        return s.Images.Count > 0 ? "edit" : "image";
    }

    /// <summary>Clears the converter's per-conversion cache (call after a batch of conversions).</summary>
    public static void ResetCache() { lock (SubScopes) SubScopes.Clear(); }
}

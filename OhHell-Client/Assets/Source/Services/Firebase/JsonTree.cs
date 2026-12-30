using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

/// <summary>
/// Helpers for keeping a local copy of a database location up to date from streaming
/// "put" / "patch" events, using the Realtime Database's data model: null deletes, and
/// empty objects do not exist.
/// </summary>
public static class JsonTree
{
    public static bool IsNull(JToken token)
    {
        return token == null || token.Type == JTokenType.Null;
    }

    /// <summary>
    /// The database returns objects with integer keys as JSON arrays when they are dense enough.
    /// Turn every array back into an index-keyed object so callers only deal with one shape.
    /// </summary>
    public static JToken Normalize(JToken token)
    {
        if (IsNull(token))
        {
            return null;
        }

        JArray array = token as JArray;
        if (array != null)
        {
            JObject asObject = new JObject();
            for (int i = 0; i < array.Count; ++i)
            {
                JToken child = Normalize(array[i]);
                if (child != null)
                {
                    asObject[i.ToString()] = child;
                }
            }
            return asObject.Count > 0 ? asObject : null;
        }

        JObject obj = token as JObject;
        if (obj != null)
        {
            JObject normalized = new JObject();
            foreach (JProperty property in obj.Properties())
            {
                JToken child = Normalize(property.Value);
                if (child != null)
                {
                    normalized[property.Name] = child;
                }
            }
            return normalized.Count > 0 ? normalized : null;
        }

        return token;
    }

    /// <summary>Applies a streaming event to root and returns the new root (which may be null).</summary>
    public static JToken Apply(JToken root, string eventType, string path, JToken data)
    {
        string[] parts = (path ?? string.Empty).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (eventType == "patch")
        {
            JObject patch = data as JObject;
            if (patch == null)
            {
                return root;
            }

            foreach (JProperty property in patch.Properties())
            {
                List<string> childPath = new List<string>(parts);
                childPath.AddRange(property.Name.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries));
                root = Set(root, childPath.ToArray(), 0, property.Value);
            }
            return root;
        }

        return Set(root, parts, 0, data);
    }

    private static JToken Set(JToken node, string[] parts, int depth, JToken value)
    {
        if (depth == parts.Length)
        {
            return Normalize(value);
        }

        JObject obj = node as JObject ?? new JObject();
        JToken newChild = Set(obj[parts[depth]], parts, depth + 1, value);
        if (newChild == null)
        {
            obj.Remove(parts[depth]);
        }
        else
        {
            obj[parts[depth]] = newChild;
        }
        return obj.Count > 0 ? obj : null;
    }
}

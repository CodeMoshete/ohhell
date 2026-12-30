using System;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

public class DbResult
{
    public bool Ok;
    public long StatusCode;
    public string Body;
    public string Error;

    /// <summary>The database rules rejected the write (for action slots: someone else already took it).</summary>
    public bool IsDenied
    {
        get { return StatusCode == 401 || StatusCode == 403; }
    }

    public JToken Json
    {
        get { return string.IsNullOrEmpty(Body) ? null : RealtimeDatabase.Parse(Body); }
    }
}

/// <summary>
/// Minimal Firebase Realtime Database client over the REST API. Paths are relative to the
/// database root and must only contain characters produced by <see cref="FirebaseKeys"/>.
/// </summary>
public class RealtimeDatabase
{
    private const int MAX_READ_ATTEMPTS = 3;
    private const float READ_RETRY_DELAY = 1f;

    public FirebaseAuthService Auth { get; private set; }

    public RealtimeDatabase(FirebaseAuthService auth)
    {
        Auth = auth;
    }

    /// <summary>Server-side timestamp placeholder for writes.</summary>
    public static JObject ServerTimestamp
    {
        get { return new JObject { [".sv"] = "timestamp" }; }
    }

    public void Get(string path, Action<DbResult> onDone, string extraQuery = null)
    {
        Send("GET", path, null, extraQuery, onDone, 1);
    }

    public void Put(string path, JToken value, Action<DbResult> onDone)
    {
        Send("PUT", path, value.ToString(Formatting.None), null, onDone, 1);
    }

    /// <summary>
    /// Atomic multi-path update at the database root: keys are paths, values are the new data
    /// (null deletes). If the rules reject any one path, nothing is written.
    /// </summary>
    public void Update(JObject pathsToValues, Action<DbResult> onDone)
    {
        Send("PATCH", string.Empty, pathsToValues.ToString(Formatting.None), null, onDone, 1);
    }

    public string BuildUrl(string path, string idToken, string extraQuery = null)
    {
        StringBuilder url = new StringBuilder();
        url.Append(FirebaseConfig.DatabaseBaseUrl).Append('/').Append(path).Append(".json?auth=")
            .Append(UnityWebRequest.EscapeURL(idToken));
        string ns = FirebaseConfig.DatabaseNamespaceQuery;
        if (ns != null)
        {
            url.Append('&').Append(ns);
        }
        if (!string.IsNullOrEmpty(extraQuery))
        {
            url.Append('&').Append(extraQuery);
        }
        return url.ToString();
    }

    /// <summary>Parses database JSON, turning arrays into index-keyed objects (see JsonTree.Normalize).</summary>
    public static JToken Parse(string json)
    {
        return JsonTree.Normalize(ParseRaw(json));
    }

    /// <summary>Parses JSON without Json.NET's date guessing, so strings come back exactly as stored.</summary>
    public static JToken ParseRaw(string json)
    {
        using (JsonTextReader reader = new JsonTextReader(new System.IO.StringReader(json)))
        {
            reader.DateParseHandling = DateParseHandling.None;
            return JToken.ReadFrom(reader);
        }
    }

    private void Send(string method, string path, string body, string extraQuery,
        Action<DbResult> onDone, int attempt)
    {
        Auth.GetIdToken((token) =>
        {
            if (token == null)
            {
                onDone(new DbResult { Ok = false, Error = "Could not sign in to Firebase." });
                return;
            }

            UnityWebRequest request = Http.Create(BuildUrl(path, token, extraQuery), method, body, "application/json");
            Http.Send(request, (response) =>
            {
                DbResult result = new DbResult
                {
                    Ok = Http.Succeeded(response),
                    StatusCode = response.responseCode,
                    Body = response.downloadHandler.text,
                    Error = response.error
                };

                // An expired token comes back as 401 too; refresh once and retry.
                if (result.StatusCode == 401 && attempt == 1 &&
                    result.Body != null && result.Body.IndexOf("expired", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Auth.GetIdToken((t) => Send(method, path, body, extraQuery, onDone, attempt + 1), true);
                    return;
                }

                // Reads are safe to retry on network or server errors. Writes are not retried here:
                // a write that timed out may still have landed, and callers decide what that means.
                bool transient = result.StatusCode == 0 || result.StatusCode >= 500;
                if (!result.Ok && transient && method == "GET" && attempt < MAX_READ_ATTEMPTS)
                {
                    Service.TimerManager.CreateTimer(READ_RETRY_DELAY,
                        (cookie) => Send(method, path, body, extraQuery, onDone, attempt + 1), null);
                    return;
                }

                if (!result.Ok && !result.IsDenied)
                {
                    Debug.LogWarning(string.Format("Firebase {0} /{1} failed ({2}): {3} {4}",
                        method, path, result.StatusCode, result.Error, result.Body));
                }

                onDone(result);
            });
        });
    }
}

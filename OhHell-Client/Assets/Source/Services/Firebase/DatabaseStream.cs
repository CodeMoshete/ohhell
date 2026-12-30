using System;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Keeps a live copy of one database location and calls onChanged with it whenever it changes.
///
/// In WebGL builds this uses the Realtime Database's REST streaming (Server-Sent Events) through the
/// browser's EventSource (Assets/Plugins/WebGL/FirebaseStream.jslib), so updates are pushed as they
/// happen. In the Editor it polls once a second instead, which is plenty for testing.
///
/// Dispose it when the screen using it goes away.
/// </summary>
public class DatabaseStream : IDisposable
{
    private const float RECONNECT_DELAY = 3f;

    private readonly RealtimeDatabase db;
    private readonly string path;
    private readonly Action<JToken> onChanged;
    private JToken mirror;
    private bool disposed;

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] private static extern int FirebaseStream_Open(string url);
    [DllImport("__Internal")] private static extern string FirebaseStream_Poll(int id);
    [DllImport("__Internal")] private static extern void FirebaseStream_Close(int id);

    private int streamId;
#else
    private const float POLL_INTERVAL = 1f;
    private float pollTimer;
    private bool pollInFlight;
    private string lastBody;
#endif

    public DatabaseStream(RealtimeDatabase db, string path, Action<JToken> onChanged)
    {
        this.db = db;
        this.path = path;
        this.onChanged = onChanged;
        Service.UpdateManager.AddObserver(OnUpdate);
#if UNITY_WEBGL && !UNITY_EDITOR
        Connect(false);
#endif
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        disposed = true;
        Service.UpdateManager.RemoveObserver(OnUpdate);
#if UNITY_WEBGL && !UNITY_EDITOR
        CloseStream();
#endif
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    private void Connect(bool forceTokenRefresh)
    {
        db.Auth.GetIdToken((token) =>
        {
            if (disposed)
            {
                return;
            }

            if (token == null)
            {
                ReconnectLater();
                return;
            }

            streamId = FirebaseStream_Open(db.BuildUrl(path, token));
        }, forceTokenRefresh);
    }

    private void CloseStream()
    {
        if (streamId != 0)
        {
            FirebaseStream_Close(streamId);
            streamId = 0;
        }
    }

    private void ReconnectLater(bool forceTokenRefresh = false)
    {
        CloseStream();
        Service.TimerManager.CreateTimer(RECONNECT_DELAY, (cookie) =>
        {
            if (!disposed && streamId == 0)
            {
                Connect(forceTokenRefresh);
            }
        }, null);
    }

    private void OnUpdate(float dt)
    {
        if (disposed || streamId == 0)
        {
            return;
        }

        string batch = FirebaseStream_Poll(streamId);
        if (string.IsNullOrEmpty(batch))
        {
            return;
        }

        bool changed = false;
        foreach (JToken evt in RealtimeDatabase.ParseRaw(batch))
        {
            string type = (string)evt["e"];
            string data = (string)evt["d"];
            switch (type)
            {
                case "put":
                case "patch":
                    JToken payload = RealtimeDatabase.ParseRaw(data);
                    mirror = JsonTree.Apply(mirror, type, (string)payload["path"], payload["data"]);
                    changed = true;
                    break;
                case "auth_revoked":
                    // The ID token expired; reconnect with a fresh one.
                    ReconnectLater(true);
                    return;
                case "cancel":
                    Debug.LogError("Firebase stream for /" + path + " was refused: " + data);
                    ReconnectLater(true);
                    return;
                case "closed":
                    Debug.LogWarning("Firebase stream for /" + path + " closed; reconnecting.");
                    ReconnectLater();
                    return;
                default:
                    // "open" and transient "error" events need no action: EventSource reconnects on
                    // its own, and the server re-sends the full data on reconnect.
                    break;
            }
        }

        if (changed)
        {
            onChanged(mirror);
        }
    }
#else
    private void OnUpdate(float dt)
    {
        if (disposed || pollInFlight)
        {
            return;
        }

        pollTimer -= dt;
        if (pollTimer > 0f)
        {
            return;
        }

        pollTimer = POLL_INTERVAL;
        pollInFlight = true;
        db.Get(path, (result) =>
        {
            pollInFlight = false;
            if (disposed || !result.Ok)
            {
                if (!disposed)
                {
                    pollTimer = RECONNECT_DELAY;
                }
                return;
            }

            if (result.Body == lastBody)
            {
                return;
            }

            lastBody = result.Body;
            mirror = result.Json;
            onChanged(mirror);
        });
    }
#endif
}

using UnityEngine;

/// <summary>
/// Where the game's Firebase project lives. Fill in ApiKey and DatabaseUrl from
/// Firebase console > Project settings > General > Your apps (Web app) > SDK setup and configuration.
/// Neither value is a secret: web API keys are meant to ship in clients, and the database
/// rules (firebase/database.rules.json) are what protect the data.
/// </summary>
public static class FirebaseConfig
{
    public const string ApiKey = "AIzaSyBSpW5YcvbClxkcduoiCQoaJo0-NpNZBMw";
    public const string DatabaseUrl = "https://pineroom-default-rtdb.firebaseio.com";

    /// <summary>
    /// When true, the Unity Editor talks to the local Firebase emulators
    /// (`firebase emulators:start --project demo-ohhell` in the firebase/ folder)
    /// instead of the live project. WebGL builds served from localhost always use the emulators.
    /// </summary>
    public const bool UseEmulatorInEditor = false;

    public const string EmulatorProjectId = "demo-ohhell";
    private const string EmulatorHost = "127.0.0.1";
    private const int DatabaseEmulatorPort = 9000;
    private const int AuthEmulatorPort = 9099;

    public static bool UseEmulator
    {
        get
        {
            if (Application.isEditor)
            {
                return UseEmulatorInEditor;
            }

            string url = Application.absoluteURL ?? string.Empty;
            return url.Contains("://localhost") || url.Contains("://127.0.0.1");
        }
    }

    public static string DatabaseBaseUrl
    {
        get
        {
            return UseEmulator
                ? string.Format("http://{0}:{1}", EmulatorHost, DatabaseEmulatorPort)
                : DatabaseUrl.TrimEnd('/');
        }
    }

    /// <summary>Extra query parameter the database emulator needs to pick the project namespace.</summary>
    public static string DatabaseNamespaceQuery
    {
        get { return UseEmulator ? "ns=" + EmulatorProjectId : null; }
    }

    public static string IdentityToolkitBaseUrl
    {
        get
        {
            return UseEmulator
                ? string.Format("http://{0}:{1}/identitytoolkit.googleapis.com/v1", EmulatorHost, AuthEmulatorPort)
                : "https://identitytoolkit.googleapis.com/v1";
        }
    }

    public static string SecureTokenBaseUrl
    {
        get
        {
            return UseEmulator
                ? string.Format("http://{0}:{1}/securetoken.googleapis.com/v1", EmulatorHost, AuthEmulatorPort)
                : "https://securetoken.googleapis.com/v1";
        }
    }

    public static string EffectiveApiKey
    {
        get { return UseEmulator ? "fake-api-key" : ApiKey; }
    }
}

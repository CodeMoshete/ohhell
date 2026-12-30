using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Anonymous Firebase sign-in over the Auth REST API (the Firebase Unity SDK does not support WebGL).
/// Players never see this: the first database call signs the browser in, and the ID token is
/// refreshed in the background before it expires. The signed-in identity is not tied to a player
/// seat, so several browsers can still play as the same player.
/// </summary>
public class FirebaseAuthService
{
    // Refresh this long before the token's one-hour expiry.
    private const double REFRESH_MARGIN_SECONDS = 300;

    private string idToken;
    private string refreshToken;
    private double expiresAt;
    private bool requestInFlight;
    private readonly List<Action<string>> waiting = new List<Action<string>>();

    /// <summary>Calls onToken with a valid ID token, or with null if sign-in failed.</summary>
    public void GetIdToken(Action<string> onToken, bool forceRefresh = false)
    {
        if (!forceRefresh && idToken != null && Now < expiresAt - REFRESH_MARGIN_SECONDS)
        {
            onToken(idToken);
            return;
        }

        waiting.Add(onToken);
        if (requestInFlight)
        {
            return;
        }

        requestInFlight = true;
        if (refreshToken != null)
        {
            Refresh();
        }
        else
        {
            SignUp();
        }
    }

    private static double Now
    {
        get { return Time.realtimeSinceStartupAsDouble; }
    }

    private void SignUp()
    {
        string url = string.Format("{0}/accounts:signUp?key={1}",
            FirebaseConfig.IdentityToolkitBaseUrl, FirebaseConfig.EffectiveApiKey);
        UnityWebRequest request = Http.Create(url, "POST", "{\"returnSecureToken\":true}", "application/json");
        Http.Send(request, (response) =>
        {
            if (!Http.Succeeded(response))
            {
                Debug.LogError("Firebase anonymous sign-in failed: " + response.error + " " + response.downloadHandler.text);
                Complete(null);
                return;
            }

            JObject body = JObject.Parse(response.downloadHandler.text);
            Store((string)body["idToken"], (string)body["refreshToken"], (string)body["expiresIn"]);
            Debug.Log("Signed in to Firebase anonymously.");
            Complete(idToken);
        });
    }

    private void Refresh()
    {
        string url = string.Format("{0}/token?key={1}",
            FirebaseConfig.SecureTokenBaseUrl, FirebaseConfig.EffectiveApiKey);
        string form = "grant_type=refresh_token&refresh_token=" + UnityWebRequest.EscapeURL(refreshToken);
        UnityWebRequest request = Http.Create(url, "POST", form, "application/x-www-form-urlencoded");
        Http.Send(request, (response) =>
        {
            if (!Http.Succeeded(response))
            {
                // The refresh token can be revoked (e.g. the anonymous user was cleaned up). Start over.
                Debug.LogWarning("Firebase token refresh failed, signing in again: " + response.error);
                refreshToken = null;
                SignUp();
                return;
            }

            JObject body = JObject.Parse(response.downloadHandler.text);
            Store((string)body["id_token"], (string)body["refresh_token"], (string)body["expires_in"]);
            Complete(idToken);
        });
    }

    private void Store(string newIdToken, string newRefreshToken, string expiresInSeconds)
    {
        idToken = newIdToken;
        refreshToken = newRefreshToken;
        double lifetime;
        if (!double.TryParse(expiresInSeconds, out lifetime))
        {
            lifetime = 3600;
        }
        expiresAt = Now + lifetime;
    }

    private void Complete(string token)
    {
        requestInFlight = false;
        List<Action<string>> callbacks = new List<Action<string>>(waiting);
        waiting.Clear();
        for (int i = 0, count = callbacks.Count; i < count; ++i)
        {
            callbacks[i](token);
        }
    }
}

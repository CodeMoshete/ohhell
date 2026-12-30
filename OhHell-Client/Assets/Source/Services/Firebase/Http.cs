using System;
using System.Text;
using UnityEngine.Networking;

/// <summary>Small helpers around UnityWebRequest shared by the Firebase services.</summary>
public static class Http
{
    /// <summary>Sends the request and calls onDone on the main thread; disposes the request afterwards.</summary>
    public static void Send(UnityWebRequest request, Action<UnityWebRequest> onDone)
    {
        UnityWebRequestAsyncOperation operation = request.SendWebRequest();
        operation.completed += (op) =>
        {
            try
            {
                onDone(request);
            }
            finally
            {
                request.Dispose();
            }
        };
    }

    public static UnityWebRequest Create(string url, string method, string body, string contentType)
    {
        UnityWebRequest request = new UnityWebRequest(url, method);
        request.downloadHandler = new DownloadHandlerBuffer();
        if (body != null)
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
            request.SetRequestHeader("Content-Type", contentType);
        }
        return request;
    }

    public static bool Succeeded(UnityWebRequest request)
    {
        return request.result == UnityWebRequest.Result.Success;
    }
}

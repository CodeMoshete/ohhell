using System.Text;

/// <summary>
/// Turns display names into database keys. Must stay in sync with toKey() in firebase/admin/admin.js
/// and the key patterns in firebase/database.rules.json.
/// </summary>
public static class FirebaseKeys
{
    public const int MAX_GAME_NAME_LENGTH = 48;
    public const int MAX_PLAYER_NAME_LENGTH = 32;

    public static string ToKey(string name)
    {
        string trimmed = (name ?? string.Empty).Trim();
        StringBuilder key = new StringBuilder(trimmed.Length);
        for (int i = 0; i < trimmed.Length && key.Length < MAX_GAME_NAME_LENGTH; ++i)
        {
            char c = trimmed[i];
            bool allowed = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                c == '_' || c == '-';
            key.Append(allowed ? c : '-');
        }
        return key.Length > 0 ? key.ToString() : "-";
    }

    public static string CleanGameName(string name)
    {
        return Clean(name, MAX_GAME_NAME_LENGTH);
    }

    public static string CleanPlayerName(string name)
    {
        return Clean(name, MAX_PLAYER_NAME_LENGTH);
    }

    private static string Clean(string name, int maxLength)
    {
        string trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length > maxLength ? trimmed.Substring(0, maxLength).Trim() : trimmed;
    }
}

using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine;

public enum ClaimResult
{
    /// <summary>The action was written at the requested index.</summary>
    Won,
    /// <summary>Another browser already wrote an action at that index (e.g. a teammate sharing the seat).</summary>
    Lost,
    /// <summary>Network or server error; the action may or may not have been written.</summary>
    Failed
}

/// <summary>
/// Game-level access to the Firebase backend; replaces the old Express server.
///
/// Database layout (see firebase/database.rules.json):
///   lobby/{gameId}                 gameName, createdAt, isLaunched, isFinished, players/{key}
///   games/{gameId}/state           GameData checkpoint (JSON string), written with host actions
///   games/{gameId}/actions/{n}     Append-only action log; each index can only be written once.
///
/// Before launch, the player list lives in the lobby entry, where every joiner adds their own key, so
/// two people joining at once cannot overwrite each other. At launch the host turns it into GameData.
/// </summary>
public class GameBackendService
{
    private const int MAX_APPEND_ATTEMPTS = 6;

    private readonly RealtimeDatabase db;

    public GameBackendService()
    {
        db = new RealtimeDatabase(new FirebaseAuthService());
        // Sign in right away so the first screen loads faster.
        db.Auth.GetIdToken((token) => { });
    }

    public static string GameId(string gameName)
    {
        return FirebaseKeys.ToKey(gameName);
    }

    private static string LobbyPath(string gameName)
    {
        return "lobby/" + GameId(gameName);
    }

    private static string GamePath(string gameName)
    {
        return "games/" + GameId(gameName);
    }

    // ---------------------------------------------------------------- Lobby

    /// <summary>Live list of games for the main menu, newest first.</summary>
    public DatabaseStream WatchGamesList(Action<LobbyData> onChanged)
    {
        return new DatabaseStream(db, "lobby", (root) => onChanged(ToLobbyData(root)));
    }

    /// <summary>Creates a game with the host as its first player. Returns null if the name is taken.</summary>
    public void CreateGame(string gameName, string hostName, bool ryansTrumpRule, Action<GameData> onDone)
    {
        JObject entry = new JObject
        {
            ["gameName"] = gameName,
            ["createdAt"] = RealtimeDatabase.ServerTimestamp,
            ["isLaunched"] = false,
            ["isFinished"] = false,
            ["ryansTrumpRule"] = ryansTrumpRule,
            ["players"] = new JObject
            {
                [FirebaseKeys.ToKey(hostName)] = NewPlayerEntry(hostName, true)
            }
        };

        db.Put(LobbyPath(gameName), entry, (result) =>
        {
            if (!result.Ok)
            {
                Debug.LogWarning("Could not create game \"" + gameName + "\" (the name may be taken).");
                onDone(null);
                return;
            }
            onDone(BuildLobbyGameData(entry));
        });
    }

    /// <summary>
    /// Adds a player to a game that has not launched yet. Joining under a name that is already in the
    /// game is fine: that browser simply shares the seat. Returns null if the game cannot be joined.
    /// </summary>
    public void JoinGame(string gameName, string playerName, Action<GameData> onDone)
    {
        JoinGame(gameName, playerName, onDone, true);
    }

    private void JoinGame(string gameName, string playerName, Action<GameData> onDone, bool firstAttempt)
    {
        string playerKey = FirebaseKeys.ToKey(playerName);
        db.Get(LobbyPath(gameName), (result) =>
        {
            JToken entry = result.Ok ? result.Json : null;
            if (entry == null)
            {
                Debug.LogWarning("Game \"" + gameName + "\" no longer exists.");
                onDone(null);
                return;
            }

            JToken existing = entry["players"] != null ? entry["players"][playerKey] : null;
            if (existing != null)
            {
                if ((string)existing["name"] == playerName)
                {
                    onDone(BuildLobbyGameData(entry));
                }
                else
                {
                    Debug.LogWarning("The name \"" + playerName + "\" is too similar to \"" +
                        (string)existing["name"] + "\", which is already in this game.");
                    onDone(null);
                }
                return;
            }

            if ((bool?)entry["isLaunched"] == true)
            {
                Debug.LogWarning("Game \"" + gameName + "\" has already started.");
                onDone(null);
                return;
            }

            db.Put(LobbyPath(gameName) + "/players/" + playerKey, NewPlayerEntry(playerName, false), (write) =>
            {
                if (write.Ok || (write.IsDenied && firstAttempt))
                {
                    // On success, or if the rules said no because someone just took the same name or
                    // the game just launched, read the entry again to report what actually happened.
                    JoinGame(gameName, playerName, onDone, false);
                }
                else
                {
                    onDone(null);
                }
            });
        });
    }

    /// <summary>
    /// Saves the host's choice of Ryan's trump rule (no leading trump until trump has been played on
    /// another suit). The rules only allow this before the game launches.
    /// </summary>
    public void SetRyansTrumpRule(string gameName, bool isOn, Action<bool> onDone)
    {
        db.Put(LobbyPath(gameName) + "/ryansTrumpRule", isOn, (result) => onDone(result.Ok));
    }

    /// <summary>Live view of one game's lobby: the current player list and whether it has launched.</summary>
    public DatabaseStream WatchLobby(string gameName, Action<GameData, bool> onChanged)
    {
        return new DatabaseStream(db, LobbyPath(gameName), (entry) =>
        {
            if (entry != null)
            {
                onChanged(BuildLobbyGameData(entry), (bool?)entry["isLaunched"] == true);
            }
        });
    }

    /// <summary>
    /// Full game data: the latest checkpoint for launched games, or the lobby's player list for games
    /// that have not launched. Null if the game does not exist.
    /// </summary>
    public void GetGameState(string gameName, Action<GameData> onDone)
    {
        db.Get(LobbyPath(gameName), (result) =>
        {
            JToken entry = result.Ok ? result.Json : null;
            if (entry == null)
            {
                onDone(null);
                return;
            }

            if ((bool?)entry["isLaunched"] != true)
            {
                onDone(BuildLobbyGameData(entry));
                return;
            }

            db.Get(GamePath(gameName) + "/state", (stateResult) =>
            {
                JToken state = stateResult.Ok ? stateResult.Json : null;
                onDone(state != null ? JsonUtility.FromJson<GameData>((string)state) : null);
            });
        });
    }

    // ---------------------------------------------------------------- Actions

    /// <summary>
    /// Writes the first round's deal and launches the game, as one atomic write. If another browser in
    /// the host seat launched first, the result is Lost and that browser's deal is the one used.
    /// </summary>
    public void LaunchGame(GameData dealtGame, TableRoundBeginAction firstRound, Action<ClaimResult> onDone)
    {
        dealtGame.IsLaunched = true;
        JObject extra = new JObject { [LobbyPath(dealtGame.GameName) + "/isLaunched"] = true };
        ClaimAction(dealtGame, firstRound, 0, true, extra, onDone);
    }

    /// <summary>
    /// Writes an action at exactly this index of the log. Every browser that sees the same moment in the
    /// game computes the same index, so when several browsers share a seat only the first write lands.
    /// With saveCheckpoint, the game data is saved in the same write (as of just before this action),
    /// which is what players who join mid-game load.
    /// </summary>
    public void ClaimAction(GameData game, IGameAction action, int index, bool saveCheckpoint,
        Action<ClaimResult> onDone)
    {
        ClaimAction(game, action, index, saveCheckpoint, null, onDone);
    }

    private void ClaimAction(GameData game, IGameAction action, int index, bool saveCheckpoint,
        JObject extraUpdates, Action<ClaimResult> onDone)
    {
        string gamePath = GamePath(game.GameName);
        JObject updates = extraUpdates ?? new JObject();
        updates[gamePath + "/actions/" + index] = new JObject
        {
            ["ActionType"] = action.ActionType,
            ["ActionData"] = JsonUtility.ToJson(action)
        };
        if (saveCheckpoint)
        {
            game.CurrentActionIndex = index;
            updates[gamePath + "/state"] = JsonUtility.ToJson(game);
        }

        db.Update(updates, (result) =>
        {
            if (result.Ok)
            {
                onDone(ClaimResult.Won);
            }
            else if (result.IsDenied)
            {
                Debug.Log(action.ActionType + " #" + index + " was already taken.");
                onDone(ClaimResult.Lost);
            }
            else
            {
                onDone(ClaimResult.Failed);
            }
        });
    }

    /// <summary>
    /// Adds an action at the end of the log, whatever its index turns out to be. Use this for actions that
    /// can happen at the same time as other players' actions, such as bids.
    /// </summary>
    public void AppendAction(GameData game, IGameAction action, int firstIndexToTry, Action<ClaimResult> onDone)
    {
        AppendAction(game, action, firstIndexToTry, 1, onDone);
    }

    private void AppendAction(GameData game, IGameAction action, int index, int attempt, Action<ClaimResult> onDone)
    {
        ClaimAction(game, action, index, false, (result) =>
        {
            if (result != ClaimResult.Lost || attempt >= MAX_APPEND_ATTEMPTS)
            {
                onDone(result);
                return;
            }

            // Someone else wrote at that index; find the current end of the log and try there.
            db.Get(GamePath(game.GameName) + "/actions", (keys) =>
            {
                if (!keys.Ok)
                {
                    onDone(ClaimResult.Failed);
                    return;
                }
                AppendAction(game, action, Math.Max(index + 1, NextIndex(keys.Json)), attempt + 1, onDone);
            }, "shallow=true");
        });
    }

    /// <summary>Marks the game finished and saves its final state.</summary>
    public void FinishGame(GameData game, Action<bool> onDone)
    {
        JObject updates = new JObject
        {
            [GamePath(game.GameName) + "/state"] = JsonUtility.ToJson(game),
            [LobbyPath(game.GameName) + "/isFinished"] = true
        };
        db.Update(updates, (result) => onDone(result.Ok));
    }

    /// <summary>
    /// Calls onNewActions with each new run of actions from startIndex on, in order, along with the index
    /// after the last one delivered.
    /// </summary>
    public DatabaseStream WatchActions(string gameName, int startIndex, Action<List<IGameAction>, int> onNewActions)
    {
        int nextIndex = startIndex;
        return new DatabaseStream(db, GamePath(gameName) + "/actions", (actionsToken) =>
        {
            JObject actions = actionsToken as JObject;
            List<IGameAction> newActions = new List<IGameAction>();
            int firstNew = nextIndex;
            JToken record;
            while (actions != null && (record = actions[nextIndex.ToString()]) != null)
            {
                IGameAction action = GameActionFactory.Create(
                    (string)record["ActionType"], (string)record["ActionData"]);
                if (action != null)
                {
                    newActions.Add(action);
                }
                nextIndex++;
            }

            if (nextIndex > firstNew)
            {
                onNewActions(newActions, nextIndex);
            }
        });
    }

    // ---------------------------------------------------------------- Helpers

    private static JObject NewPlayerEntry(string name, bool isHost)
    {
        return new JObject
        {
            ["name"] = name,
            ["isHost"] = isHost,
            ["joinedAt"] = RealtimeDatabase.ServerTimestamp
        };
    }

    private static int NextIndex(JToken shallowKeys)
    {
        int next = 0;
        JObject keys = shallowKeys as JObject;
        if (keys != null)
        {
            foreach (JProperty key in keys.Properties())
            {
                int index;
                if (int.TryParse(key.Name, out index) && index + 1 > next)
                {
                    next = index + 1;
                }
            }
        }
        return next;
    }

    private static long Timestamp(JToken value)
    {
        return value != null && value.Type == JTokenType.Integer ? (long)value : long.MaxValue;
    }

    private static LobbyData ToLobbyData(JToken root)
    {
        List<KeyValuePair<long, GameDataSimple>> games = new List<KeyValuePair<long, GameDataSimple>>();
        JObject all = root as JObject;
        if (all != null)
        {
            foreach (JProperty property in all.Properties())
            {
                JToken entry = property.Value;
                JObject players = entry["players"] as JObject;
                GameDataSimple game = new GameDataSimple
                {
                    gameName = (string)entry["gameName"] ?? property.Name,
                    playerCount = players != null ? players.Count : 0,
                    isLaunched = (bool?)entry["isLaunched"] == true,
                    isFinished = (bool?)entry["isFinished"] == true,
                    ryansTrumpRule = (bool?)entry["ryansTrumpRule"] == true
                };
                games.Add(new KeyValuePair<long, GameDataSimple>(Timestamp(entry["createdAt"]), game));
            }
        }

        games.Sort((a, b) => b.Key.CompareTo(a.Key));
        LobbyData lobby = new LobbyData { ActiveGames = new List<GameDataSimple>() };
        for (int i = 0, count = games.Count; i < count; ++i)
        {
            lobby.ActiveGames.Add(games[i].Value);
        }
        return lobby;
    }

    /// <summary>GameData for a game in the lobby: the host first, then everyone else in join order.</summary>
    private static GameData BuildLobbyGameData(JToken entry)
    {
        List<JToken> players = new List<JToken>();
        JObject playerEntries = entry["players"] as JObject;
        if (playerEntries != null)
        {
            foreach (JProperty property in playerEntries.Properties())
            {
                players.Add(property.Value);
            }
        }

        players.Sort((a, b) =>
        {
            bool aHost = (bool?)a["isHost"] == true;
            bool bHost = (bool?)b["isHost"] == true;
            if (aHost != bHost)
            {
                return aHost ? -1 : 1;
            }
            return Timestamp(a["joinedAt"]).CompareTo(Timestamp(b["joinedAt"]));
        });

        GameData game = new GameData();
        game.GameName = (string)entry["gameName"];
        game.IsLaunched = (bool?)entry["isLaunched"] == true;
        game.IsFinished = (bool?)entry["isFinished"] == true;
        game.Players = new List<PlayerData>();
        game.RyansTrumpRule = (bool?)entry["ryansTrumpRule"] == true;
        for (int i = 0, count = players.Count; i < count; ++i)
        {
            PlayerData player = new PlayerData();
            player.PlayerName = (string)players[i]["name"];
            player.IsHost = (bool?)players[i]["isHost"] == true;
            game.Players.Add(player);
        }

        // Round-trip through JsonUtility so nested fields (e.g. each player's CurrentRoundCard) are filled
        // in exactly as they are for game data loaded from the database.
        return JsonUtility.FromJson<GameData>(JsonUtility.ToJson(game));
    }
}

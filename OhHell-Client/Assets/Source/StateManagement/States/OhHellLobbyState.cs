using Game.Controllers.Interfaces;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public struct OhHellLobbyLoadParams
{
    public GameData GameData;
    public Action<GameData,  string> OnGameLaunched;
    public string LocalPlayerName;

    public OhHellLobbyLoadParams(
        GameData gameData, 
        Action<GameData, string> onGameLaunched, 
        string localPlayerName)
    {
        GameData = gameData;
        OnGameLaunched = onGameLaunched;
        LocalPlayerName = localPlayerName;
    }
}

public class OhHellLobbyState : IStateController
{
    private GameObject lobbyUi;
    private GameLobbyScreen lobbyScreen;
    private GameData gameData;
    private Action<GameData, string> onLaunchGame;
    private string localPlayerName;
    private DatabaseStream lobbyStream;
    private bool isLaunching;

    public void Load(Action onLoadedCallback, object passedParams)
    {
        OhHellLobbyLoadParams loadParams = (OhHellLobbyLoadParams)passedParams;
        gameData = loadParams.GameData;
        onLaunchGame = loadParams.OnGameLaunched;
        localPlayerName = loadParams.LocalPlayerName;

        Transform gameUiLayer = GameObject.Find("GameUILayer").transform;
        lobbyUi = GameObject.Instantiate(Resources.Load<GameObject>("GameLobbyScreen"), gameUiLayer);
        lobbyScreen = lobbyUi.GetComponent<GameLobbyScreen>();
        lobbyScreen.Initialize(gameData, gameData.GetPlayerByName(localPlayerName), LaunchGame, SetRyansTrumpRule);
        lobbyUi.SetActive(false);

        onLoadedCallback();
    }

    public void Start()
    {
        lobbyUi.SetActive(true);
        lobbyStream = Service.Backend.WatchLobby(gameData.GameName, OnLobbyChanged);
        Debug.Log("Lobby started!");
    }

    private void OnLobbyChanged(GameData lobbyGame, bool isLaunched)
    {
        if (isLaunching)
        {
            return;
        }

        if (!isLaunched)
        {
            gameData = lobbyGame;
            lobbyScreen.RefreshPlayerList(gameData);
            return;
        }

        // The host launched the game: load its first deal and go.
        isLaunching = true;
        StopWatchingLobby();
        Service.Backend.GetGameState(gameData.GameName, (launchedGame) =>
        {
            if (launchedGame != null)
            {
                Debug.Log("Game started!");
                onLaunchGame(launchedGame, localPlayerName);
            }
            else
            {
                Debug.LogError("Could not load the launched game.");
            }
        });
    }

    private void SetRyansTrumpRule(bool isOn)
    {
        Service.Backend.SetRyansTrumpRule(gameData.GameName, isOn, (ok) =>
        {
            if (!ok)
            {
                Debug.LogWarning("Could not save the trump rule setting.");
            }
        });
    }

    private void LaunchGame()
    {
        if (isLaunching)
        {
            return;
        }

        isLaunching = true;
        StopWatchingLobby();
        Service.Backend.GetGameState(gameData.GameName, (latestGame) =>
        {
            if (latestGame == null)
            {
                Debug.LogError("Could not load the game to launch it.");
                isLaunching = false;
                lobbyStream = Service.Backend.WatchLobby(gameData.GameName, OnLobbyChanged);
                return;
            }

            // The host's toggle is the final word, even if its save hasn't landed yet.
            if (!latestGame.IsLaunched)
            {
                latestGame.RyansTrumpRule = lobbyScreen.RyansTrumpRule;
            }

            // Playing alone adds a placeholder opponent, as before.
            if (!latestGame.IsLaunched && latestGame.Players.Count == 1)
            {
                PlayerData dummyPlayer = new PlayerData();
                dummyPlayer.PlayerName = "dummy";
                dummyPlayer.CurrentRoundCard = Card.DefaultCard;
                latestGame.Players.Add(dummyPlayer);
            }
            onLaunchGame(latestGame, localPlayerName);
        });
    }

    private void StopWatchingLobby()
    {
        if (lobbyStream != null)
        {
            lobbyStream.Dispose();
            lobbyStream = null;
        }
    }

    public void Unload()
    {
        StopWatchingLobby();
        GameObject.Destroy(lobbyUi);
    }
}

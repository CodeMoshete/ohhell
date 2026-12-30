using Game.Controllers.Interfaces;
using System;
using System.Collections.Generic;
using UnityEngine;

public struct MainMenuLoadParams
{
    public Action<GameData, string> OnJoinGame;
    public Action<GameData, string> OnLaunchGame;

    public MainMenuLoadParams(
        Action<GameData, string> onJoinGame, 
        Action<GameData, string> onLaunchGame)
    {
        OnJoinGame = onJoinGame;
        OnLaunchGame = onLaunchGame;
    }
}

public class MainMenuState : IStateController
{
    private GameObject mainMenuUi;
    private MainMenuScreen mainMenuScreen;
    private Action<GameData, string> onJoinGame;
    private Action<GameData, string> launchGame;
    private DatabaseStream gamesListStream;
    private bool didJoinGame;

    public void Load(Action onLoadedCallback, object passedParams)
    {
        MainMenuLoadParams loadParams = (MainMenuLoadParams)passedParams;
        onJoinGame = loadParams.OnJoinGame;
        launchGame = loadParams.OnLaunchGame;

        Transform gameUiLayer = GameObject.Find("GameUILayer").transform;
        mainMenuUi = GameObject.Instantiate(Resources.Load<GameObject>("MainMenu"), gameUiLayer);
        mainMenuScreen = mainMenuUi.GetComponent<MainMenuScreen>();

        // The games list updates live; the first update finishes loading the screen.
        bool isInitialized = false;
        gamesListStream = Service.Backend.WatchGamesList((lobbyData) =>
        {
            if (!isInitialized)
            {
                isInitialized = true;
                mainMenuScreen.Initialize(lobbyData, JoinGame, JoinGameInProgress, CreateGame);
                onLoadedCallback();
            }
            else if (!didJoinGame)
            {
                mainMenuScreen.RefreshLobbyContent(lobbyData);
            }
        });
    }

    public void Start()
    {
        Debug.Log("Main menu loaded!");
    }

    public void CreateGame(string gameName, string playerName, bool ryansTrumpRule)
    {
        gameName = FirebaseKeys.CleanGameName(gameName);
        playerName = FirebaseKeys.CleanPlayerName(playerName);
        Service.Backend.CreateGame(gameName, playerName, ryansTrumpRule, (game) =>
        {
            if (game != null && !didJoinGame)
            {
                didJoinGame = true;
                onJoinGame(game, playerName);
            }
        });
    }

    public void JoinGame(string gameName, string localPlayerName)
    {
        localPlayerName = FirebaseKeys.CleanPlayerName(localPlayerName);
        Service.Backend.JoinGame(gameName, localPlayerName, (game) =>
        {
            if (game != null && !didJoinGame)
            {
                didJoinGame = true;
                onJoinGame(game, localPlayerName);
            }
        });
    }

    private void JoinGameInProgress(GameData game, string playerName)
    {
        didJoinGame = true;
        launchGame(game, playerName);
    }

    public void Unload()
    {
        if (gamesListStream != null)
        {
            gamesListStream.Dispose();
        }
        GameObject.Destroy(mainMenuUi);
    }
}

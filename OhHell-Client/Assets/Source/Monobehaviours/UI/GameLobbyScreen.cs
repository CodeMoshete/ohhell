using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class GameLobbyScreen : MonoBehaviour
{
    public Transform PlayerListContainer;
    public GameObject HostWelcomeText;
    public GameObject PlayerWelcomeText;
    public Button LaunchGameButton;
    public Text GameNameText;
    public Text PlayerCountText;
    public Toggle RyansTrumpRuleToggle;

    public GameObject PlayerNameEntryPrefab;
    private List<GameObject> nameEntries;
    private PlayerData localPlayer;

    private Action onLaunchGame;
    private Action<bool> onRyansTrumpRuleChanged;

    /// <summary>The trump rule as currently shown (for the host, their latest choice).</summary>
    public bool RyansTrumpRule
    {
        get { return RyansTrumpRuleToggle.isOn; }
    }

    public void Initialize(
        GameData gameData, PlayerData localPlayer, Action onLaunchGame, Action<bool> onRyansTrumpRuleChanged)
    {
        this.onLaunchGame = onLaunchGame;
        this.onRyansTrumpRuleChanged = onRyansTrumpRuleChanged;

        this.localPlayer = localPlayer;
        GameNameText.text = string.Format("Game Name: {0}", gameData.GameName);
        PlayerCountText.text = string.Format("Players: {0}", gameData.Players.Count);

        LaunchGameButton.onClick.AddListener(LaunchGame);
        LaunchGameButton.gameObject.SetActive(localPlayer.IsHost);

        PlayerWelcomeText.SetActive(!localPlayer.IsHost);
        HostWelcomeText.SetActive(localPlayer.IsHost);

        // Everyone sees the setting; only the host can change it.
        RyansTrumpRuleToggle.interactable = localPlayer.IsHost;
        RyansTrumpRuleToggle.onValueChanged.AddListener(OnRyansTrumpRuleToggled);

        nameEntries = new List<GameObject>();
        RefreshPlayerList(gameData);
    }

    private void OnRyansTrumpRuleToggled(bool isOn)
    {
        if (localPlayer.IsHost && onRyansTrumpRuleChanged != null)
        {
            onRyansTrumpRuleChanged(isOn);
        }
    }

    private void LaunchGame()
    {
        onLaunchGame();
    }

    public void RefreshPlayerList(GameData gameData)
    {
        for (int i = 0, count = nameEntries.Count; i < count; ++i)
        {
            GameObject.Destroy(nameEntries[i]);
        }
        nameEntries.Clear();

        int numPlayers = gameData.Players.Count;
        for (int i = 0; i < numPlayers; ++i)
        {
            GameObject playerEntry =
                GameObject.Instantiate(PlayerNameEntryPrefab, PlayerListContainer);
            PlayerNameItem namePanel = playerEntry.GetComponent<PlayerNameItem>();
            namePanel.SetName(gameData.Players[i].PlayerName);
            nameEntries.Add(playerEntry);
        }
        // Mirror the saved setting without firing the change handler (which would save it again).
        RyansTrumpRuleToggle.SetIsOnWithoutNotify(gameData.RyansTrumpRule);

        PlayerCountText.text = string.Format("Players: {0}", numPlayers);
    }
}

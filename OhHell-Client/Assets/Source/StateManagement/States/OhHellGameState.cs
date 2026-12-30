using Game.Controllers.Interfaces;
using System;
using System.Collections.Generic;
using UnityEngine;

public struct OhHellGameLoadParams
{
    public GameData GameData;
    public Action OnGameExit;
    public string LocalPlayerName;

    public OhHellGameLoadParams(
        GameData gameData, Action onGameExit, string localPlayerName)
    {
        GameData = gameData;
        OnGameExit = onGameExit;
        LocalPlayerName = localPlayerName;
    }
}

public class OhHellGameState : IStateController
{
    private const float HOST_ACTION_RETRY_DELAY = 2f;
    private const int HOST_ACTION_MAX_ATTEMPTS = 4;
    private const float REJECTED_PLAY_RECHECK_DELAY = 1.5f;
    private Action onLoaded;
    private GameObject gameUi;
    private GameScreen gameScreen;
    private GameData gameData;
    private PlayerData localPlayer;

    // Number of actions received from the action log so far.
    private int seenActionIndex;
    // Log index of the action currently being applied.
    private int processingIndex;
    private Queue<IGameAction> currentPendingActions;
    private DatabaseStream actionStream;

    private Card currentSelectedCard;
    private Card autoPlayCard;
    private bool wouldAutoPlayCardWin;

    public void Load(Action onLoadedCallback, object passedParams)
    {
        onLoaded = onLoadedCallback;
        OhHellGameLoadParams loadParams = (OhHellGameLoadParams)passedParams;
        gameData = loadParams.GameData;
        localPlayer = gameData.GetPlayerByName(loadParams.LocalPlayerName);

        Service.EventManager.AddListener(EventId.RoundBegun, OnRoundBegun);
        Service.EventManager.AddListener(EventId.RemoteCardPlayed, OnRemoteCardPlayed);
        Service.EventManager.AddListener(EventId.RemoteTurnEnded, OnRemoteTurnEnded);
        Service.EventManager.AddListener(EventId.RemoteRoundEnded, OnRemoteRoundEnded);
        Service.EventManager.AddListener(EventId.GameEnded, OnGameEnded);
        Service.EventManager.AddListener(EventId.LocalBidPlaced, OnLocalBidPlaced);
        Service.EventManager.AddListener(EventId.RemoteBidPlaced, OnRemoteBidPlaced);
        Service.EventManager.AddListener(EventId.OnShowScoresClicked, ShowScores);
        Service.EventManager.AddListener(EventId.BidAdjusted, AdjustBid);

        Transform gameUiLayer = GameObject.Find("GameUILayer").transform;
        gameUi = GameObject.Instantiate(
            Resources.Load<GameObject>("GameScreen"), 
            gameUiLayer);
        gameUi.SetActive(false);
        gameScreen = gameUi.GetComponent<GameScreen>();

        if (!gameData.IsLaunched && localPlayer.IsHost)
        {
            // The host is launching the game: deal the first round and claim the first action.
            gameData.CurrentDealerIndex = gameData.Players.IndexOf(localPlayer);
            gameData.IsLaunched = true;
            DealCards();
            TableRoundBeginAction beginRoundAction = CreateRoundBeginAction(0);
            LaunchGame(beginRoundAction, 1);
        }
        else
        {
            // Joining a launched game, either from the lobby or in progress: load the latest checkpoint
            // and replay the actions written since.
            SyncGameState(() =>
            {
                seenActionIndex = gameData.CurrentActionIndex;
                onLoaded();
            });
        }
    }

    private void LaunchGame(TableRoundBeginAction beginRoundAction, int attempt)
    {
        Service.Backend.LaunchGame(gameData, beginRoundAction, (result) =>
        {
            if (result == ClaimResult.Failed && attempt < HOST_ACTION_MAX_ATTEMPTS)
            {
                Service.TimerManager.CreateTimer(HOST_ACTION_RETRY_DELAY,
                    (cookie) => LaunchGame(beginRoundAction, attempt + 1), null);
                return;
            }

            if (result == ClaimResult.Failed)
            {
                Debug.LogError("Could not launch the game.");
            }

            // Won or Lost, the first action in the log is the deal everyone plays; it is applied when
            // the action log delivers it.
            seenActionIndex = 0;
            onLoaded();
        });
    }

    public void Start()
    {
        currentPendingActions = new Queue<IGameAction>();
        gameUi.SetActive(true);
        processingIndex = seenActionIndex - 1;
        actionStream = Service.Backend.WatchActions(gameData.GameName, seenActionIndex, ApplyNewGameActions);

        bool isFirstCard = gameData.CurrentLeaderIndex == gameData.CurrentPlayerTurnIndex;
        gameScreen.SyncGameState(gameData, localPlayer, isFirstCard);
        Service.EventManager.AddListener(EventId.CardSelected, OnCardSelected);
        Service.EventManager.AddListener(EventId.AutoPlayCardSelected, OnAutoPlayCardSelected);
        Service.EventManager.AddListener(EventId.PlayCardPressed, OnLocalCardPlayed);
        Debug.Log("Game started!");
    }

    private void DealCards()
    {
        Debug.Log("Dealing cards...");
        int playerCount = gameData.Players.Count;
        int totalCardsNeeded = playerCount * 7;
        uint numDecks = (uint)Mathf.CeilToInt((float)totalCardsNeeded / 52f);
        int dealerIndex = gameData.CurrentDealerIndex;
        CardDeck newDeck = new CardDeck(numDecks);
        newDeck.Shuffle();

        for (int i = 0, count = gameData.NumCardsToDeal; i < count; ++i)
        {
            for (int j = 0; j < playerCount; ++j)
            {
                int playerIndex = (dealerIndex + j) % (playerCount);
                gameData.Players[playerIndex].CurrentHand.Add(newDeck.DealCard());
            }
        }

        for (int j = 0; j < playerCount; ++j)
        {
            gameData.Players[j].CurrentBid = -1;
        }

        gameData.CurrentTrumpCard = newDeck.DealCard();
        // New deal: trump hasn't been played on another suit yet. Travels to every client in the
        // round's embedded game state.
        gameData.HasTrumpBeenPlayedThisRound = false;
        gameData.CurrentPlayerTurnIndex = 
            (dealerIndex == playerCount - 1) ? 0 : dealerIndex + 1;
        gameData.CurrentLeaderIndex = gameData.CurrentPlayerTurnIndex;
        dealerIndex = (dealerIndex == playerCount - 1) ? 0 : dealerIndex + 1;
        gameData.CurrentDealerIndex = dealerIndex;
    }

    private bool ShowScores(object cookie)
    {
        gameScreen.ShowScoreSheet(gameData);
        return true;
    }

    private bool AdjustBid(object cookie)
    {
        AdjustBidAction actionData = (AdjustBidAction)cookie;
        gameData.Players[actionData.PlayerId].Bids[actionData.HandNum] = actionData.BidNum;
        if (actionData.HandNum == gameData.CurrentRoundNumber)
        {
            gameData.Players[actionData.PlayerId].CurrentBid = actionData.BidNum;
        }
        gameScreen.SyncGameState(gameData, localPlayer);
        return true;
    }

    private void SyncGameState(Action onSynced)
    {
        Service.Backend.GetGameState(gameData.GameName, (latestGame) =>
        {
            if (latestGame == null)
            {
                Debug.LogError("Could not load game " + gameData.GameName);
                return;
            }

            gameData = latestGame;
            localPlayer = gameData.GetPlayerByName(localPlayer.PlayerName);
            bool isFirstCard = gameData.CurrentLeaderIndex == gameData.CurrentPlayerTurnIndex;
            gameScreen.SyncGameState(gameData, localPlayer, isFirstCard);

            if (onSynced != null)
            {
                onSynced();
            }
        });
    }

    private void ApplyNewGameActions(List<IGameAction> newActions, int nextIndex)
    {
        seenActionIndex = nextIndex;
        bool areActionsRunning = currentPendingActions.Count > 0;
        for (int i = 0, count = newActions.Count; i < count; ++i)
        {
            Debug.Log("ENQUEUE ACTION: " + newActions[i].ActionType);
            currentPendingActions.Enqueue(newActions[i]);
            if (newActions[i].ActionType == "TableGameEndAction")
            {
                StopWatchingActions();
            }
        }

        if (!areActionsRunning)
        {
            InvokeNextAction();
        }
    }

    private void InvokeNextAction()
    {
        if (currentPendingActions.Count > 0)
        {
            IGameAction nextAction = currentPendingActions.Dequeue();
            processingIndex = seenActionIndex - currentPendingActions.Count - 1;
            Debug.Log("EXECUTE ACTION #" + processingIndex + ": " + nextAction.ActionType);
            nextAction.ExecuteAction(InvokeNextAction);
        }
    }

    private void StopWatchingActions()
    {
        if (actionStream != null)
        {
            actionStream.Dispose();
            actionStream = null;
        }
    }

    private TableRoundBeginAction CreateRoundBeginAction(int index)
    {
        gameData.CurrentActionIndex = index;
        TableRoundBeginAction roundBeginAction = new TableRoundBeginAction();
        roundBeginAction.IsRoundBegun = true;
        roundBeginAction.GameState = JsonUtility.ToJson(gameData);
        return roundBeginAction;
    }

    /// <summary>
    /// Writes a table action (round begin, trick end, round end) at exactly this index, together with a
    /// checkpoint of the game. If several browsers share the host seat they all compute the same index,
    /// and only the first write lands; the others get Lost and simply carry on.
    /// </summary>
    private void ClaimHostAction(IGameAction action, int index, int attempt = 1)
    {
        Service.Backend.ClaimAction(gameData, action, index, true, (result) =>
        {
            if (result == ClaimResult.Failed && attempt < HOST_ACTION_MAX_ATTEMPTS)
            {
                Service.TimerManager.CreateTimer(HOST_ACTION_RETRY_DELAY,
                    (cookie) => ClaimHostAction(action, index, attempt + 1), null);
            }
            else if (result == ClaimResult.Failed)
            {
                Debug.LogError("Could not send " + action.ActionType + " #" + index);
            }
        });
    }

    private bool OnRoundBegun(object cookie)
    {
        TableRoundBeginAction roundBeginAction = (TableRoundBeginAction)cookie;
        if (!string.IsNullOrEmpty(roundBeginAction.GameState))
        {
            gameData = JsonUtility.FromJson<GameData>(roundBeginAction.GameState);
            localPlayer = gameData.GetPlayerByName(localPlayer.PlayerName);
        }
        gameScreen.SyncGameState(gameData, localPlayer, true);
        gameScreen.BeginBidding(gameData, localPlayer);
        return false;
    }

    private bool OnLocalBidPlaced(object cookie)
    {
        PlayerBidAction bidAction = new PlayerBidAction();
        bidAction.PlayerBid = (int)cookie;
        bidAction.PlayerIndex = gameData.Players.IndexOf(localPlayer);
        // Bids can land at the same time as other players' bids, so append wherever the log ends.
        // If a teammate sharing this seat already bid, the client ignores the second bid.
        Service.Backend.AppendAction(gameData, bidAction, seenActionIndex, (result) =>
        {
            if (result == ClaimResult.Failed)
            {
                string msg = "Your bid didn't reach the server. Please place it again.";
                Service.EventManager.SendEvent(EventId.ShowCardNotification, msg);
                gameScreen.BeginBidding(gameData, localPlayer);
            }
        });
        return true;
    }

    private bool OnRemoteBidPlaced(object cookie)
    {
        PlayerBidAction bidAction = (PlayerBidAction)cookie;
        PlayerData player = gameData.Players[bidAction.PlayerIndex];
        if (player.Bids.Count == gameData.CurrentRoundNumber)
        {
            player.CurrentBid = bidAction.PlayerBid;
            player.Bids.Add(bidAction.PlayerBid);
            player.Tricks.Add(0);
            Debug.Log("Player " + player.PlayerName + " placed a bid of " + player.CurrentBid + ". " + gameData.AllBidsPlaced);
        }
        else
        {
            Debug.LogWarning("Player " + player.PlayerName + " tried to bid again: " + bidAction.PlayerBid);
        }

        if (gameData.AllBidsPlaced)
        {
            Debug.Log("All bids placed!");
            gameScreen.EndBidding();
            gameScreen.SyncGameState(gameData, localPlayer, true);
        }
        return true;
    }

    private bool OnCardSelected(object cookie)
    {
        CardView selectedCard = (CardView)cookie;
        currentSelectedCard = selectedCard.CardData;
        return false;
    }

    private bool OnAutoPlayCardSelected(object cookie)
    {
        CardView autoPlayCard = (CardView)cookie;
        this.autoPlayCard = autoPlayCard.CardData;
        wouldAutoPlayCardWin = gameData.GetWillCardTakeLead(autoPlayCard.CardData);
        return false;
    }

    private bool OnLocalCardPlayed(object cookie)
    {
        if (currentSelectedCard != null && gameData.IsCardValid(currentSelectedCard, localPlayer))
        {
            PlayerTurnAction turnAction = new PlayerTurnAction();
            turnAction.CardPlayed = currentSelectedCard;
            turnAction.PlayerIndex = gameData.Players.IndexOf(localPlayer);
            gameScreen.CardPlayed();
            // The card goes right after the last action applied here (autoplay can fire while later
            // actions are still queued). Only one write can take that slot, so a teammate sharing this
            // seat can't play a second card for the same turn.
            Service.Backend.ClaimAction(gameData, turnAction, processingIndex + 1, false, (result) =>
            {
                if (result == ClaimResult.Won)
                {
                    return;
                }

                if (result == ClaimResult.Failed)
                {
                    string msg = "Your card didn't reach the server. Please play it again.";
                    Service.EventManager.SendEvent(EventId.ShowCardNotification, msg);
                }

                // If nobody else's play arrives, it is still this player's turn: give the hand back.
                Service.TimerManager.CreateTimer(REJECTED_PLAY_RECHECK_DELAY, (c) => RestoreHandIfStillOurTurn(), null);
            });
            currentSelectedCard = null;
            autoPlayCard = null;
            gameScreen.DisableHand();
        }
        else if (currentSelectedCard == null)
        {
            string msg = "Select a card to play before clicking the submit button.";
            Service.EventManager.SendEvent(EventId.ShowCardNotification, msg);
        }
        return false;
    }

    private void RestoreHandIfStillOurTurn()
    {
        bool isOurTurn = currentPendingActions.Count == 0 &&
            gameData.Players[gameData.CurrentPlayerTurnIndex].PlayerName == localPlayer.PlayerName;
        if (isOurTurn)
        {
            bool isFirstCard = gameData.CurrentLeaderIndex == gameData.CurrentPlayerTurnIndex;
            gameScreen.SyncGameState(gameData, localPlayer, isFirstCard);
        }
    }

    private bool OnRemoteCardPlayed(object cookie)
    {
        PlayerTurnAction turn = (PlayerTurnAction)cookie;
        PlayerData turnPlayer = gameData.Players[turn.PlayerIndex];
        PlayerData lastTurnLeader = gameData.TurnLeader;
        gameData.RecordCardPlayed(turn.CardPlayed);
        turnPlayer.PlayCardFromHand(turn.CardPlayed);

        if (autoPlayCard != null && turnPlayer != localPlayer)
        {
            bool newAutoPlayCardState = gameData.GetWillCardTakeLead(autoPlayCard);
            if (newAutoPlayCardState != wouldAutoPlayCardWin)
            {
                string msg = "Your autoplay card has been reset because it would no longer win the hand.";
                Service.EventManager.SendEvent(EventId.ShowCardNotification, msg);
                autoPlayCard = null;
                wouldAutoPlayCardWin = false;
            }
        }

        gameData.IncrementTurnCounter();
        Debug.Log("Processed player turn: " + turnPlayer.PlayerName + ", new index: " + gameData.CurrentPlayerTurnIndex);
        PlayerData nextPlayer = gameData.Players[gameData.CurrentPlayerTurnIndex];

        if (nextPlayer.PlayerName == 
            gameData.Players[gameData.CurrentLeaderIndex].PlayerName)
        {
            gameScreen.SetHighCard(gameData);
            // Award trick.
            if (localPlayer.IsHost && currentPendingActions.Count == 0)
            {
                Debug.Log("End of turns!");
                // Start next table turn.
                TableTurnEndAction turnEndAction = new TableTurnEndAction();
                turnEndAction.IsEndOfTurn = true;
                ClaimHostAction(turnEndAction, processingIndex + 1);
            }
            return false;
        }

        gameScreen.SyncGameState(gameData, localPlayer, false, autoPlayCard);

        if (nextPlayer == localPlayer && autoPlayCard != null)
        {
            currentSelectedCard = autoPlayCard;
            Service.EventManager.SendEvent(EventId.PlayCardPressed, null);
        }
        return false;
    }

    private bool OnRemoteTurnEnded(object cookie)
    {
        gameData.TurnLeader.CurrentTricks++;
        gameScreen.ShowHandResult(gameData);

        gameData.CurrentLeaderIndex = gameData.Players.IndexOf(gameData.TurnLeader);
        gameData.CurrentPlayerTurnIndex = gameData.CurrentLeaderIndex;
        gameData.ClearTable();

        // The round end, if any, belongs right after this action. Fixing the index now means a host
        // replaying old actions (e.g. after rejoining) can't add a second round end later.
        int roundEndIndex = processingIndex + 1;
        bool isCaughtUp = currentPendingActions.Count == 0;
        Service.TimerManager.CreateTimer(5f, (timerCookie) =>
        {
            if (gameData.RoundOver)
            {
                if (localPlayer.IsHost && isCaughtUp)
                {
                    TableRoundEndAction roundEndAction = new TableRoundEndAction();
                    roundEndAction.IsRoundEnded = true;
                    ClaimHostAction(roundEndAction, roundEndIndex);
                }
            }
            else
            {
                gameScreen.HideHandresult();
            }
            gameScreen.SyncGameState(gameData, localPlayer, true);
        }, null);

        return false;
    }

    private bool OnRemoteRoundEnded(object cookie)
    {
        for (int i = 0, count = gameData.Players.Count; i < count; ++i)
        {
            PlayerData player = gameData.Players[i];
            player.Tricks[player.Tricks.Count - 1] = player.CurrentTricks;
            player.CurrentTricks = 0;
        }

        bool isGameOver = gameData.CurrentRoundNumber >= 12;
        if (!isGameOver)
        {
            gameData.CurrentRoundNumber++;
        }

        gameScreen.HideHandresult();
        gameScreen.ShowRoundResult(gameData, isGameOver);
        if (localPlayer.IsHost && currentPendingActions.Count == 0)
        {
            if (!isGameOver)
            {
                DealCards();
                int roundBeginIndex = processingIndex + 1;
                ClaimHostAction(CreateRoundBeginAction(roundBeginIndex), roundBeginIndex);
            }
            else
            {
                // Game over!
                gameData.IsFinished = true;
                Service.Backend.FinishGame(gameData, (ok) =>
                {
                    Debug.Log(ok ? "Game Over!" : "Game over, but the final state could not be saved.");
                });
            }
        }
        return false;
    }

    private bool OnGameEnded(object cookie)
    {
        return false;
    }

    public void Unload()
    {
        StopWatchingActions();
        GameObject.Destroy(gameUi);
    }
}

using UnityEngine;

/// <summary>
/// Rebuilds game actions from the action log. An explicit list (rather than Type.GetType reflection)
/// keeps WebGL code stripping from removing action types that are only ever received, such as
/// AdjustBidAction, which only the admin tool sends.
/// </summary>
public static class GameActionFactory
{
    public static IGameAction Create(string actionType, string actionData)
    {
        IGameAction action;
        switch (actionType)
        {
            case "PlayerBidAction": action = new PlayerBidAction(); break;
            case "PlayerTurnAction": action = new PlayerTurnAction(); break;
            case "TableRoundBeginAction": action = new TableRoundBeginAction(); break;
            case "TableTurnEndAction": action = new TableTurnEndAction(); break;
            case "TableRoundEndAction": action = new TableRoundEndAction(); break;
            case "TableGameEndAction": action = new TableGameEndAction(); break;
            case "AdjustBidAction": action = new AdjustBidAction(); break;
            default:
                // Still return an action so every entry in the log takes up exactly one index.
                Debug.LogError("Unknown game action type: " + actionType);
                return new UnknownAction(actionType);
        }

        action.PopulateFromJson(actionData);
        return action;
    }

    private class UnknownAction : IGameAction
    {
        private readonly string actionType;

        public UnknownAction(string actionType)
        {
            this.actionType = actionType;
        }

        public string ActionType
        {
            get { return actionType; }
        }

        public void ExecuteAction(System.Action onDone)
        {
            onDone();
        }

        public void PopulateFromJson(string json)
        {
        }
    }
}

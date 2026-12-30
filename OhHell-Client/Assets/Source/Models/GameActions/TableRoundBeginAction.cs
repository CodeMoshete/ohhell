using System;
using UnityEngine;

public class TableRoundBeginAction : IGameAction
{
    public string ActionType
    {
        get
        {
            return "TableRoundBeginAction";
        }
    }

    public bool IsRoundBegun;

    /// <summary>
    /// The host's GameData for the new round (JSON), including everyone's dealt hand. Carrying it in the
    /// action means every client starts the round from exactly the deal that won the write.
    /// </summary>
    public string GameState;

    public void ExecuteAction(Action onDone)
    {
        Service.EventManager.SendEvent(EventId.RoundBegun, this);
        onDone();
    }

    public void PopulateFromJson(string json)
    {
        TableRoundBeginAction parsedAction = JsonUtility.FromJson<TableRoundBeginAction>(json);
        IsRoundBegun = parsedAction.IsRoundBegun;
        GameState = parsedAction.GameState;
    }
}

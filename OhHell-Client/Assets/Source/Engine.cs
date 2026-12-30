using Game.Controllers;
using UnityEngine;

public class Engine : MonoBehaviour
{
    private FlowController gameFlow;
    private void Start()
    {
        // Initialize our managers that use the update manager early.
        // This prevents them from being created during an update loop.
        TimerManager manager = Service.TimerManager;

        // Starts the anonymous Firebase sign-in so it is ready by the time the main menu needs it.
        GameBackendService backend = Service.Backend;

        gameFlow = new FlowController();
        gameFlow.StartGame();
    }
}

// Rebuilds a game's current bids from its last saved checkpoint plus the actions written since,
// applying them the same way the Unity client does (see OhHellGameState.cs). Kept free of Firebase
// imports so it can be tested with plain Node.

export const NUM_ROUNDS = 13;

/** Cards dealt in a round (0-based), matching GameData.NumCardsToDeal: 7, 6, ... 1, ... 6, 7. */
export function cardsInRound(round) {
  return Math.abs(round - 6) + 1;
}

/** The database returns index-keyed objects as arrays when dense; accept either shape. */
export function toList(actions) {
  if (!actions) return [];
  if (Array.isArray(actions)) return actions;
  const list = [];
  Object.keys(actions).forEach((key) => {
    const index = parseInt(key, 10);
    if (!Number.isNaN(index)) list[index] = actions[key];
  });
  return list;
}

function parse(json) {
  try {
    return JSON.parse(json || '{}');
  } catch (err) {
    return {};
  }
}

/**
 * @param {string} stateJson  games/{id}/state
 * @param {object|Array} actions  games/{id}/actions
 * @returns {{state: object, nextIndex: number}} the game as of the latest action, and the next free log index
 */
export function replay(stateJson, actions) {
  let state = parse(stateJson);
  state.Players = state.Players || [];
  const list = toList(actions);
  const start = state.CurrentActionIndex || 0;

  for (let i = start; i < list.length; i += 1) {
    const action = list[i];
    if (!action) continue;
    const data = parse(action.ActionData);
    switch (action.ActionType) {
      case 'TableRoundBeginAction':
        // Carries the full game state for the new round.
        if (data.GameState) {
          state = parse(data.GameState);
          state.Players = state.Players || [];
        }
        break;
      case 'PlayerBidAction': {
        const player = state.Players[data.PlayerIndex];
        // The client ignores a second bid from the same seat in a round.
        if (player && (player.Bids || []).length === state.CurrentRoundNumber) {
          player.Bids = player.Bids || [];
          player.Bids.push(data.PlayerBid);
        }
        break;
      }
      case 'AdjustBidAction': {
        const player = state.Players[data.PlayerId];
        if (player && data.HandNum < (player.Bids || []).length) {
          player.Bids[data.HandNum] = data.BidNum;
        }
        break;
      }
      case 'TableRoundEndAction':
        if (state.CurrentRoundNumber < NUM_ROUNDS - 1) state.CurrentRoundNumber += 1;
        break;
      default:
        break;
    }
  }

  return { state, nextIndex: list.length };
}

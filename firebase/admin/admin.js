// Oh Hell! admin page: sign in with an admin account, list and delete games, and correct bids.
// Served by Firebase Hosting at /admin/ (copied into public/ by the hosting predeploy hook).
import { initializeApp } from 'https://www.gstatic.com/firebasejs/10.12.2/firebase-app.js';
import {
  getAuth, onAuthStateChanged, signInWithEmailAndPassword, signOut
} from 'https://www.gstatic.com/firebasejs/10.12.2/firebase-auth.js';
import {
  getDatabase, ref, get, onValue, update, runTransaction
} from 'https://www.gstatic.com/firebasejs/10.12.2/firebase-database.js';
import { replay, cardsInRound, NUM_ROUNDS } from './bids.js';

const STALE_AGE_MS = 2 * 24 * 60 * 60 * 1000;

const $ = (id) => document.getElementById(id);
const show = (id, visible) => { $(id).hidden = !visible; };

// Firebase Hosting serves this project's web config at a reserved URL, so nothing is hard-coded here.
const config = await (await fetch('/__/firebase/init.json')).json();
const app = initializeApp(config);
const auth = getAuth(app);
const db = getDatabase(app);

let lobby = {};
const selected = new Set();
let stopLobby = null;
let bidsView = null; // { gameId, stop, state, nextIndex, adjusting }

// ------------------------------------------------------------------ Sign-in

onAuthStateChanged(auth, async (user) => {
  stopWatching();
  show('loading', false);
  show('account', !!user);
  show('games', false);
  show('bids', false);
  show('not-admin', false);
  show('sign-in', !user);
  if (!user) return;

  $('account-email').textContent = user.email || user.uid;
  const isAdmin = (await get(ref(db, `admins/${user.uid}`)).catch(() => null))?.val() === true;
  if (!isAdmin) {
    $('uid').textContent = user.uid;
    show('not-admin', true);
    return;
  }
  watchGames();
});

$('sign-in-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  $('sign-in-error').textContent = '';
  try {
    await signInWithEmailAndPassword(auth, $('email').value.trim(), $('password').value);
    $('password').value = '';
  } catch (err) {
    $('sign-in-error').textContent = 'Sign-in failed: check the email and password.';
    console.error(err);
  }
});

$('sign-out').addEventListener('click', () => signOut(auth));

function stopWatching() {
  if (stopLobby) stopLobby();
  stopLobby = null;
  closeBids();
}

// ------------------------------------------------------------------ Games list

function watchGames() {
  show('games', true);
  stopLobby = onValue(ref(db, 'lobby'), (snapshot) => {
    lobby = snapshot.val() || {};
    [...selected].forEach((id) => { if (!lobby[id]) selected.delete(id); });
    if (bidsView && !lobby[bidsView.gameId]) closeBids();
    renderGames();
  }, (err) => {
    $('games-error').textContent = `Could not load games: ${err.message}`;
  });
}

function statusOf(game) {
  if (game.isFinished) return 'Finished';
  if (game.isLaunched) return 'In progress';
  return 'In lobby';
}

function renderGames() {
  const body = $('games-body');
  body.replaceChildren();
  const ids = Object.keys(lobby).sort((a, b) => (lobby[b].createdAt || 0) - (lobby[a].createdAt || 0));
  show('games-empty', ids.length === 0);

  ids.forEach((id) => {
    const game = lobby[id];
    const players = Object.values(game.players || {})
      .sort((a, b) => (b.isHost === true) - (a.isHost === true) || (a.joinedAt || 0) - (b.joinedAt || 0))
      .map((p) => p.name);

    const row = document.createElement('tr');

    const pick = document.createElement('input');
    pick.type = 'checkbox';
    pick.checked = selected.has(id);
    pick.setAttribute('aria-label', `Select ${game.gameName}`);
    pick.addEventListener('change', () => {
      if (pick.checked) selected.add(id); else selected.delete(id);
      updateDeleteButton();
    });

    const actions = document.createElement('td');
    actions.className = 'actions';
    if (game.isLaunched) {
      actions.append(button('Bids', () => openBids(id)));
      actions.append(' ');
    }
    actions.append(button('Delete', () => deleteGames([id]), 'danger'));

    row.append(
      cell(pick),
      cell(game.gameName || id),
      cell(statusOf(game)),
      cell(players.join(', ')),
      cell(game.createdAt ? new Date(game.createdAt).toLocaleString() : ''),
      actions
    );
    body.append(row);
  });
  updateDeleteButton();
}

function cell(content) {
  const td = document.createElement('td');
  td.append(content);
  return td;
}

function button(label, onClick, className) {
  const b = document.createElement('button');
  b.type = 'button';
  b.textContent = label;
  if (className) b.className = className;
  b.addEventListener('click', onClick);
  return b;
}

function updateDeleteButton() {
  $('delete-selected').disabled = selected.size === 0;
  $('delete-selected').textContent = selected.size ? `Delete selected (${selected.size})` : 'Delete selected';
}

function selectWhere(predicate) {
  selected.clear();
  Object.keys(lobby).forEach((id) => { if (predicate(lobby[id])) selected.add(id); });
  renderGames();
}

$('select-finished').addEventListener('click', () => selectWhere((g) => g.isFinished === true));
$('select-stale').addEventListener('click', () => {
  const cutoff = Date.now() - STALE_AGE_MS;
  selectWhere((g) => g.isFinished !== true && (g.createdAt || 0) < cutoff);
});
$('delete-selected').addEventListener('click', () => deleteGames([...selected]));

async function deleteGames(ids) {
  if (ids.length === 0) return;
  const names = ids.map((id) => `• ${lobby[id]?.gameName || id} (${statusOf(lobby[id] || {})})`).join('\n');
  const warning = ids.some((id) => lobby[id]?.isLaunched && !lobby[id]?.isFinished)
    ? '\n\nAnyone still playing an in-progress game will be stuck.' : '';
  // eslint-disable-next-line no-alert
  if (!window.confirm(`Delete ${ids.length} game(s)? This can't be undone.\n\n${names}${warning}`)) return;

  const updates = {};
  ids.forEach((id) => {
    updates[`lobby/${id}`] = null;
    updates[`games/${id}`] = null;
  });
  $('games-error').textContent = '';
  try {
    await update(ref(db), updates);
    ids.forEach((id) => selected.delete(id));
  } catch (err) {
    $('games-error').textContent = `Delete failed: ${err.message}`;
  }
}

// ------------------------------------------------------------------ Bids

function openBids(gameId) {
  closeBids();
  bidsView = { gameId, stop: null, state: null, nextIndex: 0, adjusting: null };
  $('bids-game').textContent = lobby[gameId]?.gameName || gameId;
  $('bids-status').textContent = 'Loading…';
  $('bids-status').className = '';
  show('bids', true);
  $('bids').scrollIntoView({ behavior: 'smooth' });

  // Watch the whole game so the table stays current while people play.
  bidsView.stop = onValue(ref(db, `games/${gameId}`), (snapshot) => {
    const game = snapshot.val();
    if (!bidsView || bidsView.gameId !== gameId) return;
    if (!game || !game.state) {
      $('bids-status').textContent = 'This game has no saved state yet.';
      return;
    }
    const { state, nextIndex } = replay(game.state, game.actions);
    bidsView.state = state;
    bidsView.nextIndex = nextIndex;
    if ($('bids-status').textContent === 'Loading…') $('bids-status').textContent = '';
    renderBids();
  }, (err) => {
    $('bids-status').textContent = `Could not load the game: ${err.message}`;
  });
}

function closeBids() {
  if (bidsView?.stop) bidsView.stop();
  bidsView = null;
  show('bids', false);
  show('adjust-form', false);
}

$('bids-close').addEventListener('click', closeBids);

function renderBids() {
  const { state } = bidsView;
  const table = $('bids-table');
  table.replaceChildren();

  const head = document.createElement('tr');
  head.append(document.createElement('th'));
  for (let round = 0; round < NUM_ROUNDS; round += 1) {
    const th = document.createElement('th');
    th.textContent = `R${round + 1}`;
    th.title = `Round ${round + 1}: ${cardsInRound(round)} card(s)`;
    if (round === state.CurrentRoundNumber && !lobby[bidsView.gameId]?.isFinished) th.className = 'current';
    head.append(th);
  }
  table.append(head);

  state.Players.forEach((player, playerIndex) => {
    const row = document.createElement('tr');
    row.append(cell(player.PlayerName));
    for (let round = 0; round < NUM_ROUNDS; round += 1) {
      const bids = player.Bids || [];
      const td = document.createElement('td');
      if (round < bids.length) {
        td.append(button(String(bids[round]), () => startAdjust(playerIndex, round), 'bid'));
      }
      row.append(td);
    }
    table.append(row);
  });
}

function startAdjust(playerIndex, round) {
  const player = bidsView.state.Players[playerIndex];
  bidsView.adjusting = { playerIndex, round };
  const max = cardsInRound(round);
  $('adjust-label').textContent =
    `${player.PlayerName}, round ${round + 1} (${max} card${max === 1 ? '' : 's'}): currently ${player.Bids[round]}`;
  $('adjust-bid').max = String(max);
  $('adjust-bid').value = String(player.Bids[round]);
  show('adjust-form', true);
  $('adjust-bid').focus();
}

$('adjust-cancel').addEventListener('click', () => {
  bidsView.adjusting = null;
  show('adjust-form', false);
});

$('adjust-form').addEventListener('submit', async (event) => {
  event.preventDefault();
  const { gameId, adjusting } = bidsView;
  const bid = parseInt($('adjust-bid').value, 10);
  const max = cardsInRound(adjusting.round);
  if (Number.isNaN(bid) || bid < 0 || bid > max) {
    $('bids-status').textContent = `A bid must be between 0 and ${max}.`;
    $('bids-status').className = 'error';
    return;
  }

  $('bids-status').textContent = 'Saving…';
  $('bids-status').className = '';
  try {
    const index = await appendAction(gameId, 'AdjustBidAction', {
      PlayerId: adjusting.playerIndex,
      HandNum: adjusting.round,
      BidNum: bid
    });
    show('adjust-form', false);
    $('bids-status').textContent = `Saved (action #${index}).`;
    $('bids-status').className = 'ok';
  } catch (err) {
    $('bids-status').textContent = `Could not save the bid: ${err.message}`;
    $('bids-status').className = 'error';
  }
});

/** Writes an action into the first free slot at the end of the game's action log. */
async function appendAction(gameId, actionType, data) {
  const value = { ActionType: actionType, ActionData: JSON.stringify(data) };
  let index = bidsView.nextIndex;
  for (let attempt = 0; attempt < 8; attempt += 1) {
    let committed = false;
    try {
      // Each slot can only be written once, so this either takes the slot or finds it taken.
      const result = await runTransaction(ref(db, `games/${gameId}/actions/${index}`),
        (current) => (current === null ? value : undefined), { applyLocally: false });
      committed = result.committed;
    } catch (err) {
      if (!String(err.message).toLowerCase().includes('permission')) throw err;
    }
    if (committed) return index;
    index = Math.max(index + 1, bidsView.nextIndex);
  }
  throw new Error('the game kept changing; try again.');
}

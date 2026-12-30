# Oh Hell! — Firebase backend

Replaces the old Express server on EC2. There is no server code: the Unity WebGL client talks to the
Firebase Realtime Database over REST, and Firebase Hosting serves the WebGL build. Everything fits in
the free Spark plan.

| Piece | What it does |
| --- | --- |
| `database.rules.json` | Who may read/write what. Every browser signs in anonymously (invisible to players). |
| `firebase.json` | Hosting (serves `public/`, with the headers Unity's compressed WebGL files need) and local emulator ports. |
| `admin/` | Admin page served at `/admin/`: delete games and correct bids. |

Client side, see `OhHell-Client/Assets/Source/Services/GameBackendService.cs` (the game's API) and
`Services/Firebase/` (sign-in, REST and live updates).

## Data layout

```
lobby/{gameId}            gameName, createdAt, isLaunched, isFinished
  players/{playerKey}     name, isHost, joinedAt          (one entry per player name, written by the joiner)
games/{gameId}/state      Latest GameData checkpoint (JSON string), saved with each host table action
games/{gameId}/actions/n  Append-only action log; the rules allow each index to be written only once
```

Several browsers may play as the same player (sharing a seat is a feature). Because every browser that
sees the same moment of the game picks the same next index, only the first of them gets its action in;
this is what prevents duplicate turns, bids and deals.

## One-time setup

1. In the [Firebase console](https://console.firebase.google.com), create a project (Spark plan is fine).
2. **Build > Realtime Database > Create database** (pick a location; start in locked mode — our rules replace it).
3. **Build > Authentication > Get started > Sign-in method > Anonymous > Enable.**
4. **Project settings > General > Your apps > Add app > Web.** Copy `apiKey` and `databaseURL` into
   `OhHell-Client/Assets/Source/Services/Firebase/FirebaseConfig.cs`.
5. From this folder:
   ```bash
   firebase login
   firebase use --add        # pick the new project, alias "default"
   firebase deploy --only database
   ```

## Deploying a new build

1. In Unity, build for WebGL into `firebase/public/` (so `firebase/public/index.html` exists).
   Keep **Player Settings > Web > Publishing Settings > Compression Format** set to **Disabled**:
   Firebase Hosting compresses files itself, and it drops the `Content-Encoding` header on Unity's
   pre-compressed `.js.gz` file, which stops the game from loading.
2. `firebase deploy --only hosting`

The game is then at `https://<project-id>.web.app`.

## Local testing with the emulators

Needs a Java runtime (e.g. `brew install openjdk@21`).

```bash
firebase emulators:start --project demo-ohhell
```

- Set `FirebaseConfig.UseEmulatorInEditor` to true to point the Unity Editor at the emulators (it uses the live project by default).
- A WebGL build in `public/` is served at http://localhost:5000 and uses the emulators automatically.
- The emulator UI at http://localhost:4000 shows the database live.

## Admin page

`https://<project-id>.web.app/admin/` lists every game, deletes test or abandoned games (one at a
time or in bulk), and corrects a player's bid. The page lives in `admin/`; `firebase deploy --only hosting`
copies it into `public/admin/` first, so rebuilding the game never wipes it.

It is protected by a Firebase Auth email/password account plus an `admins` entry in the database
(Firebase has no environment variables for a static site on the free plan). One-time setup:

1. **Authentication > Sign-in method > Add new provider > Email/Password > Enable.**
2. **Authentication > Users > Add user:** your email and the admin password.
3. `firebase deploy --only database,hosting`
4. Open `/admin/` and sign in. The page shows your user ID and says you aren't an admin yet.
5. **Realtime Database > Data:** add a child `admins`, under it a child named with that user ID,
   with the value `true`. Reload the page.

To change the password later: **Authentication > Users >** your user **> ⋮ > Reset password**.

# I hate meal planning

Plans when to cook separately from when to eat. For one person, with a server at home and an app for Android, Windows and Linux.

- A cooking session makes portions and meals use them up. The plan shows portions without a meal and meals without food.
- Each shopping list covers everything until the next shopping day. Ticks and your own changes stay when the plan changes, and the list works without a connection.
- The list shows what shops sell, such as 1 l of milk when the plan needs 600 ml. Claude fills in the sizes, once for each ingredient, and you can correct them in the app. 
- The app works out what you have at home from your ticks and your plan, and leaves it off the list. It cannot know what you really bought or used, so correct the amounts now and then. Claude asks about them before it plans meals.
- Claude can read and change the plan, the recipes and the shopping list.

## Server

It needs Docker and [Tailscale](https://tailscale.com). Put [docker-compose.yml](docker-compose.yml) in a folder of its own and start it there:

```bash
docker compose up -d
```

Make the app's port reachable from your own devices, and only from those:

```bash
tailscale serve --bg --https=8443 http://127.0.0.1:8470
```

Update the server:

```bash
docker compose pull && docker compose up -d
```

Everything is in one database file, `plan.db`, on the volume `meal-planning_data`.

## App

Download it from the [latest release](https://github.com/occamzchainsaw/i-hate-meal-planning/releases/latest): `IHateMealPlanning.apk` for Android, the file ending in `Setup.exe` for Windows, `IHateMealPlanning.AppImage` for Linux. After that it offers new versions by itself.

At the first start it asks for the server's address, `https://<server>.<tailnet>.ts.net:8443`, and a code. This prints one that works once, for 10 minutes:

```bash
docker compose exec server dotnet MealPlanning.Server.dll pair
```

## Claude

Claude's servers have to reach yours, so this port is public. It answers only requests with the token:

```bash
tailscale funnel --bg --https=443 http://127.0.0.1:8471
```

Add a custom connector in Claude with the address `https://<server>.<tailnet>.ts.net/mcp` and the header `Authorization: Bearer <token>`. This prints the token:

```bash
docker compose exec server dotnet MealPlanning.Server.dll claude-token
```

## Releases

A new tag such as `v0.2.0` builds everything and adds the files to the release. The tag can be pushed, or made on the [new release page](https://github.com/occamzchainsaw/i-hate-meal-planning/releases/new). The Android app is signed with the key in the repository secrets `ANDROID_KEYSTORE` (the keystore as base64, with the key under the alias `app`) and `ANDROID_KEYSTORE_PASSWORD`. Keep a copy of the keystore: Android refuses updates signed with another key.

## Code

| Folder | What |
| --- | --- |
| `src/Core` | The plan and its rules, shared by server and app |
| `src/Server` | ASP.NET Core, SQLite, and the tools for Claude (MCP) |
| `src/App` | All screens (Avalonia) |
| `src/App.Desktop`, `src/App.Android` | The programs that start the app, and their updates |
| `tests/Tests` | The rules, the real server, and the real app against it |

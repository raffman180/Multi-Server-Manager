# Product

<!-- impeccable:product-schema 1 -->

## Platform

windows (native desktop app; not web, iOS or Android)

## Stack

C# / .NET 10, WPF with the WPF-UI (Fluent) library. Chosen by the user over a web UI and over keeping Python/customtkinter.
Replaces the user's working Python/customtkinter "Enshrouded Server Manager", which stays as the feature reference.

## Users

Hobby hosts who run an Enshrouded dedicated server on their own Windows PC for friends. The manager is published on Nexus Mods (like the author's Soulmask Server Manager), so most users are strangers who install it without help: they may not have SteamCMD, the server, port forwarding or a firewall rule yet. The author also runs it daily on their own server PC.

## Product Purpose

Install, configure, start, watch and keep an Enshrouded dedicated server running without editing `enshrouded_server.json` by hand. Success: the server is reachable for friends, settings survive server restarts, the world is backed up and restorable, and the server comes back on its own after a crash, a daily restart or a PC reboot.

## Positioning

Built around Enshrouded's real configuration (user groups with their own passwords and permissions instead of one server password, game-settings presets, nanosecond durations, one UDP query port), checked against the official `enshrouded_server_readme.txt` of game version 1.0.2.0. It stops the server cleanly with Ctrl+C so the world is saved, which a task-kill based tool cannot claim.

## Operating Context

- Runs on the same Windows 10/11 PC as the server, often all day, often minimized; the server is managed through SteamCMD (app 2278520).
- Typical moments: first-time setup (SteamCMD, install, paths, firewall, router), changing passwords/rules before a session, checking who is online, restoring a backup after something went wrong.
- Players join in game via server name search or `address:15637`; the manager cannot message players (Enshrouded has no RCON/chat command).

## Capabilities and Constraints

Must keep every feature of the Python manager:
- Dashboard: start / restart / stop (Ctrl+C), SteamCMD download, server install, server update, status, connect address, player count, uptime, live server log.
- Players: A2S player list + log-based names, "online since".
- Settings: language DE/EN (live switch), server name with automatic "[RM]" suffix, max players (1–16), text/voice chat, voice mode, server tags, backup interval/count/age, auto-update on start, auto-restart after crash, daily restart time, auto-start server when the manager opens, start manager with Windows, paths with auto-detect, public IP lookup, bind IP, query port, Windows firewall rule (UAC).
- Game rules: preset (Default/Relaxed/Hard/Survival/Custom) and all gameSettings with official ranges; values only apply with Custom.
- Groups: name, password (hidden/revealable), reserved slots, five permissions; add/remove.
- Backups: zip of the savegame folder, timed + manual, retention, restore with automatic safety backup.
- JSON: expert editor for `enshrouded_server.json`, save only while stopped.
- Help/guide in DE and EN.
- Settings autosave, with visible confirmation and an explicit save button.
- Reads and writes the same `manager_config.json` format as the Python version (settings carry over).
- New with this rewrite: system tray (keeps watching the server when the window is closed), single instance.

## Brand Commitments

- Name: "Enshrouded Server Manager".
- "[RM]" is the author's mark: appended to every server name, and may be shown (discreetly) in the app itself.
- Standalone identity for Enshrouded; it does not need to match the author's other managers.

## Evidence on Hand

- Working Python manager (feature and wording reference): the earlier Python version of the manager.
- Official server readme: `C:\enshroudedserver\enshrouded_server_readme.txt`.
- App icon: `favicon.ico` of the Python manager (flame on dark badge).
- No testimonials, download counts or reviews exist; do not invent any.

## Product Principles

1. The world must never be lost: clean shutdowns, backups before risky actions, clear warnings.
2. A stranger must get from zero to a joinable server without reading anything outside the app.
3. Show the true state (running, online, saved, applies after restart) instead of hiding it.
4. Enshrouded's own model first: groups, presets and ranges as the game defines them.
5. Quiet when everything is fine; loud only when action is needed.

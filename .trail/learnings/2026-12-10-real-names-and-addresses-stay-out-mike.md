---
title: Real names and addresses stay out of the repo
author: Mike
date: 2026-12-10
branch: main
cost: { minutes: 50, tokens: 2228 }
id: l-d5aa2f14
scope: repo
status: active
src: agent
touches:
  - tests/DeskDashboard.Core.Tests/WifiTests.cs
  - tests/DeskDashboard.Snapshot.Tests/WifiSnapshots.cs
  - tests/DeskDashboard.Widgets.Tests/WifiSheetTests.cs
  - plan/08-risks-and-open-questions.md
---

## Decided
The repo is being made public, so the real host names of the two PCs, the home Wi-Fi name (with the neighbours' networks a real scan had put into the Wi-Fi tests) and the Pi's LAN address were replaced with placeholders in every commit: `WORK-LAPTOP`, `HOME-DESKTOP-PC`, "Example WiFi", `192.168.1.132`. These are the values to use; real ones belong in the Pi's and the agents' settings.

Why: they identify a home and a work setup (one PC name reads as first name plus employer), and a public history can't be recalled. A new commit that deletes or edits files isn't enough, because old commits keep them.

## Tried and ruled out
- Rewriting by checking each old commit out and editing it: with `core.autocrlf=true` and `* text=auto`, the round trip can re-normalize line endings in untouched files. Filtering the `git fast-export --show-original-ids` stream byte by byte into `git fast-import` changes only what the rules name; comparing each old commit with its new one proves it.
- Remapping every quoted commit id in one pass: a commit's new id shifts again when an earlier id is rewritten into later files, so it never settles. One id per pass, oldest first.
- Text substitution alone: the info-sheet and Wi-Fi-list snapshots are PNGs that show the address (in the QR code too) and the network names; re-render them with `DD_UPDATE_SNAPSHOTS=1`.

## Watch out
- When recording "checked on the Pi / Home / Work", don't copy real names or addresses into docs, tests, snapshots or commit messages. That is how they got in: a pasted Wi-Fi scan, and discovery output files named after each PC.
- Keep a bundle of the old history outside the repo before rewriting, and move `main` only after the tests pass and a scan of every reachable object is clean.

## In the code:
- `tests/DeskDashboard.Core.Tests/WifiTests.cs`, `tests/DeskDashboard.Snapshot.Tests/WifiSnapshots.cs`, `tests/DeskDashboard.Widgets.Tests/WifiSheetTests.cs`: placeholder network names; `DD_UPDATE_SNAPSHOTS=1 dotnet test tests/DeskDashboard.Snapshot.Tests` re-renders the snapshots.
- `hardware/kvm/discover-WORK-LAPTOP.json`, `hardware/kvm/watch-WORK-LAPTOP.log`, `hardware/kvm/discover-HOME-DESKTOP-PC.json`, `hardware/kvm/watch-HOME-DESKTOP-PC.log`: the discovery output, renamed.
- `plan/08-risks-and-open-questions.md`: the decisions log entry of 2026-12-10.

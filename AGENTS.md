# SULFUR Mod version workflow

This repository contains BetterSulfur as one zero-external-dependency plugin DLL. Its configuration menu and damage number modules live under `BetterSulfur/ModConfig/` and `BetterSulfur/DamageNumbers/`. Keep the independent `MoreAccessories/` project and its project overview entries in its own repository.

1. When starting a version task, run `git status --short` and check its entry in `BetterSulfur/BACKLOG.md`. Use a separate Worktree when version tasks will edit the same files in parallel.
2. When a version's changes are ready, verify them, stage only the files or hunks for that version, and check `git diff --cached` before committing. Keep each version in its own local commit with a message that includes the Mod name, version, and change, for example `BetterSulfur v0.17: Add quest item retrieval`. Use the same workflow for a version that contains only documentation.
3. In the handoff, report the commit hash, message, and verification results. Leave the commit local unless the user explicitly asks to push.

# One private game on another PC

This optional check helps compare this beta candidate across two Windows setups. The checker runs locally. It does not upload anything, launch the enclosed game kit, overwrite your game or restore files. Use your own local EHR 8.1.2 installation with Among Us PC 2026.12.1. One host can play with AI. No Steam or public matchmaking.

## Before

1. Use a separate Windows setup with a working game that has run once, 64-bit Python 3.13 with Tk and .NET 8 x64. Close the game, Steam and any AI session. Leave at least 7 GiB of free disk space and 4 GiB of available memory. Prefer a dedicated test Windows account. Unity saves and preferences are shared across copies on that account.
2. Extract this whole check to a new local folder outside the game, cloud sync and AppData. Leave the included private ZIP in place. Its SHA-256 should match `__ZIP_PIN__`.
3. Run **1 Before.cmd** and choose the original folder containing **Among Us.exe**. Stop if there is an active private copy. Keep **before.local.json** on this PC. It contains local comparison fingerprints.

## Play once

4. Extract the enclosed private ZIP to another new local folder outside the game. Read its README. Run **START.cmd**, pick the same original game folder, and choose **Copy and launch**. Preserve the pre-launch backup. No need to install a model for this test. If Ollama is unavailable, choose **off** under Local model. The guests use local rules and stay silent.
5. Host a **Local** Classic game on **The Skeld**, with normal wins enabled. In **Edit → EHR-AI**, add enough guests for a legal game. Five guests is a good starting point. Play through the results. Press **Play Again** and allow them to return. Choose **End AI session** in the same menu and wait for the guests to leave. Quit the game. If interrupted, follow the recovery instructions inside the kit. An interrupted session cannot count as a clean run.
6. Keep the game closed. Under **%LOCALAPPDATA%\EHR-AI**, rename **Beta-20261201** to an unused archive name next to it. Do not rename your original game. Keep all backups. A folder rename removes the active copy from its launch path, but leaves files on disk.

## Check the return

7. Run **2 After.cmd**. Choose the renamed archive, then the same original installation. It compares the selected game inputs, Unity preferences and files under the Among Us profile except Player.log and Player-prev.log. This does not cover unrelated files, the whole registry, or disk space recovery. A normal game may change preferences.
8. If you see **REVIEW_CHANGES**, keep the local review file. Read the kit’s recovery notes and compare backups privately. Do not import settings blindly, delete a save, or overwrite newer data for a passing result. You can run After again if you choose to restore your test account. A mismatch is useful evidence.
9. Share only **report.json** or the small **review-….json** result, and say whether this was a different PC and what you observed during removal and restore. Do not share the private game, baseline, registry export, logs or session folders. These comparisons cannot establish machine independence or qualify a public release on their own.

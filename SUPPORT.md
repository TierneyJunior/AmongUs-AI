# Cockpit help

**No helmet?** Host a private Local Classic room on The Skeld. Open **Edit**. Check that `BepInEx/plugins/EHRAI.PrivateHost.dll` and `EHR-AI/attach.py` are in the same game copy. Close the game and run `EHR-AI/Setup.cmd` for missing dependencies. Keep the Runtime folder intact.

**Switching or uninstalling?** Quit Among Us. Move only `BepInEx/plugins/EHRAI.PrivateHost.dll` and the `EHR-AI` folder outside the game folder. Keep EHR, BepInEx and your other plugins. Saved profiles and local logs remain.

**Need help?** [Open an issue](https://github.com/TierneyJunior/AmongUs-AI/issues) with the game build, EHR version and the step that failed. Keep logs, chat, keys and personal paths private.

The following sections apply to the original **separate launcher** edition.

---

# Help with a private Local game

## I only see the usual Among Us menu

Check the folder you opened. The game file and the BepInEx folder should be together. Open BepInEx, then plugins, and check for EHR.dll. Launch this copy once before choosing it in the AI launcher. If EHR appears but the AI tab is missing, start the game through START.cmd and host a Local Classic room on The Skeld. In the lobby, open Edit and click the helmet beside Game Settings.

## The crew wins as soon as roles appear

In Edit, select Roles Settings, then Impostors. Give the basic Impostor role at least one slot with a 100% chance. A fresh preset can have all Impostor roles set to zero.

## Crew, cloud models and replays

- If the observer is waiting, start a match and select a connected guest. Some fields stay empty until the guest observes something or forms a plan.
- If a cloud model is silent, check the provider model ID, request budget, consent and local model setup. Re-enter the key after restarting the launcher. Never include keys in a bug report. Requests can incur charges even if a reply arrives too late.
- Enable replay saving before starting. Finish the round, end the session and quit the game. Let cleanup finish, then use **Replays** on the next launch. The HTML can contain private statements and plans.
- If START.cmd cannot find Windows Package Manager, follow the [manual setup instructions](README.md) for Python 3.13 and the .NET 8 runtime.

## Setup stops

- **Unexpected files** — Extract the play ZIP into a new, empty folder. Keep all other files outside it. Run `py -3.13 -I -S -B .\start_private.py --check-kit` there to check the package without launching.
- **Setup stops while saving settings** — Close the launcher and keep the backup. Leave the session folder in place. Do not import registry files or overwrite saves. Report the stage and error code with paths removed.
- **Previous helper found** — Close the game and use **Recover** in the exact kit that created that session. Recovery handles the temporary helper. It does not restore player saves.
- **Guests stay silent** — Check the installed local model and the selected lobby and meeting voices. Rules-only and a lone Qwen 0.6B are silent.
- **Guests disappear** — Let the launcher finish after quitting. Report whether this happened during introduction, play, voting, results or return.

## Remove the test copy

End the AI session and quit. Wait for cleanup. With the game closed, rename only `%LOCALAPPDATA%\EHR-AI\Beta-20261201` to a new sibling archive name. This preserves the copy and backups and uses the same disk space. The original game stays in place. See the [host guide](source/successor/private_alpha/README.md) before restoring any shared settings.

## Report a problem

Include the kit version, game build, EHR version, map, human and guest counts, model mode, quiet vote setting, steps, expected result and actual result. Note whether a fresh launch reproduced it. Share only redacted error codes or reviewed aggregate counts.

Keep names, chat, role assignments, account information, local paths, sessions, registry exports and game files private. For a suspected security issue, contact the maintainer privately before sharing reproduction details. Never post secrets or raw logs.

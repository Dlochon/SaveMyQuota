# Save My Quota · Windows x64 0.12.0-preview.16 preview

[Windows downloads](https://github.com/Dlochon/SaveMyQuota/releases) · [GitHub](https://github.com/Dlochon/SaveMyQuota) · [my@dlochon.com](mailto:my@dlochon.com) · [MIT](LICENSE)

Ask Codex to save progress and stop when either remaining quota reaches your limit. Delivery requires a supported tool to finish. The model may continue and use more quota.

Extract the main archive and open **CodexReserve.exe**. Requires .NET 8 Desktop Runtime (x64) and a signed-in official Codex engine. English and Simplified Chinese are included. Chinese Windows environments default to Chinese. Other systems default to English. Use **Settings → Language** (设置与记录 → 语言), choose English, 简体中文 or the system default, then exit from the tray and reopen. Exiting cancels in-memory resume grants. No Windows Authenticode signature. Verify provenance and SHA-256 before use. The updater is included in the same ZIP. [Privacy and reporting](PRIVACY.md)

<img src="docs/overview.png" width="480" alt="Chinese preview with simulated balances, thresholds and reset times">

[中文](README.md) · Available reset cards show the earliest reported future expiry in local time when known. Normal wrap-up requests contain no test codes.

A 15% threshold means “ask Codex to wrap up at the next supported tool boundary if the latest reading is at or below 15%.” It cannot guarantee a final balance. **Do not rely on this preview for unattended work.**

The tray application reads quota via an official local Codex App Server. Monitoring alone never starts a model turn. A trusted PostToolUse command hook can add a fixed checkpoint request. Ordinary events send only digests over a current-user pipe. After writing a request, the hook also returns the two UUIDs for local, metadata-only status checks. The hook receives potentially sensitive tool input and output in memory. The monitor stores settings including an optional session fingerprint, has no developer telemetry and does not extract credentials. Official Codex still handles authentication, networking and its own logs.

Select all participating local sessions or one thread on a single account and profile. No hard stop. Automatic continuation requires explicit batch or single-task consent. Long reasoning, unsupported tools, disconnected clients, delayed data and background work can defeat protection. The app polls about 30 seconds after each successful read. Errors disable decisions until another valid reading. A request count does not confirm delivery or stopping. Two matching terminal records with an end timestamp and duration at least two seconds apart are required. This identifies an ended turn only. It cannot establish why it ended or that all work stopped.

## Optional early stop

Under Settings → Recent tasks, select an individual lower-priority turn and choose Stop this turn early…. The extra request uses a higher threshold in one window. It can taper linearly towards the ordinary threshold by the initial reset time. This one-turn rule never weakens ordinary protection or grants continuation. Children need separate selection. Temporary rules expire on reset, account or policy changes, eviction from recent tasks or app exit.

## Protection settings

New profiles start in monitor-only mode with 15% and 5% thresholds. Existing values including zero are preserved. Weekly-only samples support protection and continuation. Missing weekly data blocks continuation. The tray and settings page offer an optional second reminder and temporary suspension for an active turn or until the earliest reset. Skipping both thresholds sends only the urgent request. Two fresh samples showing recovery of the triggered windows and all enabled windows above threshold rearm a long-running turn. This cannot force a stop. Participating clients must share one Windows user, executable path, Codex home and account. Separate home directories do not share a listener. A shared directory does not prove account identity. A selected parent thread includes identifiable children for ordinary protection. The monitor checks each child against its own agent and turn IDs. Children never grant continuation for the parent. A finished turn does not establish that all tasks have stopped.

The local multi-client regression uses temporary homes and a loopback model. After building Tests, WinLab and dist/WindowPreview, run `python -B Tests/family.py` and repeat with `--selected --weekly-stages`. It trusts the copied test hook only in the temporary profile. Scripted replies exercise delivery and turn attribution, not model compliance.

## Experimental automatic continuation

Hook approval alone cannot prove delivery. Run an ordinary tool in the target session and check the latest activity time. Existing sessions can retain a previous executable path. After a confirmed move, compatible hooks can use the new monitor only for the same profile and matching configuration. Otherwise reopen Codex and verify again. A running task may already contain multiple user messages at authorization. Later changes to those inputs invalidate continuation at verification.

Use Settings → Check updates to check the 30 most recent GitHub releases of Dlochon/SaveMyQuota. Stable builds stay on stable. Choose Update now to confirm. Finish tasks first and cancel pending resume grants, tests and pauses. The app verifies the GitHub SHA-256 digest, the update manifest signature and all file hashes. It then backs up replaced files in the original directory and restarts. Monitoring briefly stops. Temporary rules are lost. For older builds without this button, exit from the tray, extract the new ZIP separately and run Update\UpdateSaveMyQuota.exe inside it. Select the old CodexReserve.exe.

Choose Auto-resume… to authorize the next group of protected tasks while above the threshold. Automatic scope is selected by default. Only main threads with a stop receipt and an unfinished checkpoint qualify. The app checks each task before queueing, skips intervening messages, and never resumes a child separately. Each qualifying thread continues once unless continuous mode is enabled for this group. Exit cancels group consent. Queued messages may use quota and cannot be withdrawn.

Choose One chat to select a single local conversation. An idle conversation waits for the next task. An active one binds the current turn. Authorize one continuation or enable Keep resuming until finished or canceled for repeated cycles without a fixed time or count. A single task is bound to the current account and profile. Additional turns, settings changes and revocation end authorization. Exit cancels by default. Opt into Keep confirmed stops after exit or shutdown and wait for Saved. Safe to shut down before exiting. Reopen the same installation, profile and original Codex thread. Only a confirmed quota stop survives. Windows encrypts its identifiers, input digest, quota baseline and policy for the current user in a local .resume file. After checks the app consumes the ticket before submission. A crash then can lose a continuation. Never restore old tickets from backups. Cancel legacy scheduled checks separately in Codex.

Early stopping needs a Hook receipt and an explicit unfinished checkpoint. Exhaustion mode requires usageLimitExceeded. Two fresh quota observations and a final check precede dispatch. Early refills can qualify. To detect additional user messages omitted by summaries, the app checks the latest full turn of the authorized thread in memory, including conversation text and tool output. A pending queue warning appears after two minutes without confirmation. It sends a short visible message via codex queue to the selected UUID. This can consume quota. Already queued messages cannot be recalled and may run later. Manual input can race with dispatch. No retry on ambiguous delivery. Keep the original client open. Three continuations passed in a two-client loopback simulation. One real desktop task resumed after a quota reset on preview.13. Multiple simultaneous resumes were tested only with simulated quota and local responses.

## Build and test

Windows x64, .NET 8 SDK, Python 3.11+ and an official Codex CLI are required for the full suite.

```powershell
dotnet publish Windows -c Release -o dist/WindowPreview
dotnet publish Check -c Release -o dist/WindowPreview
dotnet publish Uninstall -c Release -o dist/WindowPreview
dotnet run --project Tests -c Release -- windows dist/WindowPreview
dotnet build WinLab -c Release
dotnet publish Update -c Release -o dist/UpdateWindows
$env:SMQ_BUILD='WindowPreview'
python -X utf8 Tests/isolated.py --tray
# Maintainer only, with local signing key. For development run dist/WindowPreview.
# python -X utf8 tools/package.py
```

Tests use an isolated Codex home, real App Servers and scripted loopback responses. Only the owning server could steer a turn. The observer incorrectly reported an active turn as interrupted. The verifier rejected this incomplete record. The owner emitted matching terminal events and continued the same thread. Hook discovery was tested without granting trust. The off-screen tray harness runs a copied executable with synthetic events and quota. A test adapter passes the output to the owning server. Replace --tray with --challenge to test the one-shot challenge. A separate opt-in experiment with a real model successfully steered and continued a temporary thread. Desktop hook delivery passed a one-step acceptance test. Two separate live App Server tests stopped after two of five edits and resumed with the original files intact.

For desktop acceptance, leave normal protection off, trust the reviewed hook and choose Test stop (optional). Copy the one-time test into a new local thread within five minutes. This uses real quota. Only a matching tool command can trigger the temporary threshold. Compare the WRAP code shown by the tray with the final reply and require a matching completed turn. Do not manually paste the expected code into the thread.

## Try the Chinese preview

Use a private, stable installation directory with .NET 8 Desktop Runtime and the official signed-in CLI. The app checks the resolved executable with Windows trust verification using cached data and checks the OpenAI publisher name. It prefers the standalone installation and then one unambiguous desktop engine. Under Settings → Codex connection choose a signed local codex.exe or reset detection. The local cli.path preference takes effect on restart. Disable protection and save before disconnecting a standalone Hook file. Custom files are preserved. Start CodexReserve.exe for monitoring only. To enable wrap-up, select Ask Codex to save progress and stop at these limits under Protect, set thresholds and click Connect + enable. Review the exact command before approval. For separate setup and testing, use Connect Codex to review and create a missing hooks.json. For an existing file, back it up and merge only the PostToolUse entry from `./CodexReserve.exe sample | Out-String`. Choose Review access and approve only the exact command shown in the review dialog, open a new test session, check that the hook timestamp updates, enable Ask Codex to save progress and stop at these limits and save with Save and enable. Zero disables a window. Confirm the task actually ended before continuing manually.

For one thread, use Select chat… to request up to 50 recent unarchived threads for the current account. Titles stay in memory. Returned previews are not displayed or stored. Check for a tool event before relying on an existing thread. The app stores a fingerprint of the selected thread.

Only trust binaries and directories you control. No official endorsement or guarantee of account safety. Follow [applicable terms](https://openai.com/policies/terms-of-use/). Close hides to tray. Revoke pending grants and cancel scheduled checks before uninstalling. No service is installed. Optional Start with Codex under Settings adds SaveMyQuota to the current user’s Windows Run key. At next sign-in it waits for the Store desktop app and monitors silently until you exit. Disable before moving. To uninstall, exit the tray app and run Uninstall.exe. It removes only the matching startup command and backs up an unmodified standalone hook configuration. Manually deleting the folder skips cleanup.

Unpublished prototype. Licensing pending.

## Context compaction

With both tested Windows engines, automatic compaction kept the same turn. An observer's incomplete interruption was treated as unknown. Manual compaction created an intervening turn and invalidated the earlier grant. If a summary omits the wrap-up request, the model may continue. Right-click the tray icon and choose Remind once after auto-compaction… to enable one additional reminder after automatic compaction. Review the separate PostCompact command. The app only edits its exact standalone template, with a backup. Custom configurations need a manual merge. After an acknowledged request, the same turn needs a further tool boundary with matching account, window, policy and low quota. A follow-up never creates a second grant. Toggle off before downgrading and check that the optional entry is removed. Saved trust may persist. Do not mix binaries from different versions.

At 100% remaining, the next reset can track the read time plus five hours. Two such readings must both be within two seconds of the full horizon and advance consistently. Other readings still require a stable next reset. This rule has been verified offline and awaits a new live reset.

Recent tasks groups up to 100 observed turns in memory. Titles are fetched on request. This is an event history, not a list of active clients. Subagent events may share parent identifiers.

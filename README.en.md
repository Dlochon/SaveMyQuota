# Save My Quota

[简体中文](README.md) · Windows x64 · 0.12.0-preview.19 preview · [MIT](LICENSE)

[![Download for Windows (x64 EXE)](https://raw.githubusercontent.com/Dlochon/SaveMyQuota/main/docs/download-en.svg)](https://github.com/Dlochon/SaveMyQuota/releases/download/v0.12.0-preview.19/Save-My-Quota-Setup-0.12.0-preview.19.exe)

[Portable ZIP](https://github.com/Dlochon/SaveMyQuota/releases/download/v0.12.0-preview.19/Save-My-Quota-Portable-0.12.0-preview.19.zip) · Extract the entire folder and open **Save My Quota.exe**.

*GPT translated this README from the [Chinese original](README.md). If anything is unclear, please refer to the Chinese version.*

Ever since ChatGPT and Codex started sharing my quota, one thing’s been driving me up the wall.

Spend too long chatting and there’s nothing left for Codex. You’ve probably run into that one. Turns out it works the other way around, too. Let Codex use it all up and good luck getting a few more messages out of ChatGPT.

I can stop chatting whenever I want. Codex, though, doesn’t know when to quit.

So I figured, why not get Codex to stop a little early and leave me some quota for chatting?

That’s how this little app came about. Come to think of it, Codex helped me build quite a bit of it, too. Thanks, Codex.

[Download for Windows](https://github.com/Dlochon/SaveMyQuota/releases/download/v0.12.0-preview.19/Save-My-Quota-Setup-0.12.0-preview.19.exe) · [Privacy and feedback](PRIVACY.md)

<img src="docs/overview.png" width="480" alt="Chinese interface showing five-hour and weekly balances, reset times and stop thresholds">

*Simulated balances. English and Simplified Chinese are included.*

## What can it do?

- Show your five-hour and weekly balances, when each resets and how long you have left to wait.
- Ask Codex to save its progress and stop at a threshold you choose.
- Remind it again at a lower threshold if it keeps working.
- Resume unfinished tasks after a reset if you’ve opted in.
- Ask less important tasks to stop earlier so higher-priority work can keep going.

**Will I have 15% left?** Maybe less. Once the app sees 15% or less, it has to wait for a supported tool to finish before it can ask Codex to stop. Codex may still be reasoning or running a command, and it can keep working after the request. The app never kills a process.

## Get started

You need Windows x64, the .NET 8 Desktop Runtime and a signed-in official Codex client. This preview has no Windows publisher signature. Check the download name and SHA-256 on the release page.

1. Use **Change** to choose another location if needed. Select **Install**, then **Open** or let setup close automatically. Use the Start menu next time. For the portable edition, keep the Resources folder beside the executable. The app starts in monitor-only mode. Close the window and hover over the tray icon to see balances and reset times.
2. Enable protection and set your five-hour and weekly thresholds. They default to 15% and 5%. Either can trigger a stop request. Set a threshold to 0 to disable it.
3. On first connection, Codex needs permission to notify Save My Quota after a tool runs. Check the path in the dialog. If you extracted the app to `D:\SaveMyQuota`, for example, the command should read `D:\SaveMyQuota\Resources\CodexReserve.exe hook`. This is the internal Codex hook. If the path matches your installation, choose **OK**, then **Yes**. Otherwise, cancel.

**How do I know it’s connected?** After authorization, open a new local chat in Codex and ask it to run a command to list the files in the current folder. Then check the latest tool call time in Save My Quota’s settings. If it matches the command you just ran, the app received the notification.

If you only want to check your balance, stop after step 1. To change languages, use **Settings → Language** (设置与记录 → 语言), exit from the tray and reopen.

## After the reset?

Auto-resume is off by default. To turn it on, open **Auto-resume…** while your balance is still above the threshold and confirm. You don’t need to pick each chat separately. You can also choose one chat. When quota returns, it checks each task and sends a continuation message only if it can confirm the task is unfinished. Each task resumes once by default. Continuous mode is optional.

If the app sees that you’ve sent another message, it leaves that task to you. **Queued messages cannot be recalled and will use quota when processed.** Exiting the app cancels auto-resume for the whole group. For one chat, you can opt to keep a confirmed stop across a shutdown.

Auto-resume is experimental. A single chat has resumed across a real reset. Group resume has only been tested with simulated quota. Supervise important operations.

## When one reminder or one threshold isn’t enough

- **Stop a lower-priority task early.** In Settings → Recent tasks, give one task a 30% threshold while the others keep their usual 15%.
- **Ask again.** Set a second reminder at 10% if a task keeps running after the first request.
- **Pause protection.** Exempt the current turn in one chat or pause all protection until the next reset. This cannot undo a request already sent.

Use one Windows user, one Codex account and one configuration directory. Other devices may use the same balance. Only connected sessions can receive local stop requests.

## Privacy and feedback

Save My Quota runs locally and sends no telemetry to its author. Monitoring alone makes no model calls. Auto-resume reads the latest turn locally, including messages and tool output.

Report problems to [my@dlochon.com](mailto:my@dlochon.com) with the app version, Windows version and steps to reproduce. Please leave out credentials, conversation logs and unredacted screenshots.

<details>
<summary>Setup, updates and removal</summary>

Use a private, stable installation directory with .NET 8 Desktop Runtime and the official signed-in CLI. The app checks the resolved executable with Windows trust verification using cached data and checks the OpenAI publisher name. It prefers the standalone installation and then one unambiguous desktop engine. Under Settings → Codex connection choose a signed local codex.exe or reset detection. The local cli.path preference takes effect on restart. Disable protection and save before disconnecting a standalone Hook file. Custom files are preserved. Start Save My Quota.exe for monitoring only. To enable wrap-up, select Ask Codex to save progress and stop at these limits under Protect, set thresholds and click Connect + enable. Review the exact command before approval. For separate setup and testing, use Connect Codex to review and create a missing hooks.json. For an existing file, back it up and merge only the PostToolUse entry from `& ".\Save My Quota.exe" sample | Out-String`. Choose Review access and approve only the exact command shown in the review dialog, open a new test session, check that the hook timestamp updates, enable Ask Codex to save progress and stop at these limits and save with Save and enable. Zero disables a window. Confirm the task actually ended before continuing manually.

For one thread, use Select chat… to request up to 50 recent unarchived threads for the current account. Titles stay in memory. Returned previews are not displayed or stored. Check for a tool event before relying on an existing thread. The app stores a fingerprint of the selected thread.

Only trust binaries and directories you control. No official endorsement or guarantee of account safety. Follow [applicable terms](https://openai.com/policies/terms-of-use/). Close hides to tray. No service is installed. Optional Start with Codex under Settings adds SaveMyQuota to the current user’s Windows Run key. At next sign-in it waits for the Store desktop app and monitors silently until you exit. Disable before moving. To uninstall, use Windows Settings → Apps or run Resources\Uninstall.exe for the portable edition. It closes this copy, cancels pending resumes, removes its startup entry and backs up the configuration before removing matching hooks. Unrecognized custom commands pause removal. Messages already sent and legacy schedules in Codex are unaffected. Windows PowerShell removes verified documentation, the uninstaller and empty directories after exit. Personal settings, backups and extra files remain. Manually deleting the folder skips cleanup.

Existing users should update in place to keep their CodexReserve.exe hook path. Before moving to Setup or Portable, disable Start with Codex, cancel pending resumes and exit the old app. Review the new hook path after moving. The ZIP without Portable is for the updater.

Use Settings → Check updates to check the 30 most recent GitHub releases of Dlochon/SaveMyQuota. Stable builds stay on stable. Choose Update now to confirm. Finish tasks first and cancel pending resume grants, tests and pauses. The app verifies the GitHub SHA-256 digest, the update manifest signature and all file hashes. It then backs up replaced files in the original directory and restarts. Monitoring briefly stops. Temporary rules are lost. For older builds without this button, exit from the tray, extract the new ZIP separately and run Update\UpdateSaveMyQuota.exe inside it. Select the old CodexReserve.exe.

</details>

<details>
<summary>How protection and auto-resume work</summary>

The tray application reads quota via an official local Codex App Server. Monitoring alone never starts a model turn. A trusted PostToolUse command hook can add a fixed checkpoint request. Ordinary events send only digests over a current-user pipe. After writing a request, the hook also returns the two UUIDs for local, metadata-only status checks. The hook receives potentially sensitive tool input and output in memory. The monitor stores settings including an optional session fingerprint, has no developer telemetry and does not extract credentials. Official Codex still handles authentication, networking and its own logs.

Select all participating local sessions or one thread on a single account and profile. No hard stop. Automatic continuation requires explicit batch or single-task consent. Long reasoning, unsupported tools, disconnected clients, delayed data and background work can defeat protection. The app polls about 30 seconds after each successful read. Errors disable decisions until another valid reading. A request count does not confirm delivery or stopping. Two matching terminal records with an end timestamp and duration at least two seconds apart are required. This identifies an ended turn only. It cannot establish why it ended or that all work stopped.

## Optional early stop

Under Settings → Recent tasks, select an individual lower-priority turn and choose Stop this turn early…. The extra request uses a higher threshold in one window. It can taper linearly towards the ordinary threshold by the initial reset time. This one-turn rule never weakens ordinary protection or grants continuation. Children need separate selection. Temporary rules expire on reset, account or policy changes, eviction from recent tasks or app exit.

## Protection settings

New profiles start in monitor-only mode with 15% and 5% thresholds. Existing values including zero are preserved. Weekly-only samples support protection and continuation. Missing weekly data blocks continuation. The tray and settings page offer an optional second reminder and temporary suspension for an active turn or until the earliest reset. If the balance drops past both thresholds at once, the app sends just the second reminder. Two fresh samples showing recovery of the triggered windows and all enabled windows above threshold rearm a long-running turn. This cannot force a stop. Participating clients must share one Windows user, executable path, Codex home and account. Separate home directories do not share a listener. A shared directory does not prove account identity. A selected parent thread includes identifiable children for ordinary protection. The monitor checks each child against its own agent and turn IDs. Children never grant continuation for the parent. A finished turn does not establish that all tasks have stopped.

## Auto-resume (experimental)

Approving the hook doesn’t tell you whether an existing chat is using it yet. Run an ordinary tool in the target session and check the latest activity time. Existing sessions can retain a previous executable path. After a confirmed move, compatible hooks can use the new monitor only for the same profile and matching configuration. Otherwise reopen Codex and verify again. A running task may already contain multiple user messages at authorization. Later changes to those inputs invalidate continuation at verification.

Choose Auto-resume… to authorize the next group of protected tasks while above the threshold. Automatic scope is selected by default. Only main threads with a stop receipt and an unfinished checkpoint qualify. The app checks each task before queueing, skips intervening messages, and never resumes a child separately. Each qualifying thread continues once unless continuous mode is enabled for this group. Exit cancels group consent. Queued messages may use quota and cannot be withdrawn.

Choose One chat to select a single local conversation. An idle conversation waits for the next task. An active one binds the current turn. Authorize one continuation or enable Keep resuming until finished or canceled for repeated cycles without a fixed time or count. A single task is bound to the current account and profile. Additional turns, settings changes and revocation end authorization. Exit cancels by default. Opt into Keep confirmed stops after exit or shutdown and wait for Saved. Safe to shut down before exiting. Reopen the same installation, profile and original Codex thread. Only a confirmed quota stop survives. Windows encrypts its identifiers, input digest, quota baseline and policy for the current user in a local .resume file. The app removes the saved permission just before sending the message. If it crashes at that point, you may need to resume manually. Never restore old permissions from backups. Cancel legacy scheduled checks separately in Codex.

Early stopping needs a Hook receipt and an explicit unfinished checkpoint. Exhaustion mode requires usageLimitExceeded. Two fresh quota observations and a final check precede dispatch. Early refills can qualify. To detect additional user messages omitted by summaries, the app checks the latest full turn of the authorized thread in memory, including conversation text and tool output. A pending queue warning appears after two minutes without confirmation. It sends a short visible message via codex queue to the selected UUID. This can consume quota. Already queued messages cannot be recalled and may run later. If you type just after the last check, the message may still go through. The app won’t send it again if delivery is uncertain. Keep the original client open. Three continuations passed in a two-client loopback simulation. One real desktop task resumed after a quota reset on preview.13. Multiple simultaneous resumes were tested only with simulated quota and local responses.

## Context compaction

With both tested Windows engines, automatic compaction kept the same turn. An observer's incomplete interruption was treated as unknown. Manual compaction created an intervening turn and invalidated the earlier grant. If a summary omits the wrap-up request, the model may continue. Right-click the tray icon and choose Remind once after auto-compaction… to enable one additional reminder after automatic compaction. Review the separate PostCompact command. The app only edits its exact standalone template, with a backup. Custom configurations need a manual merge. After an acknowledged request, the same turn needs a further tool boundary with matching account, window, policy and low quota. A follow-up never creates a second grant. Toggle off before downgrading and check that the optional entry is removed. Saved trust may persist. Do not mix binaries from different versions.

At 100% remaining, the next reset can track the read time plus five hours. Two such readings must both be within two seconds of the full horizon and advance consistently. Other readings still require a stable next reset. This rule has been verified offline and awaits a new live reset.

Recent tasks groups up to 100 observed turns in memory. Titles are fetched on request. This is an event history, not a list of active clients. Subagent events may share parent identifiers.

</details>

<details>
<summary>Build and test</summary>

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
# python -X utf8 tools/distribute.py --test  # Build installer and portable ZIP on Windows
```

Tests use an isolated Codex home, real App Servers and scripted loopback responses. Only the owning server could steer a turn. The observer incorrectly reported an active turn as interrupted. The verifier rejected this incomplete record. The owner emitted matching terminal events and continued the same thread. Hook discovery was tested without granting trust. The off-screen tray harness runs a copied executable with synthetic events and quota. A test adapter passes the output to the owning server. Replace --tray with --challenge to test the one-shot challenge. A separate opt-in experiment with a real model successfully steered and continued a temporary thread. Desktop hook delivery passed a one-step acceptance test. Two separate live App Server tests stopped after two of five edits and resumed with the original files intact.

For desktop acceptance, leave normal protection off, trust the reviewed hook and choose Test stop (optional). Copy the one-time test into a new local thread within five minutes. This uses real quota. Only a matching tool command can trigger the temporary threshold. Compare the WRAP code shown by the tray with the final reply and require a matching completed turn. Do not manually paste the expected code into the thread.

The local multi-client regression uses temporary homes and a loopback model. After building Tests, WinLab and dist/WindowPreview, run `python -B Tests/family.py` and repeat with `--selected --weekly-stages`. It trusts the copied test hook only in the temporary profile. Scripted replies exercise delivery and turn attribution, not model compliance.

</details>

[MIT](LICENSE) · © 2026 Dlochon

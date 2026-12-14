# Assay's Stryker.NET

The `assay` branch is a Stryker.NET release with fixes Assay needs before they
ship upstream. Assay bundles the package it builds, so every repository it runs
in uses the same Stryker.

## Rules

- Patch only what Assay cannot work around from outside (a build setting, a
  config value, an MSBuild targets file).
- One commit per fix, with a test that fails without it.
- Send every fix upstream as a pull request. When upstream ships it, the commit
  drops out at the next rebase.

## Versions

`<next upstream patch>-assay.<n>`, for example `5.1.1-assay.1` on top of 5.1.0.
It sorts above the release it is built on, so Stryker does not say an upgrade is
available, and below the next real release, so it does once upstream moves on.
Increase `<n>` for each package built on the same release; never reuse one.

```powershell
.\assay\pack.ps1 -Version 5.1.1-assay.1
```

The package goes to `..\stryker-net-packages`, where Assay's VSIX build looks for it.

## Moving to a new upstream release

```powershell
git fetch https://github.com/stryker-mutator/stryker-net.git --tags
git rebase --onto <new release commit> <old release commit> assay
```

A commit upstream already has drops out by itself. If one conflicts because
upstream fixed the same thing another way, drop it, then run its test against
the new release: if it passes, upstream's fix covers it.

## Patches

| Commit | Fix | Upstream |
|---|---|---|
| fix(compiling): read Features entries as name=value, and its follow-up (names ignoring case, quotes, commas) | Razor components fail to compile under Stryker: the SDK's `use-roslyn-tokenizer=true` reached the Razor generator under the wrong name | [stryker-net#4010](https://github.com/stryker-mutator/stryker-net/pull/4010) |
| fix(mtp): stop waiting on a discarded test host's coverage relay | Once one test timed out during per-test coverage, every later test waited 10 s on the dead host's relay and came back Dubious ([stryker-net#3871](https://github.com/stryker-mutator/stryker-net/issues/3871)) | branch `fix/mtp-discarded-host-relay`, pull request not yet opened |
| feat(mtp): log progress while per-test coverage is captured | The coverage step logged nothing between its first and last line; on SiteManager that was most of an hour, which read as a hang. Assay reads the new lines to estimate how long a run has left | branch `feat/mtp-coverage-progress`, pull request not yet opened |
| fix(initialisation): count every discovered test when the initial run ran them all | One failing test out of hundreds stopped the run with "more than 50% failing tests": the MTP runner reports a complete run as EveryTest, whose count is 0 | branch `fix/initial-run-every-test-count`, pull request not yet opened |
| feat(mutant-filters): add ignore-method-arguments option, and refactor(ignore-methods): replace ignore-method-arguments with a (*) suffix - upstream's commits, cherry-picked unchanged | `"ConfigureAwait"` in `ignore-methods`, the docs' example, also skipped every mutation in the awaited call (its arguments, the statement, the await). `"ConfigureAwait(*)"` skips only the mutants inside the call's arguments; a bare name behaves as before. Replaces this fork's own fix from 5.1.1-assay.5, which changed what the bare name meant | [stryker-net#4027](https://github.com/stryker-mutator/stryker-net/pull/4027) (issue [#4026](https://github.com/stryker-mutator/stryker-net/issues/4026)), not merged yet: if its syntax changes, take the final version |
| fix(mtp): count a kill only when the mutant caused the failure | The test host lives on from one mutant to the next, so a test that keeps a row's id in a static while its fixture makes a new database per run failed from the second run on, and every mutant it covered read as killed. Tests that fail on a mutant now run again with it and without it; when none fails only with it, a fresh host decides | not raised upstream yet |

Package 5.1.1-assay.7 (tag stryker-5.1.1-assay.7) has every patch above, and 5.1.1-assay.6 all but the last. 5.1.1-assay.5 had this fork's own ConfigureAwait fix in place of the `(*)` row, where a bare `ConfigureAwait` skipped only its argument; 5.1.1-assay.4 has all but the last two, 5.1.1-assay.3 all but the last three, and 5.1.1-assay.2 all but the last four.

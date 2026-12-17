# Changelog

## Unreleased

- PHP installations: "Check for updates" fills one column per level (Patch ->, Minor ->, Major ->) with the target
  version, marks the column of the chosen level, shows a summary with the zip of each target (or why there is
  none) and updates the status bar. The confirmation of "Update checked" lists each installation with
  "current -> target", the package and the branch / compiler change warnings; installations without a target
  are listed apart and left alone.
- PHP update on a server with IIS: it failed with "The process cannot access the file because it is being used by
  another process" because IIS started php-cgi again right after PHPatcher stopped it, and the whole folder was
  renamed. Now the files are replaced one by one (the folder is never renamed; files in use are moved aside), the
  processes are stopped right before the replacement instead of at the start, and with "stop processes" a PHP used
  by IIS gets IIS paused (`iisreset /stop`) during the replacement and started again at the end, also when it
  fails. If a file cannot be moved, everything goes back as it was.

## 0.1.0 (2026-12-17)

First version.

- Dependencies (Composer): update levels None, Patch (default), Minor and Major, chosen in the window or with
  `--level`. Review (dry run) with every package that would change, current -> target, and the newest version of
  each package at any level.
- Patch and Minor resolve every locked package inside its range (`>=current,<X.(Y+1).0` / `<(X+1).0.0`) and every
  change is classified again: anything outside the level discards the run. Major raises the declared constraints
  of composer.json (`^X.Y`) before resolving and asks for confirmation. Branch versions stay frozen.
- Validation in an isolated copy (new empty Composer cache, or Docker): composer validate, installed = lock,
  platform requirements, security audit (threshold, high by default) and test suite (Composer "test" script,
  Pest, PHPUnit, Codeception or a given command; skipping it is the operator's recorded decision). Time limits for
  Composer and the tests.
- Any failure leaves composer.json and composer.lock of the project untouched (and restores them if the final
  install fails).
- Record of every run: log, plan, commands, HTML / Markdown report, summary.json with packages, level and who
  started it (user, or pipeline actor and trigger). Optional commit (current or new branch), push and pull request
  (GitHub CLI) with the level and the initiator in the commit trailers.
- Scheduled runs (`--scheduled`, or a schedule trigger of GitHub Actions, GitLab CI or Azure Pipelines) are
  limited to Patch.
- PHP installations: finds every PHP of the machine (PATH, usual folders, stacks, IIS, registry) with version,
  build, support status and who installed it. Updates the chosen ones at Patch / Minor / Major from
  windows.php.net (SHA-256 checked), keeping php.ini, the extra files and same-branch extensions, verifies the new
  php and puts the previous one back if it does not start. Backup (zip) by default, or no backup: the previous
  version is deleted for good (files in use at the next restart). Removal "at all costs" of the chosen ones.
- `phpatcher-cli` for pipelines and scheduled tasks (Windows and Linux), with exit codes, GitHub Actions log groups
  and job summary. Templates for GitHub Actions and a Windows scheduled task.
- English and Spanish.

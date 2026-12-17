# Architecture

`PHPatcher.slnx` (.NET 10). Each layer only depends on the ones above it; the window holds no logic.

| Project | What it holds |
|---|---|
| `src/PHPatcher.Core` | Pure logic, no processes or network. `Versioning/`: `PackageVersion` (Composer versions, stability, branches), `ChangeKind` + `Changes.Classify` (which number changed), `UpdateLevel` (None / Patch / Minor / Major, safe default, scheduled limit), `LevelPolicy` (what each level allows) and `Ranges` (the temporary range of each package). `Composer/`: `ComposerJson`, `LockFile` + `LockDiff`, `OutdatedReport`, `AuditReport` (+ thresholds), `UpdatePlanner` (restricted packages for Patch/Minor, constraint rewrites for Major, violations) and `TestCommand` (test suite detection). `Php/`: `PhpInstallation` + `PhpProbe` (probe output, compiler, PE header), `PhpLocations` (where to look, who manages a folder, IIS FastCGI), `PhpReleaseCatalog` (windows.php.net releases.json and the target of each level), `PhpSupport`, `FolderMerge`. `Runs/`: `Initiator` (user or pipeline actor and trigger) and the run records (`DependencyRun`, `PhpRun`, JSON). `Reports/`: text tables and the HTML / Markdown records with the embedded logo. `Settings/AppSettings` (+ `DataPaths`), `Localization/Translator` + `es.tsv`, `Inv` (invariant formatting). |
| `src/PHPatcher.Operations` | `Processes/`: `ProcessRunner` (time limits, kills the process tree), `ToolLocator` (php, composer.phar), `ExecutionHost` (local or Docker). `Composer/`: `Workspace` (the isolated copy), `DependencyUpdate` (the whole dependency pipeline), `GitPublisher` (branch, commit with trailers, push, pull request). `Php/`: `PhpScanner`, `ProcessInspector`, `PhpUpdater` (update and removal of a PHP folder). `Net/`: HTTPS downloads with SHA-256. `OperationLog` (readable log, also to `log.txt`) and `Evidence`. |
| `src/PHPatcher.Cli` | `phpatcher-cli`: argument parser and the commands (`deps`, `php list/update/remove`, `download-composer`) with exit codes and GitHub Actions output. |
| `src/PHPatcher.App` | WinForms (`net10.0-windows`): `Ui/MainForm` (sidebar, operations in the background with Stop), `Ui/` (theme, controls, level tiles, dialogs, texts with `Resources/ui.es.tsv`) and one page per section in `Pages/`. |
| `tests/PHPatcher.Tests` | xUnit: unit tests of Core, the PHP updater with fakes, the CLI, the texts, and integration tests of the dependency pipeline against real Composer with a local package repository (see `tests/README.md`). |

## Dependency pipeline (`DependencyUpdate.Run`)

Each step is logged with its name, result and time, and recorded in `summary.json`.

0. A scheduled run above Patch is refused before anything runs (status `REFUSED`, exit code 3).
1. **Preflight**: project, composer.json, composer.lock (a controlled update needs locked dependencies), PHP and
   Composer start.
2. **Isolated workspace**: copy of the project without `vendor`, `.git`, `node_modules` (setting
   `ExcludedFolders`); links are not followed. A new empty Composer cache (`COMPOSER_CACHE_DIR`) unless the operator
   keeps the usual one; with Docker, the copy is mounted in a `composer:2` container. If composer.json uses a
   repository above the project (`../`), the copy is made next to the project so the relative path still works.
3. **Consistency before the update** (`composer validate`): a stale lock stops the run before anything changes.
4. **Security audit before the update** and **Available updates** (`composer outdated --locked`): what can be
   updated, current -> newest, the level each one needs and whether it fits the chosen level.
5. **Raise constraints (Major)**: `composer require --no-update` with `^X.Y` of the newest version of each direct
   dependency that needs it.
6. **Resolution** (`composer update --no-install`): Patch and Minor pass every locked package with its
   range (`vendor/pkg:>=1.2.3,<1.3.0`), so transitive dependencies are limited too; packages on a branch are left
   out (frozen). An empty list is never passed (it would update everything). Major uses `--with-all-dependencies`.
7. **Level policy**: the old and the new lock are compared and every change classified again; a change outside
   the level discards the run (the range is the first barrier, this is the second).
8. Plan confirmation (window: dialog; CLI: prompt or `--yes`). Review only (`--dry-run`) stops here.
9. **Install in the workspace** (`composer install`), **Consistency** (`validate`, installed.json = lock,
   `check-platform-reqs`), **Security audit** (threshold) and **Tests** (detected or given; time limit).
10. **Apply to the project**: only composer.json and composer.lock are copied, after a backup of both in the
    evidence folder. **Install in the project** (optional): if it fails, both files are restored. **Git**
    (optional).
11. Whatever happens, a `finally` block checks that a failed or cancelled run left the dependency files exactly
    as they were (bytes) and restores them otherwise; the workspace is deleted.

## PHP updater (`PhpUpdater.Update`)

Target version (releases.json, same thread safety and architecture; compiler change and branch change are
warned) -> processes using the folder (checked early: in use and not allowed to stop them => nothing is
downloaded) -> write access -> download (releases, then archives; SHA-256 checked) -> extract to
`<folder>.phpatcher-new` -> carry the configuration (php.ini and every file the package does not bring;
third-party extensions only within the same branch) -> backup zip (verified) or none -> **pause IIS** (`iisreset
/stop`, only for a PHP used by IIS and when the operator allows stopping processes; IIS would start php-cgi again
on the next request) -> stop the processes that run from the folder (checked again until none is left) ->
**replace file by file**: every current file is moved to `<folder>.phpatcher-old` and every new one into the
folder. The folder itself is never renamed (IIS, a service or a console may hold it open; a running php-cgi.exe or
a loaded DLL can still be moved aside on the same volume). If a file cannot be moved, everything moved so far goes
back -> run the new php (it must start and report the target version; otherwise the previous files are put back
the same way) -> delete the previous version (files in use are scheduled for deletion at the next restart) -> IIS
is started again whatever happened. The folder keeps its name and path, so web servers, IIS and PATH keep working.

## Texts and language

The code is written in English. `Translator.T` returns the Spanish from `src/PHPatcher.Core/Localization/es.tsv`
(English TAB Spanish, `\n` / `\r` escaped; the key must be identical to the literal) and the window looks first in
`src/PHPatcher.App/Resources/ui.es.tsv`. The Core table is plain ASCII (console and logs in any code page); the
window table has accents. A test checks that every text of the code has its entry, with the same placeholders.
Versions, dates and numbers always use the invariant culture.

## Data files

- `Settings/settings.json` (UTF-8 without BOM, comments allowed). Keys: `Language` (`en`/`es`), `DataFolder`,
  `DefaultLevel` (`none` or `patch` only), `PhpPath`, `ComposerPath`, `AuditFailOn`
  (`critical`/`high`/`medium`/`low`/`none`), `ResolveTimeoutMinutes` (1-240), `TestTimeoutMinutes` (1-720),
  `CleanComposerCache`, `DockerImage`, `ExcludedFolders`, `PhpSearchFolders`, `PhpReleasesUrl`,
  `ComposerDownloadUrl` (https only), `KeepWorkspace`. Invalid values fall back to the default with a warning.
- `Runs/RUN_<date>_<project>_<level>/`: `log.txt`, `plan.txt`, `before/` (original composer.json and lock),
  `candidate/` (the validated ones), `commands/NN-<step>.txt` (command line, exit code, duration and full output
  of every Composer / test command), `report.html`, `report.md`, `summary.json`, `pr-body.md`.
- `PhpUpdates/PHPUPDATE_<folder>_<date>/` and `PHPREMOVE_...`: `log.txt`, `verify.txt`, `report.html`,
  `summary.json`. `PhpBackups/`: the zips. `Downloads/`, `Workspaces/`, `Tools/`.

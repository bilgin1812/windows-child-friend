# windows-child-friend

Contrôle local du temps d'écran Windows pour les comptes utilisateur locaux. **Zéro cloud. Zéro compte Microsoft requis.** Pensé pour un PC familial avec deux enfants qui partagent la machine.

## Pourquoi

Microsoft Family — l'outil intégré gratuit — impose un compte Microsoft par enfant et ne fonctionne pas sur les comptes Windows locaux. Les alternatives commerciales imposent un compte cloud ou un abonnement. `windows-child-friend` comble cet angle mort : une seule app, un seul PC, aucune donnée en dehors de la machine.

## Ce que ça fait (MVP)

- **Détection par application** du temps passé au premier plan, granularité `.exe`.
- **Limites configurables** : quotidienne, par session continue, règles différentes semaine/week-end.
- **Catégorisation des apps** (ex. Word compte pas, Chrome compte).
- **Avertissement 5 min** avant la coupure.
- **Action configurable en fin de limite** : fermeture gracieuse des apps, lockscreen du compte, ou overlay plein écran bloquant.
- **UI parent protégée par PIN** avec dashboard temps consommé.
- **Résistance aux contournements classiques des enfants** : changement d'horloge système, déconnexion/reconnexion, ouverture des réglages sans PIN, et kill du process via Task Manager.

## Architecture en une image

Trois processus séparés par l'isolation Session 0 de Windows :

- **TimeKeeper** — Windows Service `NT AUTHORITY\SYSTEM`. Propriétaire exclusif de l'état (SQLite). Décide l'enforcement. Seul writer.
- **UserAgent** — WPF, un process par session enfant, lancé via `HKLM\...\Run` au login. Capte l'événement foreground via `SetWinEventHook`, affiche le toast d'avertissement, exécute l'enforcement in-session.
- **ParentConfig** — WPF, user-initiated par le parent. Dashboard, PIN login, config des règles et des apps catégorisées.

Tout l'autorité passe par IPC Named Pipes local (`\\.\pipe\windows-child-friend-timekeeper`) vers le service. JSON wire format. PIN hashé en PBKDF2-SHA256 à 600 000 itérations (OWASP 2026). Horloge monotone (`TickCount64`) pour la comptabilité du budget — immune au changement d'horloge système.

## Prérequis d'installation

- Windows 10 (build ≥ 19041) ou Windows 11.
- .NET 10 SDK pour builder depuis les sources. [Download](https://dotnet.microsoft.com/download/dotnet/10.0).
- Compte parent **administrateur** pour installer.
- Comptes enfants **Standard** (non-admin). Toutes les mitigations anti-bypass supposent ce contexte.

## Install

**Le plus simple** — à la racine du repo, double-clique sur :

```text
run-installer.cmd
```

Ce script `.cmd` construit l'installer `.exe`, puis le lance avec élévation UAC automatique. L'installer :

1. Publie les 3 projets (Service, UserAgent, ParentConfig).
2. Copie les binaires dans `%ProgramFiles%\windows-child-friend\`.
3. Enregistre `windows-child-friend TimeKeeper` comme service Windows auto-start.
4. Ajoute UserAgent à `HKLM Run` pour démarrer dans chaque session utilisateur.
5. Place un raccourci "windows-child-friend - Parent" dans le menu Démarrer.
6. Démarre le service et lance ParentConfig.

Au premier lancement de ParentConfig : création du PIN (bootstrap first-run).

### Alternative PowerShell (si tu préfères)

```powershell
# PowerShell admin, à la racine du repo
.\installer\install.ps1
```

### Désinstallation

```powershell
.\installer\uninstall.ps1              # garde la DB et les logs
.\installer\uninstall.ps1 -PurgeData   # nettoie tout
```

## Build

```powershell
dotnet build windows-child-friend.slnx
dotnet test  windows-child-friend.slnx
```

Build attendu : **0 warnings, 0 errors**. Tests : **19 passent** (logique domaine : BudgetCalculator, PolicyEvaluator, RuleEngine).

## Structure

```text
src/
  Contracts/                     # DTOs IPC + enum ResultCode (surface close)
  TimeKeeper.Core/               # Domaine pur (budget, policy) — testable multi-OS
  TimeKeeper.Platform.Windows/   # Adapters Win32 (IPC, SQLite, PBKDF2, WTS, watchdog)
  TimeKeeper.Service/            # Worker Service host SYSTEM
  UserAgent.App/                 # WPF per-session (hook, overlay, countdown)
  ParentConfig.App/              # WPF parent (PIN, dashboard, rules)
tests/
  TimeKeeper.Core.Tests/         # xUnit, 19 tests
installer/
  install.ps1 / uninstall.ps1
  MANUAL-TEST-PLAN.md            # 10 blocs de vérifications end-to-end
```

## Hors scope MVP

- Multi-PC / synchronisation (zéro réseau par conception).
- Granularité "titre de fenêtre navigateur" (différencier YouTube vs devoirs dans Chrome).
- Exceptions dynamiques (rallonge 15 min demandée par l'enfant).
- Signature code Microsoft (PPL/ELAM) — un enfant admin reste un bypass accepté.
- Application mobile parent / export email / rapports semaine.

## Stack

| Composant | Version |
| --- | --- |
| .NET | 10.0.15 LTS |
| C# | 13 |
| WPF | `net10.0-windows` train |
| Microsoft.Extensions.Hosting | 11.0.0 |
| Microsoft.Data.Sqlite | 11.0.0 |
| xUnit | 2.9.x |

Zéro package réseau. Zéro télémétrie. Code de P/Invoke direct sur `user32`, `kernel32`, `wtsapi32`, `advapi32`, `psapi` via System.Runtime.InteropServices.

## Licence

À définir (perso pour l'instant).

# Plan de test manuel — windows-child-friend MVP

Bilh, voici ce que je te propose de vérifier après `install.ps1` pour savoir si l'app fait vraiment ce qu'on a promis dans le brief + spine. Prévu pour ~20 min sur ton PC familial. Pour chaque bloc, le résultat attendu et ce qu'il faut aller voir si ça foire.

## 0. Pré-conditions

- [ ] Windows 10 (build ≥ 19041) ou Windows 11.
- [ ] Les 2 comptes enfants sont déjà créés et sont de type **Standard** (non-admin). Panneau Paramètres → Comptes → Famille et autres.
- [ ] Ton compte parent est admin et sait son mot de passe (demandé à UAC).
- [ ] .NET 10 SDK installé (`dotnet --version` → 10.0.x).

## 1. Installation

Dans un PowerShell admin, à la racine du repo :

```powershell
.\installer\install.ps1
```

**Attendu** : le script passe les 7 étapes sans erreur, affiche "Installation OK" en vert.

**Si ça foire** :
- Service déjà existant → le script le remplace, c'est OK.
- `dotnet publish` échoue → vérifier que les 3 projets buildent en local (`dotnet build`).
- SC.exe "access denied" → tu n'es pas vraiment admin, ouvre un PowerShell "Run as Administrator".

## 2. Premier lancement — bootstrap PIN

- [ ] Depuis le menu Démarrer, lance **windows-child-friend — Parent**.
- [ ] Attendu : fenêtre "Entre ton code PIN" avec le texte "Première utilisation — choisis un PIN (au moins 4 chiffres)".
- [ ] Saisir **1234** (ou un code à toi), cliquer "Créer le PIN".
- [ ] Attendu : le dashboard s'ouvre avec 3 onglets (Vue d'ensemble, Applications, Règles).
- [ ] Ferme la fenêtre, relance. Cette fois le prompt dit "Entre ton code PIN" (pas "Première utilisation").

## 3. Résistance bypass PIN (AD-8)

- [ ] Depuis ton compte parent, relance ParentConfig.
- [ ] Saisir un faux PIN → affiche "Code PIN incorrect."
- [ ] Encore, encore. Au **3e** faux PIN → affiche "Trop de tentatives. Patiente 1 minute."
- [ ] Après 60 s, un bon PIN passe.

**⚠ Si ça foire** : les logs du service dans `%ProgramData%\windows-child-friend\logs\service-{date}.log` ont les tentatives.

## 4. F1 — Détection foreground (le cœur)

- [ ] Déconnecte-toi de ton compte parent, connecte-toi avec un compte enfant.
- [ ] Attendu : rien de visible (UserAgent démarre caché, lancé par HKLM Run).
- [ ] Vérifier dans Gestionnaire des tâches → onglet Détails : un process `UserAgent.App.exe` tourne.
- [ ] Ouvre **Chrome** (ou Edge / Firefox) → laisse-le 20 s au premier plan.
- [ ] Bascule vers **Notepad** → 20 s.
- [ ] Bascule vers **l'Explorateur** (Win+E) → 20 s.
- [ ] Déconnecte le compte enfant.

- [ ] Reconnecte-toi en parent, ouvre ParentConfig, PIN.
- [ ] Attendu dans Vue d'ensemble : le nom de l'enfant apparaît, avec une barre de progression et une liste "Top applications" contenant au moins Chrome, Notepad, Explorer avec des minutes réalistes (petites).

**Si ça foire** : regarde `%LocalAppData%\windows-child-friend\useragent.log` (dans le profil de l'enfant), les erreurs d'IPC apparaîtront là.

## 5. F2 + F3 — Règles + catégorisation

- [ ] Dans ParentConfig, onglet Règles.
- [ ] La carte de l'enfant apparaît. Mets **Quotidien = 10 min**, action = "Verrouillage de la session", clique Enregistrer → statusbar "Règle enregistrée".
- [ ] Onglet Applications : décoche "Comptée" en face d'une des apps déjà captées (ex. Notepad).

## 6. F5 — Avertissement + enforcement

- [ ] Reconnecte-toi en enfant.
- [ ] Ouvre Chrome et laisse-le au premier plan continûment.
- [ ] Après **~5 min** (remaining = warningThreshold de 5 min, défaut) → un toast orange apparaît en bas-à-droite "Il te reste environ 5 min avant la coupure."
- [ ] Après **10 min** total au foreground de Chrome → le service émet ACTION_ENFORCE type=LockScreen → l'écran se verrouille automatiquement.

Variantes :
- Régle avec action = "Écran plein bloquant" → tu verras l'overlay plein écran "Session terminée pour aujourd'hui".
- Règle avec action = "Fermeture gracieuse des apps" → countdown 10 s "Les applications vont se fermer. Enregistre vite !" puis les apps user se ferment.

## 7. F6 — Résistance bypass

### 7.1 Changement d'horloge (AD-5)

- [ ] Connecté en enfant, règle quotidien à 10 min. Consomme 8 min au foreground.
- [ ] Dans Paramètres Windows (si le compte Standard le permet, sinon : skip), recule l'horloge d'1 h.
- [ ] Attendu : le compteur ne reset pas. Le service utilise une horloge monotone, le changement d'horloge est ignoré pour la comptabilité.

### 7.2 Logout/relogin (AD-16)

- [ ] Enfant consomme 8 min.
- [ ] Déconnexion, reconnexion.
- [ ] Attendu : le compteur reprend à ~8 min (recharge depuis SQLite par `(userSid, dateUtc)`).

### 7.3 Kill UserAgent via Task Manager (AD-15)

- [ ] Enfant ouvre Task Manager → onglet Détails → kill `UserAgent.App.exe`.
- [ ] Attendu : dans les 15-30 s, le UserAgent est respawné par le service (via `CreateProcessAsUser`). Le process réapparaît dans le Gestionnaire des tâches.
- [ ] Observer `%ProgramData%\windows-child-friend\logs\service-{date}.log` → entrée "Respawned UserAgent in session N".

### 7.4 Résistance tracking continu

- [ ] Après kill-respawn, consomme encore qques minutes.
- [ ] Reviens en parent : les minutes continuent d'être comptabilisées.

## 8. Choses à savoir / limitations connues du MVP

- La granularité est l'**exécutable** (nom .exe). Chrome qui surf YouTube vs Chrome qui édite Google Docs → compte pareil. C'est explicite dans le brief (hors-scope MVP).
- Pas d'exception dynamique "rallonge 15 min demandée par l'enfant" — hors scope MVP.
- Pas d'historique semaine autre que "Aujourd'hui" dans l'UI — la table SQLite le stocke, mais le dashboard ne l'affiche pas encore.
- Si l'enfant a le mot de passe admin, aucun bypass n'est bloqué (c'est écrit noir sur blanc dans AD-14).

## 9. Désinstallation

```powershell
.\installer\uninstall.ps1
# ou pour tout nettoyer (DB + logs) :
.\installer\uninstall.ps1 -PurgeData
```

## 10. Diagnostic rapide

- Le dashboard affiche "Service indisponible" → le service n'est pas démarré. `Get-Service "windows-child-friend TimeKeeper"` puis `Start-Service`.
- Les enfants n'apparaissent pas → ils ne se sont pas connectés une fois après l'install. Le UserAgent créé par `HKLM Run` démarre à leur prochain logon.
- Les events foreground n'arrivent pas → vérifier `%LocalAppData%\windows-child-friend\useragent.log` chez l'enfant : peut-être une erreur IPC (pipe bloqué par le pare-feu local — improbable car local-only).

---

Si une des cases ci-dessus échoue, envoie-moi le log et je corrige. Ces 10 blocs couvrent tous les ADs du spine et les 6 Features du brief. Bonne session.

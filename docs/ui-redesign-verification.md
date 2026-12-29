# T10: verifica finale del redesign

Destinazione: `ui/clean-redesign`. Matrice grafica con dati fittizi, senza app o profilo Windows reale. Non è un via libera per `Dev` o per una release.

## Inventario WebView

| Schermata | Elementi da verificare | Prova |
|---|---|---|
| Panoramica | Stato del piano, letture e azioni rapide | `overview-page-probe.html` + matrice |
| Monitoraggio | Hardware, Processi, Batteria: salute, flusso, storico; nessuna batteria | `monitoring-page-probe.html` + matrice |
| Piani energetici | Piano attivo, storico, Fonte (Schermo/Batteria), Mantieni attivo, Avanzate (CPU/Dispositivi/Pulizia) | `power-plans-page-probe.html` + matrice |
| Automazioni | Regole e campionamento, Profili, Gaming (Rilevamento/Regole), Programmate (Una volta/Ogni giorno) | `automations-page-probe.html` + matrice |
| Impostazioni | Generale (Finestra/Interfaccia/Scorciatoie), Aspetto, Manutenzione (Backup/Avvio/Diagnostica), Aggiornamenti (Corrente/Storico/Info) | `settings-page-probe.html` + matrice |
| Finestre e notifiche | Benvenuto (4 passi), configurazione richiesta, piani extra, aggiornamento, Novità nel pannello Storico, avviso canale, override manuale, notifiche aggiornamento e conflitto piano | `overlays-page-probe.html` |

## Windows e installer

| Superficie nativa | Evidenza automatica prevista | Collaudo manuale da completare su Windows |
|---|---|---|
| Finestra principale WPF e WebView2 | Build, UI smoke, lettura pixel/soglie barra e riaperture dalla tray | Caption, comandi finestra e tastiera; contrasto elevato e scala 150%; PC portatile/reale |
| Area di notifica, menu e sottomenu | Harness delle transizioni tray e regressioni dei contratti XAML | Aprire menu/sottomenu, verificare selezione/focus, scala e contrasto elevato |
| Finestra Programmazione spegnimento | Test .NET e controllo stili/layout/risorse | Provare navigazione e annullamento senza confermare lo spegnimento |
| Setup e aggiornamento interattivo | Test `VoltManager.Setup.Tests` e layout XAML | SetupWindow + UpdateWindow su due monitor e DPI misti; tab, scroll e selezione del log col trascinamento |
| Cinque pagine installer | WelcomePage, OptionsPage, ProgressPage, DonePage, UninstallConfirmPage | Provare nel profilo/VM di collaudo; non installare, aggiornare o disinstallare sul profilo personale |

Le finestre di sistema e l'UAC sono controlli Windows: non sono ridisegnati né simulati come successo. Le prove manuali richiedono un ambiente di collaudo autorizzato; non dare consenso al posto dell'utente.

## Riproduzione

- Node 24: `node --test tests/*.test.mjs 'tests/web/**/*.test.js'`.
- Matrice browser (Linux o Windows): runner offline su loopback, nessuna dipendenza di esecuzione per VoltManager, dati/bridge fittizi. Procedura e risultati nel checkpoint finale.
- Consultare la CI Windows del commit candidato: un esito Chromium non certifica WPF, WebView2 nativa o Setup.

# Piano: nuovo front-end di VoltManager

Data: 2026-12-29. Base: `Dev` (1802dc8). Branch di lavoro: `ui/clean-redesign`.
Riferimento visivo: `docs/ui-redesign-sketch.jpg`.

## Obiettivo
Interfaccia pulita e ariosa come nello schizzo, su tutte le pagine, con i tre temi attuali
(Midnight Blue, Black, White). Dello schizzo si prendono struttura e spaziature, **non il verde**:
l'accento resta il blu `#2563EB`.

## Scelte approvate
- Parte alta su due righe: titolo "VoltManager" con i pulsanti finestra, poi menu con icone e
  indicatori di stato a destra. Voce attiva con sfondo tenue e sottolineatura.
- A schermo intero la pagina usa quasi tutta la larghezza, con più colonne per schede e grafici;
  le righe di testo e di impostazioni restano leggibili.
- Ogni pagina: titolo, sottotitolo, sotto-schede con icona e sottolineatura.
- Dove una scheda ha più sezioni: menu laterale "In questa scheda" e righe raggruppate in un
  unico pannello con separatori.

## Copertura completa
Il redesign vale per **ogni schermata**: tutte le pagine e sotto-schede, finestre sovrapposte, finestre
native e installer. Nessuna resta con lo stile vecchio. I messaggi di sistema di Windows (`MessageBox`)
restano nativi.

## Problemi da risolvere
- Barra compatta: spaziatura alta eccessiva e contenuto non centrato (da misurare prima della correzione).
- Schermo intero: `.vm-reorg-view { max-width: 1120px }` (`css/layout.css`) lascia margini vuoti.
- Spaziature scritte a mano in molti punti: usare una sola scala di token.

## Cosa non cambia
- Funzioni, bridge C#/JS, rotte, impostazioni salvate, CSP, lingue.
- Nessun framework e nessuna dipendenza nuova: HTML, CSS e JS come ora.
- Finestra minima 680x460. La riduzione a sole icone della barra resta disponibile.
- Si modificano i sorgenti in `src/`, mai `publish/` o `bin/`.
- I colori si cambiano in `src/Shared/AppThemeColorPalette.cs`, non solo in `tokens.css`.

## Task (in ordine)
| # | Task | Dipende da |
|---|---|---|
| T1 | Fondamenta: scala di spaziature e tipografia, larghezza fluida, parte alta su due righe | - |
| T2 | Impostazioni come nello schizzo; componenti riutilizzabili (intestazione, sotto-schede, menu laterale, righe) | T1 |
| T3 | Panoramica | T2 |
| T4 | Monitoraggio | T2 |
| T5 | Piani energetici | T2 |
| T6 | Automazioni | T2 |
| T7 | Finestre sovrapposte: benvenuto, configurazione guidata, piani extra, aggiornamento, novità, avviso canale, override manuale, notifiche a comparsa | T2 |
| T8 | Finestre native: programmazione spegnimento (`Windows/`), finestra principale e menu dell'area di notifica (`Shell/`) | T1 |
| T9 | Installer, aggiornamento e disinstallazione (`src/VoltManager.Setup`) | T2 |
| T10 | Rifinitura: coerenza fra temi e lingue, pulizia del CSS non usato, controllo di tutte le schermate | T3-T9 |

T3-T9 possono procedere in parallelo se ognuno tocca solo i propri file.

## Accettazione (ogni task)
- Controllo a 680x460, 900x600, 1440x900 e 1920x1080, nei tre temi: nessun taglio,
  sovrapposizione o scorrimento orizzontale.
- A 1920 px il contenuto occupa almeno il 90% della larghezza utile (salvo pannelli di solo testo).
- Voci della parte alta centrate in verticale (scarto massimo 1 px).
- CI verde; schermate o misure nella PR. La verifica nell'app Windows vera la fa Claude.

## Test che cambieranno di proposito
Fissano il layout attuale: vanno aggiornati ai nuovi valori, non cancellati né allentati.
`tests/ui-redesign.test.mjs`, `tests/sidebar-indicator.test.mjs`, `tests/motion-system.test.mjs`,
`UiReorganizationContractTests.cs`, sonda della barra e `DashboardPixelPattern.cs` in
`tests/VoltManager.WindowsHarness`.

## Flusso GitHub
- Una sotto-issue e una PR per task verso `ui/clean-redesign`; Claude unisce le PR accettate.
- La CI va estesa a `ui/clean-redesign`. Le issue si chiudono a mano (`Closes #N` vale solo su `main`).
- Vietato unire o fare push su `main`, `Dev`, `Preview`: pubblicherebbe una release.
- Portare il lavoro su `Dev` richiede un ok separato dell'utente.

## Tornare indietro
`Dev` non viene toccato fino alla fine: basta abbandonare `ui/clean-redesign`.
